using System.Net.Http.Headers;
using System.Text.Json;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

// Drains a bounded batch of privacy deliveries without coupling Account login or customer pages to an unavailable consumer.
public sealed class PrivacyDeliveryWorker(PrivacyDeliveryOptions options, PrivacyDeliveryStore store,
    PrivacyDirectiveSigner signer, IHttpClientFactory clients, ILogger<PrivacyDeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await store.RefreshAsync(stoppingToken);
                for (var i=0;i<8;i++)
                {
                    var claim=await store.ClaimAsync(stoppingToken);
                    if (claim is null) break;
                    var outcome=await DeliverAsync(claim,stoppingToken);
                    await store.RecordAsync(claim,outcome,stoppingToken);
                    if (!outcome.Completed && (!outcome.Retryable || claim.AttemptCount>=PrivacyDeliveryStore.MaximumAttempts))
                        logger.LogWarning("Privacy delivery requires operator attention for {Product}: {Code}",claim.Product,outcome.Code);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                // Suppress exception details: provider responses, connection strings and bearer material never belong in logs.
                logger.LogWarning("Privacy delivery worker could not complete a cycle.");
            }
            await Task.Delay(TimeSpan.FromSeconds(5),stoppingToken);
        }
    }

    // Exactly one short-lived bearer per attempt; response bytes, duration and retry behavior are bounded.
    private async Task<PrivacyAttemptOutcome> DeliverAsync(PrivacyDeliveryClaim claim,CancellationToken stoppingToken)
    {
        if (!options.ValidDestination(claim.Endpoint) || !PrivacyDeliveryOptions.ValidInstallation(claim.Installation))
            return new(false,false,null,"destination_invalid");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,claim.Endpoint);
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",signer.Sign(claim.RequestId,claim.PersonId,
                claim.Product,claim.Installation,DateTimeOffset.UtcNow,claim.AttemptId));
            using var response=await clients.CreateClient("PrivacyDelivery").SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
            var status=(int)response.StatusCode;
            if (status!=200) return new(false,status==408||status==429||status>=500,status,"receiver_http");
            await using var stream=await response.Content.ReadAsStreamAsync(deadline.Token);
            var buffer=new byte[8193];
            var count=0;
            while (count<buffer.Length)
            {
                var read=await stream.ReadAsync(buffer.AsMemory(count),deadline.Token);
                if (read==0) break;
                count+=read;
            }
            if (count==0||count>8192) return new(false,false,status,"receipt_size");
            var receipt=JsonSerializer.Deserialize<PrivacyDeliveryReceipt>(buffer.AsSpan(0,count),new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return PrivacyReceiptVerifier.Verify(claim,receipt,DateTimeOffset.UtcNow)
                ? new(true,false,status,"verified_receipt") : new(false,false,status,"receipt_invalid");
        }
        catch(OperationCanceledException) when(!stoppingToken.IsCancellationRequested) { return new(false,true,null,"timeout"); }
        catch(HttpRequestException) { return new(false,true,null,"transport_unavailable"); }
        catch(JsonException) { return new(false,false,200,"receipt_invalid"); }
    }
}
