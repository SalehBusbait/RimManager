using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using RimManager.Core.Abstractions;
using RimManager.Core.Github;
using RimManager.Integrations.Updates;
using RimManager.Storage;

namespace RimManager.App.Services;

/// <summary>
/// What a check concluded. The distinction the caller needs is not "advice or no
/// advice" but "did the check happen": a failure and an up-to-date verdict are opposite
/// answers, and collapsing them into one null is how the manual check came to report
/// "You are up to date" at a machine with no network.
/// </summary>
/// <param name="Failed">True when the check could not be completed at all.</param>
/// <param name="Advice">The update worth offering, or null when there is none.</param>
public readonly record struct AppUpdateCheck(bool Failed, AppUpdateAdvice? Advice);

/// <summary>
/// The result of trying to install an update. Carries the reason rather than throwing:
/// both call sites are fire-and-forget-shaped (one is a discarded launch task, the other
/// a RelayCommand whose faulted task is rethrown onto the dispatcher), so an escaping
/// exception here is a process kill, not an error message.
/// </summary>
/// <param name="Started">True when the installer is running and the app must now quit.</param>
/// <param name="Failure">A sentence for the status bar and the log, when it did not.</param>
public sealed record AppUpdateInstall(bool Started, string? Failure = null);

/// <summary>
/// The app's own update story, orchestrated: ask GitHub for releases, let the
/// advisor judge them against the running version, and — on request or by the
/// auto-install preference — fetch the installer, verify it, and hand over to it.
/// </summary>
/// <remarks>
/// The check never blocks startup and is silent about failure on the launch path: an
/// update notice is the least important thing in the window, and the one thing it must
/// never do is stop the manager from managing. That silence is the CALLER's choice to
/// make, though, which is why <see cref="CheckAsync"/> reports failure honestly and lets
/// the launch path ignore it and the menu path print it.
/// </remarks>
public sealed class AppUpdateService(IHttpFetcher fetcher, string? currentVersion = null)
{
    // ProjectUrl is a compile-time constant that names this repo; if it ever stops
    // parsing, the loudest possible failure is the right one.
    private static readonly GitHubRepoRef Repo =
        GitHubRepoRef.TryParse(ViewModels.AboutViewModel.ProjectUrl, out var repo)
            ? repo
            : throw new InvalidOperationException("ProjectUrl is not a GitHub repository URL.");

    private readonly IHttpFetcher _fetcher = fetcher;
    private readonly GitHubReleasesClient _client = new(fetcher);
    private readonly AppUpdater _updater = new();
    private readonly string? _currentVersion = currentVersion ?? CurrentVersion;

    /// <summary>The version this binary reports, pre-release suffix intact.</summary>
    public static string? CurrentVersion => Assembly.GetEntryAssembly()
        ?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    /// <summary>
    /// True when running the copy the Setup exe installed — the only case where
    /// "Update now" can mean an in-place upgrade rather than a second install.
    /// </summary>
    public bool CanInstallInPlace => _updater.IsInstalledViaSetup();

    /// <summary>
    /// Checks quietly. Both callers ask once and act on the answer, so nothing is
    /// remembered here — a stored verdict with no reader is how the last one rotted.
    /// </summary>
    public async Task<AppUpdateCheck> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            var releases = await _client.GetReleasesAsync(Repo, ct: ct).ConfigureAwait(false);
            return new AppUpdateCheck(Failed: false, AppUpdateAdvisor.Advise(_currentVersion, releases));
        }
        catch
        {
            // Offline, rate-limited, DNS-less, or a response we could not parse: all of
            // them mean "we do not know", which is not "there is nothing".
            return new AppUpdateCheck(Failed: true, Advice: null);
        }
    }

    /// <summary>
    /// Downloads the installer, verifies it against the release's published size and
    /// checksum, and starts it silently. The caller must close the application when
    /// <see cref="AppUpdateInstall.Started"/> is true — the installer waits for the
    /// process, and its fixed AppId makes the run an in-place upgrade.
    /// </summary>
    /// <remarks>
    /// Never throws. Every failure — no installer asset, a portable copy, a dropped
    /// connection, a full disk, a checksum mismatch, an antivirus blocking the launch —
    /// comes back as a sentence the caller can show and log.
    /// </remarks>
    public async Task<AppUpdateInstall> DownloadAndRunInstallerAsync(
        AppUpdateAdvice advice, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (advice.Installer is null)
            return new AppUpdateInstall(false, "This release has no Windows installer.");

        if (!CanInstallInPlace)
            return new AppUpdateInstall(false, "This copy was not installed by the setup program.");

        try
        {
            var expected = await PublishedHashAsync(advice, ct).ConfigureAwait(false);

            var path = await _updater.DownloadAsync(
                advice.Installer.DownloadUrl, advice.Installer.Name,
                advice.Installer.Size, expected, progress, ct).ConfigureAwait(false);

            _updater.RunInstaller(path);
            return new AppUpdateInstall(true);
        }
        catch (OperationCanceledException)
        {
            return new AppUpdateInstall(false, "The update was cancelled.");
        }
        catch (Exception ex)
        {
            return new AppUpdateInstall(false, $"The update could not be installed: {ex.Message}");
        }
    }

    /// <summary>
    /// The installer's digest from the release's <c>SHA256SUMS.txt</c>, or null when the
    /// release publishes none — every release up to beta.3 predates it, and a missing
    /// manifest must downgrade the check to size rather than block updating. A manifest
    /// we cannot fetch is treated the same way: this is one line of defence, not a gate.
    /// </summary>
    private async Task<string?> PublishedHashAsync(AppUpdateAdvice advice, CancellationToken ct)
    {
        if (advice.Checksums is null || advice.Installer is null) return null;
        if (!ReleaseDownloadPolicy.IsTrustedDownloadUrl(advice.Checksums.DownloadUrl)) return null;

        try
        {
            var text = await _fetcher
                .GetStringAsync(advice.Checksums.DownloadUrl, ct).ConfigureAwait(false);
            return ReleaseDownloadPolicy.Sha256For(text, advice.Installer.Name);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The fallback for portable and non-Windows copies: the release page.</summary>
    public void OpenReleasePage(AppUpdateAdvice advice)
    {
        if (!string.IsNullOrEmpty(advice.PageUrl)) new ShellUriLauncher().Launch(advice.PageUrl);
    }
}
