namespace PocketRankingsAccount.Models;

// The registry binds each installation's organizer callback and credential generation to its verified owner.
public sealed record OrganizerConnectTarget(string PublicOrigin, string CallbackUrl, long Generation);
public sealed record OrganizerConnectProof(string CallbackUrl, string Token);

// The private request has one canonical signed representation, never a browser-supplied identity decision.
public sealed record OrganizerAccessRequest(string Installation, Guid KeyId, Guid PersonId, long Generation, Guid HandoffId, long IssuedAt, Guid Nonce);
