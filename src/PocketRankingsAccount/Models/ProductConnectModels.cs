namespace PocketRankingsAccount.Models;

// Renders one fixed-destination form post so the signed proof never appears in a browser URL.
public sealed record ProductConnectViewModel(string ProductName, string CallbackUrl, string Token, string State);
