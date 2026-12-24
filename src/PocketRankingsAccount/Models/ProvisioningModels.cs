namespace PocketRankingsAccount.Models;

// Gives the executor only the installation scope and a one-time lease credential.
public sealed record ProvisioningClaim(Guid Installation, string Slug, string Action, string Origin, string ImageId,
    string Lease, DateTimeOffset LeaseExpiresAt);

// Bound reports contain bounded reason codes, public key material and a backup checksum.
public sealed record ProvisioningReport(Guid Installation, string? Lease, string? Step, string? Failure,
    Guid? OrganizerKeyId, string? OrganizerPublicKey, string? BackupSha256);
