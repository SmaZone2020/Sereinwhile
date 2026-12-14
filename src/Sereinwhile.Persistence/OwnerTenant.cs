using System.Security.Cryptography;
using System.Text;

namespace Sereinwhile.Persistence;

/// <summary>
/// Deterministic tenant identity for the single local owner. The owner string is
/// never stored in the outbox; only the derived UUID is used as the tenant key.
/// </summary>
public static class OwnerTenant
{
    public static Guid ForOwner(string ownerUserId)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId) || ownerUserId.Length > 128)
        {
            throw new ArgumentException("A bounded owner id is required.", nameof(ownerUserId));
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"sereinwhile-tenant:{ownerUserId}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}
