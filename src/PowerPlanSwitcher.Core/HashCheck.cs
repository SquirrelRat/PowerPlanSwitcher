using System.Security.Cryptography;

namespace PowerPlanSwitcher.Core;

/// <summary>
/// Checks a downloaded file against the text of a .sha256 release asset
/// ("<hex>  filename"). A mismatch or unreadable text is simply false.
/// </summary>
public static class HashCheck
{
    private const int BufferSize = 81920;

    /// <summary>Parses the expected hash (first token) from a .sha256 asset text.</summary>
    public static bool TryParseExpected(string? sha256AssetText, out byte[] expected)
    {
        expected = Array.Empty<byte>();

        if (string.IsNullOrWhiteSpace(sha256AssetText))
        {
            return false;
        }

        // Trim() does not remove a UTF-8 BOM read as U+FEFF, so strip it too.
        string hex = sha256AssetText
            .Trim().TrimStart('\uFEFF')
            .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault()?
            .ToLowerInvariant()
            ?? string.Empty;

        if (hex.Length != 64)
        {
            return false;
        }

        try
        {
            expected = Convert.FromHexString(hex);
            return true;
        }
        catch (FormatException)
        {
            // Not hexadecimal; not a hash we can check against.
            expected = Array.Empty<byte>();
            return false;
        }
    }

    /// <summary>Constant-time comparison of two SHA-256 hashes.</summary>
    public static bool HashesEqual(byte[] expected, byte[] actual) =>
        expected.Length == 32
        && actual.Length == 32
        && CryptographicOperations.FixedTimeEquals(expected, actual);

    /// <summary>Incrementally hashes everything readable from <paramref name="data"/>.</summary>
    public static byte[] ComputeSha256(Stream data)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        int read;
        while ((read = data.Read(buffer, 0, buffer.Length)) > 0)
        {
            hasher.AppendData(buffer, 0, read);
        }

        return hasher.GetHashAndReset();
    }

    public static bool Verify(string? sha256AssetText, byte[] fileBytes)
    {
        if (fileBytes.Length == 0 || !TryParseExpected(sha256AssetText, out byte[] expected))
        {
            return false;
        }

        return HashesEqual(expected, SHA256.HashData(fileBytes));
    }

    /// <summary>Streams <paramref name="data"/> through SHA-256 and compares.</summary>
    public static bool Verify(string? sha256AssetText, Stream data)
    {
        if (!TryParseExpected(sha256AssetText, out byte[] expected) || !data.CanRead)
        {
            return false;
        }

        return HashesEqual(expected, ComputeSha256(data));
    }

    /// <summary>Streams the file at <paramref name="path"/> through SHA-256 and compares.</summary>
    public static bool VerifyFile(string? sha256AssetText, string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return stream.Length > 0 && Verify(sha256AssetText, stream);
        }
        catch (Exception)
        {
            // An unreadable file is simply not verified.
            return false;
        }
    }
}
