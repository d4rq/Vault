using System.Security.Cryptography;

namespace Vault.Api.Infrastructure.Services.Cryptography;

internal static class ShamirSecretSharing
{
    // A share is one nonzero x coordinate followed by one y per secret byte.
    public static byte[][] Split(ReadOnlySpan<byte> secret, int count, int threshold)
    {
        var shares = new byte[count][];
        for (var i = 0; i < count; i++)
        {
            shares[i] = new byte[secret.Length + 1];
            shares[i][0] = (byte)(i + 1);
        }

        Span<byte> coefficients = stackalloc byte[threshold];
        try
        {
            for (var b = 0; b < secret.Length; b++)
            {
                coefficients[0] = secret[b];
                RandomNumberGenerator.Fill(coefficients[1..]);
                foreach (var share in shares)
                {
                    var y = coefficients[^1];
                    for (var j = threshold - 2; j >= 0; j--)
                        y = (byte)(Multiply(y, share[0]) ^ coefficients[j]);
                    share[b + 1] = y;
                }
            }
            return shares;
        }
        catch
        {
            foreach (var share in shares)
                CryptographicOperations.ZeroMemory(share);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(coefficients);
        }
    }

    // Caller supplies validated shares with distinct coordinates. Interpolate at x = 0.
    public static byte[] Combine(IReadOnlyCollection<byte[]> shares, int secretSize)
    {
        var secret = new byte[secretSize];
        foreach (var share in shares)
        {
            var numerator = (byte)1;
            var denominator = (byte)1;
            foreach (var other in shares)
            {
                if (share[0] == other[0])
                    continue;
                numerator = Multiply(numerator, other[0]);
                denominator = Multiply(denominator, (byte)(share[0] ^ other[0]));
            }

            var weight = Multiply(numerator, Invert(denominator));
            for (var b = 0; b < secretSize; b++)
                secret[b] ^= Multiply(weight, share[b + 1]);
        }
        return secret;
    }

    private static byte Invert(byte value)
    {
        // In GF(256), inverse(a) = a^254 for a != 0.
        var result = (byte)1;
        for (var exponent = 254; exponent != 0; exponent >>= 1)
        {
            if ((exponent & 1) != 0)
                result = Multiply(result, value);
            value = Multiply(value, value);
        }
        return result;
    }

    private static byte Multiply(byte left, byte right)
    {
        // GF(2^8), reduced modulo x^8 + x^4 + x^3 + x + 1.
        var a = (int)left;
        var b = (int)right;
        var result = 0;
        for (var i = 0; i < 8; i++)
        {
            result ^= a & -(b & 1);
            a = ((a << 1) & 0xff) ^ (0x1b & -(a >> 7));
            b >>= 1;
        }
        return (byte)result;
    }
}
