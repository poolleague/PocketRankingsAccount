using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using PocketRankingsAccount.Models;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Controllers;

public class LoginViewModel
{
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";
    public string? ReturnUrl { get; set; }
    public string? Error { get; set; }
}

public class SignupViewModel
{
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Email { get; set; } = "";
    public string? Error { get; set; }
}

public class ForgotPasswordViewModel
{
    public string Identifier { get; set; } = "";
    public bool Submitted { get; set; }
}

public class ResetPasswordViewModel
{
    public string NewPassword { get; set; } = "";
    public string ConfirmPassword { get; set; } = "";
    public string? Error { get; set; }
}

public class AccountController : Controller
{
    private readonly AccountSecurityFoundationService _security;
    private readonly PlayerDataPrivacyService _privacy;
    private readonly IPlayerDataPrivacyStore _privacyStore;
    private readonly AccountEmailAccessService _emailAccess;
    private readonly AccountProductConnectOptions _productConnect;

    public AccountController(AccountSecurityFoundationService security, PlayerDataPrivacyService privacy, IPlayerDataPrivacyStore privacyStore, AccountEmailAccessService emailAccess, AccountProductConnectOptions productConnect)
    {
        _security = security;
        _privacy = privacy;
        _privacyStore = privacyStore;
        _emailAccess = emailAccess;
        _productConnect = productConnect;
    }

    [HttpGet]
    public IActionResult Login(string? returnUrl = null) =>
        View(new LoginViewModel { ReturnUrl = returnUrl });

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model)
    {
        var now = DateTime.UtcNow;
        var result = _security.Login(model.UserName, model.Password, now);

        if (result.Status != LoginStatus.Success || result.SessionToken is null || result.Person is null)
        {
            model.Error = result.Status switch
            {
                LoginStatus.LockedOut => "Too many failed attempts. Try again in a few minutes.",
                LoginStatus.AccountInactive => "This account is not active.",
                _ => "Incorrect username or password."
            };
            model.Password = "";
            return View(model);
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, result.Person.PersonId.ToString()),
            new(ClaimTypes.Name, result.Person.DisplayName),
            new(AccountSecurityFoundationService.SessionCookieClaim, result.SessionToken)
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

        if (Url.IsLocalUrl(model.ReturnUrl))
            return Redirect(model.ReturnUrl!);
        return RedirectToAction("Index", "Home");
    }

    [HttpGet]
    public IActionResult Signup() => View(new SignupViewModel());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Signup(SignupViewModel model)
    {
        var now = DateTime.UtcNow;
        var result = await _emailAccess.SignupAsync(model.UserName, model.Password, model.DisplayName, model.Email, RequestSource(), now, HttpContext.RequestAborted);

        if (result.Status is not (EmailSignupStatus.Success or EmailSignupStatus.DeliveryPending) || result.Person is null)
        {
            model.Error = result.Error ?? "Could not create that account.";
            model.Password = "";
            return View(model);
        }

        // Reuses Login rather than adding a separate "create a session for
        // an already-authenticated person" method on the service. This
        // does re-verify the password we just hashed two lines above --
        // one redundant PBKDF2 pass (~100k iterations, roughly a hundred
        // milliseconds), paid once at signup. Not free, but not worth a
        // second service method to avoid either.
        var loginResult = _security.Login(model.UserName, model.Password, now);
        if (loginResult.Status != LoginStatus.Success || loginResult.SessionToken is null)
        {
            // Extremely unlikely (the credential we just created should
            // always verify), but fail toward "go log in manually" rather
            // than a confusing error if it somehow happens.
            return RedirectToAction("Login");
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, result.Person.PersonId.ToString()),
            new(ClaimTypes.Name, result.Person.DisplayName),
            new(AccountSecurityFoundationService.SessionCookieClaim, loginResult.SessionToken)
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

        return RedirectToAction("Index", "Home");
    }

    // Keeps contact values masked while giving the signed-in person a clear verification and resend state.
    [Authorize]
    [HttpGet]
    public IActionResult Email(string? status = null)
    {
        if (!TryGetPersonId(out var personId)) return Challenge();
        ViewBag.Status = status;
        return View(_emailAccess.GetStatus(personId));
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResendVerification()
    {
        if (!TryGetPersonId(out var personId)) return Challenge();
        await _emailAccess.ResendVerificationAsync(personId, RequestSource(), DateTime.UtcNow, HttpContext.RequestAborted);
        return RedirectToAction(nameof(Email), new { status = "sent" });
    }

    // Consumes the usable handoff before redirecting so it cannot remain in browser history or the rendered DOM.
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult VerifyEmail(string token)
    {
        var result = _emailAccess.VerifyEmail(token, DateTime.UtcNow);
        return RedirectToAction(nameof(Email), new { status = result == TokenConsumeStatus.Success ? "verified" : "invalid" });
    }

    [HttpGet]
    public IActionResult ForgotPassword() => View(new ForgotPasswordViewModel());

    // Returns the same public result for eligible, unknown, unverified, and suppressed identities.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model)
    {
        await _emailAccess.RequestPasswordRecoveryAsync(model.Identifier, RequestSource(), DateTime.UtcNow, HttpContext.RequestAborted);
        model.Identifier = "";
        model.Submitted = true;
        return View(model);
    }

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Recover(string token)
    {
        var resetSession = _emailAccess.ExchangeRecoveryHandoff(token, DateTime.UtcNow);
        if (resetSession is null) return RedirectToAction(nameof(ResetPassword), new { invalid = true });
        Response.Cookies.Append(AccountEmailAccessService.ResetSessionCookie, resetSession, new CookieOptions
        {
            HttpOnly = true,
            Secure = !HttpContext.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment(),
            SameSite = SameSiteMode.Strict,
            Path = "/Account/ResetPassword",
            MaxAge = TimeSpan.FromMinutes(10),
            IsEssential = true
        });
        return RedirectToAction(nameof(ResetPassword));
    }

    [HttpGet]
    public IActionResult ResetPassword(bool invalid = false) =>
        View(new ResetPasswordViewModel { Error = invalid ? "This password reset is no longer valid." : null });

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult ResetPassword(ResetPasswordViewModel model)
    {
        if (!string.Equals(model.NewPassword, model.ConfirmPassword, StringComparison.Ordinal))
        {
            model.Error = "The passwords do not match.";
            model.NewPassword = model.ConfirmPassword = "";
            return View(model);
        }
        var resetSession = Request.Cookies[AccountEmailAccessService.ResetSessionCookie] ?? "";
        var status = _emailAccess.ResetPassword(resetSession, model.NewPassword, DateTime.UtcNow, out var error);
        model.NewPassword = model.ConfirmPassword = "";
        if (status != TokenConsumeStatus.Success)
        {
            model.Error = error;
            return View(model);
        }
        Response.Cookies.Delete(AccountEmailAccessService.ResetSessionCookie, new CookieOptions { Path = "/Account/ResetPassword" });
        return RedirectToAction(nameof(Login), new { reset = "complete" });
    }

    // Issues only an installation-registry destination proof; free player registration never grants organizer access.
    [Authorize]
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Connect(string product, string state, string? installation = null)
    {
        if (!_productConnect.TryGetTarget(product, installation, out var target)) return NotFound();
        if (string.IsNullOrWhiteSpace(state) || !Regex.IsMatch(state, "^[A-Za-z0-9_-]{43}$", RegexOptions.CultureInvariant)) return BadRequest();
        if (!TryGetPersonId(out var personId)) return Challenge();
        if (_emailAccess.GetStatus(personId)?.IsVerified != true)
            return RedirectToAction(nameof(Email), new { status = "verification-required" });
        var person = _security.GetActivePerson(personId);
        if (person is null) return Challenge();

        if ((product==ProductTypes.PlayerProfile || target.Purpose==IdentityHandoffPurposes.TournamentPlayerRegistration) &&
            _security.IsPlayerDataOptedOut(personId)) return RedirectToAction(nameof(Privacy));
        var now = DateTime.UtcNow;
        if (target.Purpose == IdentityHandoffPurposes.ProductAccess)
            _security.EnsureBetaEntitlement(personId, product, now);
        var token = _security.IssueIdentityToken(person, product, target.Purpose, target.InstallationKey, now);
        return View(new ProductConnectViewModel(target.ProductName, target.CallbackUrl, token, state));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        var sessionHandle = User.FindFirst(AccountSecurityFoundationService.SessionCookieClaim)?.Value;
        if (!string.IsNullOrEmpty(sessionHandle))
            _security.Logout(sessionHandle, DateTime.UtcNow);

        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction("Index", "Home");
    }

    // Shows the signed-in person's privacy state without exposing another person's request identifier.
    [Authorize]
    [HttpGet]
    [ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    public IActionResult Privacy()
    {
        return TryGetPersonId(out var personId)
            ? View(_privacyStore.GetPlayerDataPrivacyStatus(personId))
            : Challenge();
    }

    // Requires password reauthentication and an explicit irreversible confirmation before queuing erasure.
    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    public IActionResult OptOutPlayerData(PlayerDataOptOutInput input)
    {
        if (!TryGetPersonId(out var personId)) return Challenge();
        var result = _privacy.RequestOptOut(personId, input, DateTime.UtcNow, out _);
        if (result is PlayerDataOptOutResult.Accepted or PlayerDataOptOutResult.AlreadyRequested)
            return RedirectToAction(nameof(Privacy));
        ModelState.AddModelError("", result == PlayerDataOptOutResult.ConfirmationRequired
            ? "You must confirm that permanent deletion cannot be reversed."
            : "The current password was not accepted.");
        return View("Privacy", _privacyStore.GetPlayerDataPrivacyStatus(personId));
    }

    // Trusts only the authenticated NameIdentifier claim established by Account's validated session.
    private bool TryGetPersonId(out Guid personId) => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out personId);

    // ForwardedHeaders has already accepted Caddy's address, so this remains useful behind ingress without persisting the raw value.
    private string RequestSource() => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
