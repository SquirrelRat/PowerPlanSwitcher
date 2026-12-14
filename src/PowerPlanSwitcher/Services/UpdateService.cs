using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows.Threading;
using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;

namespace PowerPlanSwitcher.Services;

/// <summary>
/// Checks GitHub for a newer release and installs it on request. Every
/// network call and file move is best effort: a failure sets a short status
/// line and nothing else happens.
/// </summary>
public sealed class UpdateService
{
    private const string LatestReleaseUrl =
        "https://api.github.com/repos/SquirrelRat/PowerPlanSwitcher/releases/latest";
    private const string DownloadFileName = "update-download.exe";

    private static readonly TimeSpan MinimumCheckInterval = TimeSpan.FromHours(24);

    // The HttpClient itself has no total timeout (a slow link must be able to
    // finish a large self-contained download); each operation gets its own
    // generous cancellation deadline instead.
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);

    private static HttpClient? _sharedClient;

    private readonly AppState _state;
    private readonly string _dataDirectory;
    private readonly Func<DateTimeOffset> _now;
    private readonly HttpClient _client;
    private readonly Dispatcher _dispatcher;
    private readonly UpdateStateStore _store;
    private readonly Func<string?> _exePath;
    private readonly Func<string, SignatureStatus> _signatureCheck;
    private readonly Func<bool> _selfContained;
    private bool _applying;
    private bool _checking;

    public UpdateService(
        AppState state,
        string dataDirectory,
        Func<DateTimeOffset>? now = null,
        HttpClient? client = null,
        Dispatcher? dispatcher = null,
        Func<string?>? exePath = null,
        Func<string, SignatureStatus>? signatureCheck = null,
        Func<bool>? selfContained = null)
    {
        _state = state;
        _dataDirectory = dataDirectory;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _client = client ?? (_sharedClient ??= CreateClient());
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
        _store = new UpdateStateStore(dataDirectory);
        _exePath = exePath ?? (() => Environment.ProcessPath);
        _signatureCheck = signatureCheck ?? AuthenticodeVerifier.Check;
        _selfContained = selfContained ?? DeploymentInfo.IsSelfContained;
    }

    /// <summary>
    /// The exe to start after the app exits, set by a successful
    /// <see cref="ApplyAsync"/>. Starting it earlier would trip the
    /// single-instance check against the process still shutting down.
    /// </summary>
    public string? RestartPath { get; private set; }

    /// <summary>
    /// Looks for a newer release. Automatic checks respect the user's toggle
    /// and the 24-hour gate; a forced (manual) check skips both — clicking
    /// the button is explicit consent — but still stamps the last-check time.
    /// Single-flight: a second call while one is running is a no-op. Never throws.
    /// </summary>
    public async Task CheckAsync(bool force = false)
    {
        if (_checking)
        {
            return;
        }

        _checking = true;
        try
        {
            if (!force && !_state.Config.CheckForUpdates)
            {
                return;
            }

            DateTimeOffset now = _now();
            DateTimeOffset? last = _store.Load().LastCheckUtc;

            if (!force && last is not null && now - last.Value < MinimumCheckInterval)
            {
                return;
            }

            OnUi(() =>
            {
                _state.UpdateChecking = true;
                _state.UpdateStatus = "Checking for updates...";
                _state.NotifyChanged();
            });

            using var checkCts = new CancellationTokenSource(CheckTimeout);
            string json = await _client.GetStringAsync(LatestReleaseUrl, checkCts.Token).ConfigureAwait(false);

            // Match the running flavour so a winget/self-contained install
            // stays self-contained after updating.
            ReleaseAssets? release = ReleaseFeed.Parse(json, _selfContained());

            if (release is null
                || !UpdateVersion.TryParse(release.Tag, out Version? available))
            {
                OnUi(() =>
                {
                    _state.PendingUpdate = null;
                    _state.UpdateStatus = force ? "Could not check for updates." : null;
                    _state.UpdateChecking = false;
                    _state.NotifyChanged();
                });
                return;
            }

            // Stamp the check time only now that a usable response arrived, so
            // one offline boot does not defer the next automatic check by 24h.
            _store.Save(new UpdateState(now));

            bool newer = UpdateVersion.IsNewer(release.Tag, AppInfo.Version);

            try
            {
                AppLog.Info(newer
                    ? "update available: " + release.Tag
                    : "update check: up to date");
            }
            catch (Exception)
            {
            }

            OnUi(() =>
            {
                _state.PendingUpdate = newer
                    ? new PendingUpdate(available.ToString(), release.ExeUrl, release.HashUrl, release.ReleasePageUrl)
                    : null;
                _state.UpdateStatus = newer ? null : force ? "You're up to date." : null;
                _state.UpdateChecking = false;
                _state.NotifyChanged();
            });
        }
        catch (Exception)
        {
            // Offline, GitHub down, or anything else.
            OnUi(() =>
            {
                _state.UpdateStatus = force
                    ? "Could not check for updates."
                    : "Could not check for updates; will try again tomorrow.";
                _state.UpdateChecking = false;
                _state.NotifyChanged();
            });
        }
        finally
        {
            _checking = false;
        }
    }

    /// <summary>
    /// Downloads the pending update, checks its hash, and swaps it in.
    /// Returns true when the new version is in place and the app should
    /// restart; <see cref="RestartPath"/> names the exe to start on the way
    /// out. Never throws.
    /// </summary>
    public async Task<bool> ApplyAsync()
    {
        PendingUpdate? update = _state.PendingUpdate;

        if (update is null || _applying)
        {
            return false;
        }

        _applying = true;

        string downloadPath = Path.Combine(_dataDirectory, DownloadFileName);
        string hashPath = downloadPath + ".sha256";

        try
        {
            OnUi(() =>
            {
                _state.UpdateStatus = "Downloading update...";
                _state.NotifyChanged();
            });

            Directory.CreateDirectory(_dataDirectory);

            using var downloadCts = new CancellationTokenSource(DownloadTimeout);
            CancellationToken token = downloadCts.Token;

            string hashText = await _client.GetStringAsync(update.HashUrl, token).ConfigureAwait(false);
            if (!HashCheck.TryParseExpected(hashText, out byte[] expectedHash))
            {
                DeleteQuietly(downloadPath);
                DeleteQuietly(hashPath);
                OnUi(() =>
                {
                    _state.UpdateStatus = "The downloaded update did not match its checksum; nothing was changed.";
                    _state.NotifyChanged();
                });
                return false;
            }

            // Stream to disk with an incremental hash: the whole exe (tens of
            // MB for a self-contained build) is never held in memory.
            bool checksumOk;
            using (var response = await _client.GetAsync(
                       update.ExeUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();

                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var destination = new FileStream(
                    downloadPath, FileMode.Create, FileAccess.Write, FileShare.None,
                    bufferSize: 81920, useAsync: true);
                await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);

                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    hasher.AppendData(buffer, 0, read);
                    total += read;
                }

                checksumOk = total > 0 && HashCheck.HashesEqual(expectedHash, hasher.GetHashAndReset());
            }

            if (!checksumOk)
            {
                DeleteQuietly(downloadPath);
                DeleteQuietly(hashPath);
                OnUi(() =>
                {
                    _state.UpdateStatus = "The downloaded update did not match its checksum; nothing was changed.";
                    _state.NotifyChanged();
                });
                return false;
            }

            // Authenticode: reject a present-but-invalid signature outright.
            // Unsigned downloads still proceed (current releases are unsigned)
            // but are logged, so the checksum remains the only guarantee.
            SignatureStatus signature = _signatureCheck(downloadPath);
            if (signature == SignatureStatus.Invalid)
            {
                AppLog.Error("downloaded update has an invalid signature; refusing to install");
                DeleteQuietly(downloadPath);
                DeleteQuietly(hashPath);
                OnUi(() =>
                {
                    _state.UpdateStatus = "The downloaded update has an invalid signature; nothing was changed.";
                    _state.NotifyChanged();
                });
                return false;
            }

            if (signature == SignatureStatus.Unsigned)
            {
                AppLog.Warn("downloaded update is unsigned; installing on checksum alone (sign releases to enable signature verification)");
            }
            else if (signature == SignatureStatus.Unavailable)
            {
                AppLog.Warn("could not verify the downloaded update's signature; installing on checksum alone");
            }
            else
            {
                AppLog.Info("downloaded update signature verified");
            }

            string? exePath = _exePath();

            if (exePath is null)
            {
                OnUi(() =>
                {
                    _state.UpdateStatus = "The update could not be installed; opening the release page instead.";
                    _state.NotifyChanged();
                });
                OpenPage(update.ReleasePageUrl);
                return false;
            }

            string targetPath = exePath;

            string oldPath = exePath + ".old";

            try
            {
                File.Move(exePath, oldPath, overwrite: true);
            }
            catch (Exception)
            {
                // The exe sits somewhere we cannot rename (for example
                // Program Files): point the user at the download instead.
                DeleteQuietly(downloadPath);
                OnUi(() =>
                {
                    _state.UpdateStatus = "The app cannot update itself here; opening the release page instead.";
                    _state.NotifyChanged();
                });
                OpenPage(update.ReleasePageUrl);
                return false;
            }

            try
            {
                File.Move(downloadPath, exePath);
            }
            catch (Exception)
            {
                // Put the old exe back before giving up, so nothing is lost.
                try
                {
                    File.Move(oldPath, exePath, overwrite: true);
                }
                catch (Exception)
                {
                    // Both moves failed: the install needs manual repair, and
                    // saying "nothing was changed" would hide that.
                    try
                    {
                        AppLog.Error(
                            "update swap failed halfway; rename " + oldPath + " back to " + exePath +
                            " by hand to repair the install");
                    }
                    catch (Exception)
                    {
                    }

                    OnUi(() =>
                    {
                        _state.UpdateStatus =
                            "The update failed halfway. Open the settings folder and rename " +
                            Path.GetFileName(oldPath) + " back to " + Path.GetFileName(targetPath) +
                            " to repair the install.";
                        _state.NotifyChanged();
                    });
                    return false;
                }

                DeleteQuietly(downloadPath);
                OnUi(() =>
                {
                    _state.UpdateStatus = "The update could not be installed; nothing was changed.";
                    _state.NotifyChanged();
                });
                return false;
            }

            OnUi(() =>
            {
                _state.UpdateStatus = $"Updated to {update.Version}; restarting.";
                _state.NotifyChanged();
            });

            try
            {
                AppLog.Info("update installed: " + update.Version);
            }
            catch (Exception)
            {
            }

            RestartPath = exePath;

            return true;
        }
        catch (Exception)
        {
            DeleteQuietly(downloadPath);
            DeleteQuietly(hashPath);
            OnUi(() =>
            {
                _state.UpdateStatus = "The update could not be downloaded; will try again when you click update.";
                _state.NotifyChanged();
            });
            return false;
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>Removes the leftover exe from a previous self-update.</summary>
    public static void TryDeleteOldExe()
    {
        try
        {
            string? exePath = Environment.ProcessPath;

            if (exePath is not null)
            {
                DeleteQuietly(exePath + ".old");
            }
        }
        catch (Exception)
        {
        }
    }

    private static HttpClient CreateClient()
    {
        // No total timeout: per-operation CancellationTokenSource deadlines in
        // CheckAsync/ApplyAsync bound each request instead.
        var client = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd("PowerPlanSwitcher/" + AppInfo.Version);

        return client;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void OpenPage(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }

    /// <summary>State is single threaded on the UI thread; keep writes there.</summary>
    private void OnUi(Action action)
    {
        try
        {
            if (_dispatcher.CheckAccess())
            {
                action();
                return;
            }

            _dispatcher.BeginInvoke(action);
        }
        catch (Exception)
        {
        }
    }
}
