using Microsoft.AspNetCore.Mvc;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Controllers;

// A private, aggregate-only probe allows operator monitoring without sharing player or delivery identifiers.
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class PrivacyDeliveryStatusController(PrivacyDeliveryOptions options,PrivacyDeliveryStore store) : ControllerBase
{
    [HttpGet("/internal/privacy/status")]
    public async Task<IActionResult> Status(CancellationToken cancellationToken)
    {
        if (!options.Enabled || (!options.Development && !Request.IsHttps) ||
            !string.Equals(Request.Host.Host,options.StatusHost,StringComparison.OrdinalIgnoreCase)) return NotFound();
        var status=await store.GetStatusAsync(cancellationToken);
        return StatusCode(status.NeedsAttention>0||status.AwaitingConfiguration>0?503:200,status);
    }
}
