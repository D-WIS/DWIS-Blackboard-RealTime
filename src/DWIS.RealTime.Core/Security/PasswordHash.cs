using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DWIS.RealTime.Core.Security;

/// <summary>
/// The password hash of the users file (decision D-67): <c>pbkdf2-sha256$iterations$salt$hash</c>, the salt and the
/// hash in base64, PBKDF2 with SHA-256, 16 bytes of salt, 32 bytes of hash, 600,000 iterations when made here.
/// </summary>
public static class PasswordHash
{
    /// <summary>The scheme name at the front of every hash.</summary>
    public const string Scheme = "pbkdf2-sha256";

    /// <summary>The iterations a new hash uses.</summary>
    public const int DefaultIterations = 600_000;

    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    /// <summary>Makes a hash of the password with a fresh salt.</summary>
    public static string Make(string password, int iterations = DefaultIterations)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 1);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"{Scheme}${iterations.ToString(CultureInfo.InvariantCulture)}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>True when the password matches the hash; false for a wrong password or a hash this class cannot read.</summary>
    public static bool Verify(string password, string hash)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (!TryParse(hash, out var iterations, out var salt, out var expected))
        {
            return false;
        }
        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>True when the text is a hash this class can read.</summary>
    public static bool IsWellFormed(string? hash) => TryParse(hash, out _, out _, out _);

    private static bool TryParse(string? hash, out int iterations, out byte[] salt, out byte[] expected)
    {
        iterations = 0;
        salt = [];
        expected = [];
        if (string.IsNullOrWhiteSpace(hash))
        {
            return false;
        }
        var parts = hash.Split('$');
        if (parts.Length != 4 || !parts[0].Equals(Scheme, StringComparison.Ordinal))
        {
            return false;
        }
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations) || iterations < 1)
        {
            return false;
        }
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }
        return salt.Length > 0 && expected.Length > 0;
    }
}
