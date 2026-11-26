using System.Security.Cryptography;
using System.Text;

namespace Smallnotebooks.Auth;

// Migration-only verifier for the old unsalted SHA-256 hashes.
// It is never used to store a new password.
public static class LegacySha256
{
    public static bool Verify(string? hex, string? password)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return false;

        byte[] expected;
        try
        {
            expected = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return false;
        }

        if (expected.Length != SHA256.HashSizeInBytes)
            return false;

        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(password ?? ""));
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
