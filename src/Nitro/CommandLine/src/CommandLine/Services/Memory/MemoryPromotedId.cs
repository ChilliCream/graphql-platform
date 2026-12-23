using System.Security.Cryptography;
using System.Text;

namespace ChilliCream.Nitro.CommandLine.Services.Memory;

/// <summary>
/// Derives a curated memory ID deterministically from its source journal entry ID.
/// </summary>
internal static class MemoryPromotedId
{
    public static string Derive(string journalId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(journalId));
        return MemoryId.FromHash(hash);
    }
}
