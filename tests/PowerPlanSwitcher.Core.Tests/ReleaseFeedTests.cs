using PowerPlanSwitcher.Core;

namespace PowerPlanSwitcher.Core.Tests;

public sealed class ReleaseFeedTests
{
    private const string NormalRelease = """
        {
          "tag_name": "v0.3.1",
          "html_url": "https://github.com/SquirrelRat/PowerPlanSwitcher/releases/tag/v0.3.1",
          "assets": [
            {
              "name": "PowerPlanSwitcher.exe",
              "browser_download_url": "https://github.com/SquirrelRat/PowerPlanSwitcher/releases/download/v0.3.1/PowerPlanSwitcher.exe"
            },
            {
              "name": "PowerPlanSwitcher.exe.sha256",
              "browser_download_url": "https://github.com/SquirrelRat/PowerPlanSwitcher/releases/download/v0.3.1/PowerPlanSwitcher.exe.sha256"
            }
          ]
        }
        """;

    private const string BothFlavoursRelease = """
        {
          "tag_name": "v0.5.0",
          "html_url": "https://github.com/SquirrelRat/PowerPlanSwitcher/releases/tag/v0.5.0",
          "assets": [
            { "name": "PowerPlanSwitcher.exe", "browser_download_url": "https://example.com/PowerPlanSwitcher.exe" },
            { "name": "PowerPlanSwitcher.exe.sha256", "browser_download_url": "https://example.com/PowerPlanSwitcher.exe.sha256" },
            { "name": "PowerPlanSwitcher-selfcontained.exe", "browser_download_url": "https://example.com/PowerPlanSwitcher-selfcontained.exe" },
            { "name": "PowerPlanSwitcher-selfcontained.exe.sha256", "browser_download_url": "https://example.com/PowerPlanSwitcher-selfcontained.exe.sha256" }
          ]
        }
        """;

    [Fact]
    public void Parse_PicksTheAssetPairMatchingTheDeploymentFlavour()
    {
        ReleaseAssets? frameworkDependent = ReleaseFeed.Parse(BothFlavoursRelease);
        ReleaseAssets? selfContained = ReleaseFeed.Parse(BothFlavoursRelease, preferSelfContained: true);

        Assert.Equal("https://example.com/PowerPlanSwitcher.exe", frameworkDependent!.ExeUrl);
        Assert.EndsWith("PowerPlanSwitcher.exe.sha256", frameworkDependent.HashUrl);

        Assert.Equal("https://example.com/PowerPlanSwitcher-selfcontained.exe", selfContained!.ExeUrl);
        Assert.EndsWith("PowerPlanSwitcher-selfcontained.exe.sha256", selfContained.HashUrl);
    }

    [Fact]
    public void Parse_SelfContainedRequestWithoutThatAssetIsNotUsable()
    {
        // The framework-dependent pair alone must not be installed over a
        // self-contained install: that would silently drop the bundled runtime.
        Assert.Null(ReleaseFeed.Parse(NormalRelease, preferSelfContained: true));
        Assert.NotNull(ReleaseFeed.Parse(NormalRelease));
    }

    [Fact]
    public void Parse_ReadsTagAndBothAssetUrls()
    {
        ReleaseAssets? assets = ReleaseFeed.Parse(NormalRelease);

        Assert.NotNull(assets);
        Assert.Equal("v0.3.1", assets.Tag);
        Assert.Equal(
            "https://github.com/SquirrelRat/PowerPlanSwitcher/releases/download/v0.3.1/PowerPlanSwitcher.exe",
            assets.ExeUrl);
        Assert.EndsWith(
            "/PowerPlanSwitcher.exe.sha256",
            assets.HashUrl);
        Assert.Equal(
            "https://github.com/SquirrelRat/PowerPlanSwitcher/releases/tag/v0.3.1",
            assets.ReleasePageUrl);
    }

    [Fact]
    public void Parse_IgnoresExtraAssets()
    {
        string json = NormalRelease.Replace(
            "]",
            ",{ \"name\": \"release-notes.md\", \"browser_download_url\": \"https://example.com/notes\" } ]",
            StringComparison.Ordinal);

        ReleaseAssets? assets = ReleaseFeed.Parse(json);

        Assert.NotNull(assets);
        Assert.EndsWith("/PowerPlanSwitcher.exe", assets.ExeUrl);
    }

    [Fact]
    public void Parse_NullWithoutTheHashAsset()
    {
        string json = NormalRelease.Replace("PowerPlanSwitcher.exe.sha256", "checksums.txt", StringComparison.Ordinal);

        Assert.Null(ReleaseFeed.Parse(json));
    }

    [Fact]
    public void Parse_NullWithoutTheExeAsset()
    {
        string json = NormalRelease.Replace("\"PowerPlanSwitcher.exe\"", "\"other-tool.exe\"", StringComparison.Ordinal);

        Assert.Null(ReleaseFeed.Parse(json));
    }

    [Fact]
    public void Parse_NullWithoutAssets()
    {
        string json = """
            { "tag_name": "v0.3.1", "html_url": "https://example.com", "assets": [] }
            """;

        Assert.Null(ReleaseFeed.Parse(json));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1, 2, 3]")]
    public void Parse_NullOnGarbage(string json)
    {
        Assert.Null(ReleaseFeed.Parse(json));
    }
}
