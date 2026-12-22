using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PocketRankingsAccount.Models;
using Npgsql;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Controllers;

// The browser handoff and installation-authenticated live decision have distinct entry points.
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class OrganizerAccessController(
    AccountRepository repository, AccountSecurityFoundationService security,
    IConfiguration configuration, IWebHostEnvironment environment) : Controller
{
    [Authorize]
    [HttpGet("/organizer-access/connect")]
    public IActionResult Connect(string installation, string state)
    {
        if (!configuration.GetValue<bool>("OrganizerAccess:Enabled")) return NotFound();
        if (!OrganizerAccessContract.ValidInstallation(installation) || !OrganizerAccessContract.ValidChallenge(state))
            return BadRequest();
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var personId)) return Challenge();
        var person = security.GetActivePerson(personId);
        if (person is null) return Challenge();
        var proof = security.IssueOrganizerIdentityToken(person, installation, state, DateTime.UtcNow, environment.IsDevelopment());
        return proof is null
            ? View("Unavailable")
            : View("~/Views/Account/Connect.cshtml", new ProductConnectViewModel("Tournament Organizer", proof.CallbackUrl, proof.Token, state));
    }

    // This route is mapped only through the private gateway. The configured host and installation signature are both required.
    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [HttpPost("/internal/organizer-access/check")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> Check([FromBody] OrganizerAccessRequest? request, CancellationToken cancellationToken)
    {
        var privateHost = configuration["OrganizerAccess:PrivateHost"];
        if (!configuration.GetValue<bool>("OrganizerAccess:Enabled") ||
            string.IsNullOrWhiteSpace(privateHost) ||
            !string.Equals(Request.Host.Host, privateHost, StringComparison.OrdinalIgnoreCase) ||
            (!environment.IsDevelopment() && !Request.IsHttps)) return NotFound();
        if (!ModelState.IsValid || request is null || !OrganizerAccessContract.ValidInstallation(request.Installation)) return StatusCode(403);
        var now = DateTimeOffset.UtcNow;
        if (request.IssuedAt < now.ToUnixTimeSeconds() - 30 || request.IssuedAt > now.ToUnixTimeSeconds() + 5 ||
            Request.Headers["X-PR-Organizer-Signature"].Count != 1) return StatusCode(403);
        try
        {
            var key = await repository.FindOrganizerDecisionKeyAsync(request, now.UtcDateTime, cancellationToken);
            if (key is null || !OrganizerAccessContract.Verify(request, Request.Headers["X-PR-Organizer-Signature"], key, now))
                return StatusCode(403);
            return NoContent();
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException or OperationCanceledException)
        {
            return StatusCode(503);
        }
    }
}
