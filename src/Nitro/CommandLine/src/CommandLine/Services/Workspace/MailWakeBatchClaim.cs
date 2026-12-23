namespace ChilliCream.Nitro.CommandLine.Services.Workspace;

/// <summary>
/// The claimed batch ID, captured outbox generation, and target agent names.
/// </summary>
internal sealed record MailWakeBatchClaim(
    string BatchId, long ClaimedGeneration, IReadOnlyList<string> Targets);
