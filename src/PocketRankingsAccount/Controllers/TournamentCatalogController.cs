using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;
using PocketRankingsAccount.Models;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Controllers;

// The public API returns no Account identity, internal IDs, private origins, credentials, or entitlement details.
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class TournamentCatalogController(TournamentCatalogStore store,TournamentCatalogOptions options):Controller
{
    [AllowAnonymous]
    [EnableRateLimiting("tournament-catalog")]
    [HttpGet("/public/tournament-catalog")]
    public async Task<IActionResult> Public(string? q,string? after,CancellationToken cancellationToken)
    {
        if(!options.Enabled)return NotFound();
        q=q?.Trim()??"";after=after??"";
        if(!TournamentCatalogOptions.ValidSearch(q)||(after.Length>0&&!TournamentCatalogOptions.ValidSlug(after)))return BadRequest();
        try{return Json(await store.GetPublicAsync(q,after,cancellationToken));}
        catch(Exception exception) when(exception is NpgsqlException or TimeoutException or OperationCanceledException)
        {return StatusCode(503);}
    }

    [Authorize]
    [HttpGet("/Account/Tournaments")]
    public async Task<IActionResult> MyTournaments(string? after,CancellationToken cancellationToken)
    {
        if(!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var owner))return Challenge();
        after=after??"";
        if(after.Length>0&&!TournamentCatalogOptions.ValidSlug(after))return BadRequest();
        return View(await store.GetOwnerAsync(owner,after,cancellationToken));
    }

    [Authorize]
    [HttpPost("/Account/Tournaments/Listing")]
    [RequestSizeLimit(8192)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(TournamentListingInput input,CancellationToken cancellationToken)
    {
        if(!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var owner))return Challenge();
        if(!ModelState.IsValid || !await store.UpdateAsync(owner,input,cancellationToken))
            TempData["CatalogMessage"]="The listing could not be updated. Check the display name and current installation access.";
        else TempData["CatalogMessage"]="Tournament listing saved.";
        return RedirectToAction(nameof(MyTournaments));
    }
}
