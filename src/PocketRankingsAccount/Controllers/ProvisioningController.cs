using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;
using PocketRankingsAccount.Models;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Controllers;

// Only the isolated gateway can expose the executor protocol. Browser authentication is irrelevant here.
[AllowAnonymous]
[IgnoreAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("internal/provisioning")]
public sealed class ProvisioningController(ProvisioningOptions options, BillingStore store) : ControllerBase
{
    private static readonly JsonSerializerOptions ReportJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    [HttpPost("claim")]
    [EnableRateLimiting("provisioning-agent")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> Claim(CancellationToken cancellationToken)
    {
        if (!PrivateRequest) return NotFound();
        try
        {
            var body = await ReadAuthorizedAsync("claim", cancellationToken);
            if (body is null) return StatusCode(403);
            if (body.Length != 0) return BadRequest();
            var claim = await store.ClaimProvisioningAsync(cancellationToken);
            return claim is null ? NoContent() : Ok(claim);
        }
        catch (Exception exception) when (exception is NpgsqlException or SocketException or TimeoutException)
        {
            return StatusCode(503);
        }
    }

    [HttpPost("report")]
    [EnableRateLimiting("provisioning-agent")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> Report(CancellationToken cancellationToken)
    {
        if (!PrivateRequest) return NotFound();
        try
        {
            var body = await ReadAuthorizedAsync("report", cancellationToken);
            if (body is null) return StatusCode(403);
            var report = JsonSerializer.Deserialize<ProvisioningReport>(body, ReportJson);
            if (report is null || !ProvisioningOptions.ValidReport(report)) return BadRequest();
            return await store.ReportProvisioningAsync(report, cancellationToken) ? NoContent() : Conflict();
        }
        catch (JsonException)
        {
            return BadRequest();
        }
        catch (Exception exception) when (exception is NpgsqlException or SocketException or TimeoutException)
        {
            return StatusCode(503);
        }
    }

    [HttpGet("access/{installation:guid}")]
    public async Task<IActionResult> RouteAccess(Guid installation, CancellationToken cancellationToken)
    {
        if (!PrivateRequest) return NotFound();
        if (!options.AuthenticateRoute(Header("X-PR-Provision-Route"))) return StatusCode(403);
        try
        {
            return await store.ProvisionedRouteAllowedAsync(installation, cancellationToken) ? NoContent() : StatusCode(403);
        }
        catch (Exception exception) when (exception is NpgsqlException or SocketException or TimeoutException)
        {
            return StatusCode(503);
        }
    }

    private bool PrivateRequest => options.Enabled && Request.IsHttps
        && string.Equals(Request.Host.Host, options.PrivateHost, StringComparison.OrdinalIgnoreCase);

    private string Header(string name) => Request.Headers[name].Count == 1 ? Request.Headers[name].ToString() : "";

    // Verify before writing a nonce and leave replay evidence durable across app restarts.
    private async Task<byte[]?> ReadAuthorizedAsync(string operation, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, cancellationToken);
        var body = buffer.ToArray();
        if (!options.Authenticate(operation, Header("X-PR-Provision-Time"), Header("X-PR-Provision-Nonce"),
                Header("X-PR-Provision-Signature"), body, DateTimeOffset.UtcNow, out var nonce)) return null;
        return await store.AcceptProvisioningNonceAsync(nonce, cancellationToken) ? body : null;
    }
}
