using System.IO;
using System.Security.Cryptography;

namespace PowerPlanSwitcher.Core.Tests;

public sealed class HashCheckTests
{
    private static readonly byte[] Payload =
        "Power Plan Switcher update payload"u8.ToArray();

    private static string Hex(byte[] bytes) =>
        Convert.ToHexString(bytes);

    [Fact]
    public void Verify_TrueForTheMatchingHash()
    {
        string assetText = Hex(SHA256.HashData(Payload)) + "  PowerPlanSwitcher.exe";

        Assert.True(HashCheck.Verify(assetText, Payload));
    }

    [Fact]
    public void Verify_TrueForUppercaseHexAndTrailingWhitespace()
    {
        string assetText = Hex(SHA256.HashData(Payload)).ToUpperInvariant() + "  PowerPlanSwitcher.exe\r\n";

        Assert.True(HashCheck.Verify(assetText, Payload));
    }

    [Fact]
    public void Verify_FalseForADifferentPayload()
    {
        string assetText = Hex(SHA256.HashData(Payload)) + "  PowerPlanSwitcher.exe";
        byte[] other = "something else"u8.ToArray();

        Assert.False(HashCheck.Verify(assetText, other));
    }

    [Fact]
    public void Verify_FalseForAGarbledAssetText()
    {
        Assert.False(HashCheck.Verify("not a hash", Payload));
        Assert.False(HashCheck.Verify("", Payload));
        Assert.False(HashCheck.Verify(null, Payload));
    }

    [Fact]
    public void Verify_FalseForAHashOfTheWrongLength()
    {
        string shortHex = Hex(SHA256.HashData(Payload))[..32];

        Assert.False(HashCheck.Verify(shortHex + "  PowerPlanSwitcher.exe", Payload));
    }

    [Fact]
    public void VerifyStream_MatchesAndMismatches()
    {
        string assetText = Hex(SHA256.HashData(Payload)) + "  PowerPlanSwitcher.exe";

        using var matching = new MemoryStream(Payload);
        Assert.True(HashCheck.Verify(assetText, matching));

        using var other = new MemoryStream("nope"u8.ToArray());
        Assert.False(HashCheck.Verify(assetText, other));
    }

    [Fact]
    public void VerifyFile_MatchesAndMissingFileIsFalse()
    {
        string path = Path.Combine(Path.GetTempPath(), "pps-hash-" + Guid.NewGuid().ToString("n") + ".bin");
        string assetText = Hex(SHA256.HashData(Payload)) + "  PowerPlanSwitcher.exe";
        try
        {
            File.WriteAllBytes(path, Payload);
            Assert.True(HashCheck.VerifyFile(assetText, path));
            Assert.False(HashCheck.VerifyFile(assetText, path + ".missing"));
        }
        finally
        {
            try { File.Delete(path); } catch (Exception) { }
        }
    }

    [Fact]
    public void Verify_AcceptsABomPrefixedAssetText()
    {
        string assetText = "\uFEFF" + Hex(SHA256.HashData(Payload)) + "  PowerPlanSwitcher.exe";

        Assert.True(HashCheck.Verify(assetText, Payload));
    }

    [Fact]
    public void TryParseExpected_AndHashesEqual()
    {
        string assetText = Hex(SHA256.HashData(Payload)) + "  PowerPlanSwitcher.exe";

        Assert.True(HashCheck.TryParseExpected(assetText, out byte[] expected));
        Assert.Equal(SHA256.HashData(Payload), expected);
        Assert.True(HashCheck.HashesEqual(expected, SHA256.HashData(Payload)));
        Assert.False(HashCheck.HashesEqual(expected, SHA256.HashData("other"u8.ToArray())));
        Assert.False(HashCheck.TryParseExpected("garbage", out _));
    }
}
