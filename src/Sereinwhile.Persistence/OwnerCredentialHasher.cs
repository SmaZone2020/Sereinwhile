using System.Globalization;
using System.Security.Cryptography;

namespace Sereinwhile.Persistence;

/// <summary>
/// Validates the owner credential shape before hashing. The credential is never
/// trimmed or logged; it is treated as an exact secret string.
/// </summary>
public static class OwnerCredentialRules
{
    public const int MinimumLength = 12;
    public const int MaximumLength = 256;

    public static bool IsValid(string? credential)
    {
        if (string.IsNullOrEmpty(credential)
            || credential.Length < MinimumLength
            || credential.Length > MaximumLength)
        {
            return false;
        }

        if (char.IsWhiteSpace(credential[0]) || char.IsWhiteSpace(credential[^1]))
        {
            return false;
        }

        return !credential.Any(char.IsControl);
    }
}

/// <summary>
/// PBKDF2-SHA256 hash encoding for the single owner credential. Only the encoded
/// hash is persisted; verification uses a constant-time comparison. The plaintext
/// credential is never stored, logged or returned.
/// </summary>
public static class OwnerCredentialHasher
{
    private const string Algorithm = "pbkdf2-sha256";
    private const int Iterations = 600_000;
    private const int MaximumIterations = 5_000_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static string Hash(string credential)
    {
        if (string.IsNullOrEmpty(credential))
        {
            throw new ArgumentException("A credential is required.", nameof(credential));
        }

        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            credential,
            salt,
            Iterations,
            HashAlgorithmName.SHA256,
            HashBytes);
        return string.Join(
            '$',
            Algorithm,
            Iterations.ToString(CultureInfo.InvariantCulture),
            Convert.ToBase64String(salt),
            Convert.ToBase64String(hash));
    }

    public static bool Verify(string credential, string encoded)
    {
        if (string.IsNullOrEmpty(credential) || string.IsNullOrEmpty(encoded))
        {
            return false;
        }

        string[] parts = encoded.Split('$');
        if (parts.Length != 4 || !string.Equals(parts[0], Algorithm, StringComparison.Ordinal))
        {
            return false;
        }

        if (!int.TryParse(
                parts[1],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int iterations)
            || iterations is < 1 or > MaximumIterations)
        {
            return false;
        }

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length is < 8 or > 64 || expected.Length is < 16 or > 64)
        {
            return false;
        }

        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(
            credential,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
