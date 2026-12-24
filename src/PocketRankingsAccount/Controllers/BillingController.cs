using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PocketRankingsAccount.Models;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Controllers;

[Authorize]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
[Route("Account/Billing")]
public sealed class BillingController(BillingOptions options,BillingStore store,IPaymentProvider provider,
    AccountEmailAccessService email,IRecentPasswordVerifier password) : Controller
{
    private Guid Person=>Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var id)?id:Guid.Empty;
    private bool Verified=>Person!=Guid.Empty&&email.GetStatus(Person)?.IsVerified==true;
    private bool Admin=>Verified&&options.IsAdmin(Person);
    private IActionResult Back(string message){TempData["BillingMessage"]=message;return RedirectToAction(nameof(Index));}
    private IActionResult AdminBack(string message){TempData["BillingMessage"]=message;return RedirectToAction(nameof(AdminIndex));}

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if(Person==Guid.Empty)return Challenge();
        ViewData["Verified"]=Verified;ViewData["Admin"]=Admin;
        return View(await store.DashboardAsync(Person,ct));
    }

    [HttpPost("Checkout"),RequestSizeLimit(8192)]
    public async Task<IActionResult> Checkout(BillingCheckoutInput input,CancellationToken ct)
    {
        if(!options.Enabled||!Verified)return Back("Verify your Account email before starting checkout.");
        if(!ModelState.IsValid)return Back("Enter a valid Tournament name and optional coupon.");
        try
        {
            var order=await store.ReserveAsync(Person,input,ct);
            if(order is null)return Back("That name or coupon is unavailable. Check your entry and try again.");
            var destination=await provider.CheckoutAsync(order,ct);
            if(destination.ProviderSession is string reference&&!await store.RecordCheckoutAsync(Person,order.Id,reference,ct))
                return Back("Checkout requires confirmation. Review your subscription status.");
            return Redirect(destination.Url);
        }
        catch(BillingProviderException){return Back("Checkout is temporarily unavailable. Retry your same Tournament name.");}
    }

    // Only the isolated fixture can confirm a simulated payment. The owner and order must match the current Account.
    [HttpGet("Simulate/{id:guid}")]
    public async Task<IActionResult> Simulate(Guid id,CancellationToken ct)
    {
        if(!options.Fixture||!Verified)return NotFound();
        var order=await store.GetOwnerOrderAsync(Person,id,ct);
        if(order is null)return NotFound();
        if(order.Status!="pending")return Back("This checkout has already been processed.");
        return View(order with {SubscriptionReference=null,CustomerReference=null,CheckoutReference=null});
    }
    [HttpPost("Simulate/{id:guid}"),RequestSizeLimit(8192)]
    public async Task<IActionResult> ConfirmFixture(Guid id,CancellationToken ct)
    {
        if(!options.Fixture||!Verified)return NotFound();
        var order=await store.GetOwnerOrderAsync(Person,id,ct);
        if(order is null)return NotFound();
        if(order.Status=="pending")await store.ApplyAsync(FixturePaymentProvider.Paid(order),ct);
        return Back("Test checkout processed. Review your subscription and provisioning status.");
    }

    [HttpPost("Cancel"),RequestSizeLimit(8192)]
    public async Task<IActionResult> Cancel(BillingAdminInput input,CancellationToken ct)
    {
        if(!Verified||!input.Confirm||!password.VerifyCurrentPassword(Person,input.CurrentPassword))return Back("Confirm cancellation with your current password.");
        var order=await store.GetOwnerOrderAsync(Person,input.Id,ct);
        if(order?.SubscriptionReference is null||order.Status is not ("active" or "past_due"))return Back("Subscription is unavailable.");
        try
        {
            var notice=await provider.CancelAsync(order,ct);
            if(!await store.ApplyAsync(notice,ct))return Back("Cancellation needs support attention.");
            return Back("Cancellation confirmed. Tournament access is suspended.");
        }
        catch(BillingProviderException){return Back("Cancellation could not be confirmed. Retry or contact support.");}
    }

    [HttpPost("Manage"),RequestSizeLimit(8192)]
    public async Task<IActionResult> Manage(Guid id,CancellationToken ct)
    {
        if(!Verified)return Forbid();
        var order=await store.GetOwnerOrderAsync(Person,id,ct);if(order is null)return NotFound();
        try{var destination=await provider.ManageAsync(order,ct);return destination is null?Back("Payment updates are available through the payment provider when enabled."):Redirect(destination.Url);}
        catch(BillingProviderException){return Back("Payment management is temporarily unavailable.");}
    }

    [HttpGet("Admin")]
    public async Task<IActionResult> AdminIndex(CancellationToken ct)=>Admin?View("Admin",await store.AdminAsync(ct)):Forbid();

    [HttpPost("Admin/Coupon"),RequestSizeLimit(8192)]
    public async Task<IActionResult> Coupon(BillingCouponInput input,CancellationToken ct)
    {
        if(!Admin)return Forbid();
        if(!ModelState.IsValid||!password.VerifyCurrentPassword(Person,input.CurrentPassword))return AdminBack("Confirm with a valid code and current password.");
        return AdminBack(await store.CreateCouponAsync(Person,input,ct)?"Coupon created. Share the code you entered.":"Coupon could not be created.");
    }
    [HttpPost("Admin/DisableCoupon"),RequestSizeLimit(8192)]
    public async Task<IActionResult> DisableCoupon(BillingAdminInput input,CancellationToken ct)
    {
        if(!Admin)return Forbid();
        if(!input.Confirm||!password.VerifyCurrentPassword(Person,input.CurrentPassword))return AdminBack("Confirm with your current password.");
        return AdminBack(await store.DisableCouponAsync(Person,input.Id,ct)?"Coupon disabled.":"Coupon unavailable.");
    }

    [HttpPost("Admin/Refund"),RequestSizeLimit(8192)]
    public async Task<IActionResult> Refund(BillingAdminInput input,CancellationToken ct)
    {
        if(!Admin)return Forbid();
        if(!input.Confirm||!password.VerifyCurrentPassword(Person,input.CurrentPassword))return AdminBack("Confirm the full refund and enter your current password.");
        var request=await store.BeginRefundAsync(Person,input.Id,ct);
        if(request is null)return AdminBack("This payment cannot be refunded.");
        bool success;
        try{success=await provider.RefundAsync(request,ct);}
        catch(BillingProviderException){success=false;}
        await store.CompleteRefundAsync(Person,request,success,ct);
        if(!success)return AdminBack("Refund requires confirmation. Retry this same request or contact support.");
        var order=await store.GetAdminOrderAsync(request.OrderId,ct);
        if(order?.SubscriptionReference is null){await store.MarkCancellationAttentionAsync(Person,request.OrderId,false,ct);return AdminBack("Refund confirmed; subscription cancellation requires attention.");}
        try{await provider.CancelAsync(order,ct);await store.MarkCancellationAttentionAsync(Person,order.Id,true,ct);return AdminBack("Refund and subscription cancellation confirmed.");}
        catch(BillingProviderException){await store.MarkCancellationAttentionAsync(Person,order.Id,false,ct);return AdminBack("Refund confirmed; recurring cancellation requires attention.");}
    }

    [HttpPost("Admin/RetryProvisioning"), RequestSizeLimit(8192)]
    public async Task<IActionResult> RetryProvisioning(BillingAdminInput input, CancellationToken cancellationToken)
    {
        if (!Admin) return Forbid();
        if (!ModelState.IsValid || !password.VerifyCurrentPassword(Person, input.CurrentPassword))
            return AdminBack("Confirm with your current password.");
        return AdminBack(await store.RetryProvisioningAsync(Person, input.Id, cancellationToken)
            ? "Installation retry queued." : "This installation is unavailable for retry.");
    }

    [HttpPost("Admin/RetryCancellation"),RequestSizeLimit(8192)]
    public async Task<IActionResult> RetryCancellation(BillingAdminInput input,CancellationToken ct)
    {
        if(!Admin)return Forbid();
        if(!input.Confirm||!password.VerifyCurrentPassword(Person,input.CurrentPassword))return AdminBack("Confirm recurring cancellation with your current password.");
        var order=await store.GetAdminOrderAsync(input.Id,ct);
        if(order is null||order.Status!="refunded"||order.Provider!=options.Mode||order.SubscriptionReference is null)return AdminBack("Subscription is unavailable.");
        try{await provider.CancelAsync(order,ct);await store.MarkCancellationAttentionAsync(Person,order.Id,true,ct);return AdminBack("Recurring cancellation confirmed.");}
        catch(BillingProviderException){await store.MarkCancellationAttentionAsync(Person,order.Id,false,ct);return AdminBack("Recurring cancellation requires attention.");}
    }
}

// A bounded, anonymous Stripe test webhook authenticates the raw body rather than the browser session.
[AllowAnonymous]
[Route("billing/webhook")]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class BillingWebhookController(BillingOptions options,IPaymentProvider provider,BillingStore store):Controller
{
    [HttpPost,IgnoreAntiforgeryToken,RequestSizeLimit(131072),EnableRateLimiting("billing-webhook")]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        if(options.Mode!="stripe_test")return NotFound();
        using var body=new MemoryStream();await Request.Body.CopyToAsync(body,ct);
        if(body.Length>131072)return BadRequest();
        var bytes=body.ToArray();var signature=Request.Headers["Stripe-Signature"].ToString();
        if(!BillingWebhookSignature.Verify(bytes,signature,options.WebhookSecret,DateTimeOffset.UtcNow))return BadRequest();
        try
        {
            var notice=await provider.ParseEventAsync(bytes,signature,ct);
            if(notice is null)return Ok();
            return await store.ApplyAsync(notice,ct)?Ok():StatusCode(503);
        }
        catch(BillingProviderException){return StatusCode(503);}
    }
}
