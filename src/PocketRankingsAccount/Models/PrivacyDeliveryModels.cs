namespace PocketRankingsAccount.Models;

// Durable delivery scope and one fenced network attempt; the bearer itself is never persisted.
public sealed record PrivacyDeliveryClaim(Guid RequestId, Guid PersonId, string Product, string Installation,
    Guid AttemptId, string Endpoint, Guid ReceiptKeyId, string ReceiptPublicKeyPem, int AttemptCount);
public sealed record PrivacyDeliveryReceipt(string Product, string Installation, Guid RequestId, Guid AttemptId,
    Guid KeyId, bool Completed, bool Duplicate, long IssuedAt, string Signature);
public sealed record PrivacyAttemptOutcome(bool Completed, bool Retryable, int? HttpStatus, string Code);
public sealed record PrivacyDeliveryStatus(long Pending, long InFlight, long Completed, long NeedsAttention,
    long AwaitingConfiguration, long LeaguePending);
