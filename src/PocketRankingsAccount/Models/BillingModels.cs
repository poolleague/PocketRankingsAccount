using System.ComponentModel.DataAnnotations;

namespace PocketRankingsAccount.Models;

public static class TournamentBillingPlan
{
    public const int MonthlyCents = 599;
    public const string Currency = "usd";
    public const string Code = "tournament_intro";
}

public sealed record BillingOrder(Guid Id, Guid Owner, string Slug, string Provider, string Status,
    Guid? CouponId, int PercentOff, DateTimeOffset CreatedAt, DateTimeOffset? PaidUntil,
    string? SubscriptionReference = null, string? CustomerReference = null, string? ProvisioningStatus = null, string DecisionCode = "", string? CheckoutReference = null, string? ProvisionedOrigin = null);
public sealed record BillingInvoice(Guid Id, Guid OrderId, int Amount, int Refunded, DateTimeOffset PaidAt,
    DateTimeOffset PeriodEnd, string Status, string? PaymentReference = null);
public sealed record BillingCoupon(Guid Id, string Hint, int Percent, int Maximum, int Used, DateTimeOffset ExpiresAt, bool Enabled);
public sealed record BillingDashboard(bool Enabled, bool Fixture, string Domain, IReadOnlyList<BillingOrder> Orders,
    IReadOnlyList<BillingInvoice> Invoices, string? Message = null);
public sealed record BillingAdminPage(IReadOnlyList<BillingCoupon> Coupons, IReadOnlyList<BillingOrder> Orders,
    IReadOnlyList<BillingInvoice> Invoices, string? Message = null);
public sealed record CheckoutDestination(string Url, string? ProviderSession = null);
public sealed record RefundCommand(Guid RequestId, Guid InvoiceId, Guid OrderId, string PaymentReference, int Amount);
public sealed record ProviderNotice(string EventId, Guid OrderId, string Kind, DateTimeOffset ObservedAt,
    string? Subscription = null, string? Customer = null, string? Invoice = null, string? Payment = null,
    int Amount = 0, DateTimeOffset? PaidUntil = null);

public sealed class BillingCheckoutInput
{
    [Required, StringLength(40, MinimumLength=3)] public string InstallationName { get; set; } = "";
    [StringLength(32)] public string? Coupon { get; set; }
}

public sealed class BillingCouponInput
{
    [Required, StringLength(32, MinimumLength=5)] public string Code { get; set; } = "";
    [Range(1,100)] public int Percent { get; set; } = 20;
    [Range(1,10000)] public int Maximum { get; set; } = 10;
    [Range(1,365)] public int ValidDays { get; set; } = 30;
    [Required] public string CurrentPassword { get; set; } = "";
}

public sealed class BillingAdminInput
{
    [Required] public Guid Id { get; set; }
    [Required] public string CurrentPassword { get; set; } = "";
    public bool Confirm { get; set; }
}
