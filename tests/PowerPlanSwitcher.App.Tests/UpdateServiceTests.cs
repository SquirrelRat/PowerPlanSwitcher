using System.IO;
using System.Net;
using System.Net.Http;
using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;
using PowerPlanSwitcher.Services;

namespace PowerPlanSwitcher.App.Tests;

// AppLog is a shared static: log-touching test classes must not run in parallel.
[Collection("AppLog")]
public sealed class UpdateServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _logDirectory;

    public UpdateServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "pps-update-service-" + Guid.NewGuid().ToString("n"));
        _logDirectory = Path.Combine(_root, "logs");
        Directory.CreateDirectory(_root);
        AppLog.Configure(_logDirectory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception)
        {
        }
    }

    private static AppState CreateState(string exeUrl, string hashUrl) => new()
    {
        Config = new AppConfig(),
        Plans = new[]
        {
            new PowerPlanInfo(WellKnownPlans.Balanced, "Balanced"),
        },
        PendingUpdate = new PendingUpdate("9.9.9", exeUrl, hashUrl, "https://example.com/page"),
    };

    private static byte[] NewExeBytes => "the new version"u8.ToArray();

    private static string HashAssetFor(byte[] bytes) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant() + "  PowerPlanSwitcher.exe";

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly byte[] _exeBytes;
        private readonly string _hashText;
        private readonly TimeSpan _delay;

        public FakeHandler(byte[] exeBytes, string hashText, TimeSpan delay = default)
        {
            _exeBytes = exeBytes;
            _hashText = hashText;
            _delay = delay;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (_delay > TimeSpan.Zero)
            {
                await Task.Delay(_delay, cancellationToken);
            }

            string url = request.RequestUri?.ToString() ?? string.Empty;

            if (url.EndsWith(".sha256", StringComparison.Ordinal))
            {
                return Text(_hashText);
            }

            return Bytes(_exeBytes);
        }

        private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(text),
        };

        private static HttpResponseMessage Bytes(byte[] bytes) => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
        };
    }

    [Fact]
    public async Task ApplyAsync_SwapsTheExeAndKeepsTheOldOne()
    {
        string exePath = Path.Combine(_root, "app.exe");
        File.WriteAllText(exePath, "old version");
        var state = CreateState("https://example.com/exe", "https://example.com/exe.sha256");
        var service = new UpdateService(
            state,
            _root,
            client: new HttpClient(new FakeHandler(NewExeBytes, HashAssetFor(NewExeBytes))),
            exePath: () => exePath);

        bool applied = await service.ApplyAsync();

        Assert.True(applied);
        Assert.Equal("the new version", File.ReadAllText(exePath));
        Assert.Equal("old version", File.ReadAllText(exePath + ".old"));
        Assert.Equal(exePath, service.RestartPath);
        Assert.False(File.Exists(Path.Combine(_root, "update-download.exe")));
    }

    [Fact]
    public async Task ApplyAsync_BadHashCancelsAndLeavesTheExeAlone()
    {
        string exePath = Path.Combine(_root, "app.exe");
        File.WriteAllText(exePath, "old version");
        var state = CreateState("https://example.com/exe", "https://example.com/exe.sha256");
        var service = new UpdateService(
            state,
            _root,
            client: new HttpClient(new FakeHandler(NewExeBytes, "deadbeef  PowerPlanSwitcher.exe")),
            exePath: () => exePath);

        bool applied = await service.ApplyAsync();

        Assert.False(applied);
        Assert.Equal("old version", File.ReadAllText(exePath));
        Assert.False(File.Exists(exePath + ".old"));
        Assert.False(File.Exists(Path.Combine(_root, "update-download.exe")));
        Assert.Contains("checksum", state.UpdateStatus, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ReleaseHandler : HttpMessageHandler
    {
        private readonly string _tag;

        public ReleaseHandler(string tag) => _tag = tag;

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            string json = $$"""{"tag_name":"{{_tag}}","html_url":"https://example.com/release","assets":[{"name":"PowerPlanSwitcher.exe","browser_download_url":"https://example.com/exe"},{"name":"PowerPlanSwitcher.exe.sha256","browser_download_url":"https://example.com/exe.sha256"}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json),
            });
        }
    }

    private void SeedRecentCheck() =>
        new UpdateStateStore(_root).Save(new UpdateState(DateTimeOffset.UtcNow));

    private static AppState CheckState()
    {
        var state = CreateState("https://example.com/exe", "https://example.com/exe.sha256");
        state.PendingUpdate = null;
        return state;
    }

    [Fact]
    public async Task CheckAsync_RecentLastCheck_AutoSkipsFetch()
    {
        SeedRecentCheck();
        var handler = new ReleaseHandler("v9.9.9");
        var service = new UpdateService(CheckState(), _root, client: new HttpClient(handler));

        await service.CheckAsync();

        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task CheckAsync_RecentLastCheck_ForceFetches()
    {
        SeedRecentCheck();
        var handler = new ReleaseHandler("v9.9.9");
        var state = CheckState();
        var service = new UpdateService(state, _root, client: new HttpClient(handler));

        await service.CheckAsync(force: true);

        Assert.Equal(1, handler.Requests);
        Assert.NotNull(state.PendingUpdate);
        Assert.Equal("9.9.9", state.PendingUpdate.Version);
    }

    [Fact]
    public async Task CheckAsync_ToggleOff_AutoSkipsButForceFetches()
    {
        var state = CheckState();
        state.Config.CheckForUpdates = false;
        var handler = new ReleaseHandler("v9.9.9");
        var service = new UpdateService(state, _root, client: new HttpClient(handler));

        await service.CheckAsync();
        Assert.Equal(0, handler.Requests);

        await service.CheckAsync(force: true);
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task CheckAsync_ForceUpToDate_SetsStatus()
    {
        var handler = new ReleaseHandler("v0.4.0");
        var state = CheckState();
        var service = new UpdateService(state, _root, client: new HttpClient(handler));

        await service.CheckAsync(force: true);

        Assert.Equal("You're up to date.", state.UpdateStatus);
        Assert.False(state.UpdateChecking);
        Assert.Null(state.PendingUpdate);
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("offline");
    }

    [Fact]
    public async Task CheckAsync_FailedCheck_DoesNotStampLastCheckTime()
    {
        var service = new UpdateService(
            CheckState(), _root, client: new HttpClient(new FailingHandler()));

        await service.CheckAsync(force: true);

        Assert.Null(new UpdateStateStore(_root).Load().LastCheckUtc);
    }

    [Fact]
    public async Task CheckAsync_SuccessfulCheck_StampsLastCheckTime()
    {
        var handler = new ReleaseHandler("v0.4.0");
        var service = new UpdateService(CheckState(), _root, client: new HttpClient(handler));

        await service.CheckAsync(force: true);

        Assert.NotNull(new UpdateStateStore(_root).Load().LastCheckUtc);
    }

    [Fact]
    public async Task ApplyAsync_InvalidSignature_RefusesAndLeavesExeAlone()
    {
        string exePath = Path.Combine(_root, "app.exe");
        File.WriteAllText(exePath, "old version");
        var state = CreateState("https://example.com/exe", "https://example.com/exe.sha256");
        var service = new UpdateService(
            state,
            _root,
            client: new HttpClient(new FakeHandler(NewExeBytes, HashAssetFor(NewExeBytes))),
            exePath: () => exePath,
            signatureCheck: _ => SignatureStatus.Invalid);

        bool applied = await service.ApplyAsync();

        Assert.False(applied);
        Assert.Equal("old version", File.ReadAllText(exePath));
        Assert.False(File.Exists(exePath + ".old"));
        Assert.False(File.Exists(Path.Combine(_root, "update-download.exe")));
        // (Status text is marshalled to the UI dispatcher, which the test
        // threadpool continuation cannot pump; the refusal itself is the
        // behaviour under test here.)
    }

    [Fact]
    public void AuthenticodeMapResult_ClassifiesKnownCodes()
    {
        Assert.Equal(SignatureStatus.Valid, AuthenticodeVerifier.MapResult(0));
        Assert.Equal(SignatureStatus.Invalid, AuthenticodeVerifier.MapResult(0x80096010)); // bad digest
        Assert.Equal(SignatureStatus.Invalid, AuthenticodeVerifier.MapResult(0x800B0109)); // untrusted root
        Assert.Equal(SignatureStatus.Invalid, AuthenticodeVerifier.MapResult(0x800B010A)); // chaining
        Assert.Equal(SignatureStatus.Invalid, AuthenticodeVerifier.MapResult(0x800B0101)); // expired
        Assert.Equal(SignatureStatus.Invalid, AuthenticodeVerifier.MapResult(0x800B0112)); // untrusted CA
        Assert.Equal(SignatureStatus.Unsigned, AuthenticodeVerifier.MapResult(0x800B0100)); // no signature
        Assert.Equal(SignatureStatus.Unsigned, AuthenticodeVerifier.MapResult(0x800B0001)); // provider unknown
        Assert.Equal(SignatureStatus.Unavailable, AuthenticodeVerifier.MapResult(0x80070002)); // file missing
    }

    [Fact]
    public async Task ApplyAsync_SecondCallWhileOneIsRunningIsIgnored()
    {
        string exePath = Path.Combine(_root, "app.exe");
        File.WriteAllText(exePath, "old version");
        var state = CreateState("https://example.com/exe", "https://example.com/exe.sha256");
        var service = new UpdateService(
            state,
            _root,
            client: new HttpClient(new FakeHandler(NewExeBytes, HashAssetFor(NewExeBytes), TimeSpan.FromMilliseconds(400))),
            exePath: () => exePath);

        Task<bool> first = Task.Run(() => service.ApplyAsync());
        await Task.Delay(100);
        Task<bool> second = Task.Run(() => service.ApplyAsync());

        bool secondResult = await second;

        Assert.False(secondResult);
        Assert.True(await first);
        Assert.Equal("the new version", File.ReadAllText(exePath));
    }
}
