using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;
using RimManager.Core.Github;

namespace RimManager.Integrations.Updates;

/// <summary>
/// The side-effect half of in-app updating: fetch the installer, run it, and know
/// whether running it is even the right move on this machine. The decision of
/// WHETHER to update lives in Core's <c>AppUpdateAdvisor</c>; this class only acts.
/// </summary>
public sealed class AppUpdater(HttpClient? http = null)
{
    /// <summary>The installer's fixed AppId — what makes an upgrade land in place.</summary>
    private const string UninstallKey =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{7C2F1A96-5B0E-4D43-9A67-D08B3A6C51E4}_is1";

    private readonly HttpClient _http = http ?? Shared;

    private static readonly HttpClient Shared = new()
    {
        Timeout = TimeSpan.FromMinutes(10),
        DefaultRequestHeaders = { { "User-Agent", "RimManager" } },
    };

    /// <summary>
    /// True when THIS copy was installed by the Setup exe, which is the only case
    /// where downloading a new Setup and running it silently is an upgrade rather
    /// than a second installation beside a portable copy.
    /// </summary>
    public bool IsInstalledViaSetup()
    {
        if (!OperatingSystem.IsWindows()) return false;

        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey)
            ?? Registry.LocalMachine.OpenSubKey(UninstallKey);
        return key is not null;
    }

    /// <summary>
    /// Streams the installer to a temp file, verifies it, and returns its path.
    /// Deliberately a fresh name per download — a half-written file from a killed session
    /// must never be mistaken for a complete installer.
    /// </summary>
    /// <param name="expectedSize">
    /// The asset's published byte count. A download that completes at the wrong length is
    /// the corruption that actually happens; the API hands us the number, so we use it.
    /// </param>
    /// <param name="expectedSha256">
    /// The digest from the release's <c>SHA256SUMS.txt</c>, or null for releases that
    /// publish none (everything up to beta.3). See
    /// <see cref="ReleaseDownloadPolicy"/> for what this check is and is not worth.
    /// </param>
    /// <exception cref="InvalidOperationException">The URL is not an HTTPS GitHub URL.</exception>
    /// <exception cref="InvalidDataException">The bytes failed verification.</exception>
    /// <remarks>
    /// Every failure path deletes the partial file before it propagates. The caller is
    /// about to RUN whatever survives here, and a rejected download that stayed on disk
    /// would be indistinguishable from an accepted one.
    /// </remarks>
    public async Task<string> DownloadAsync(
        string url, string fileName, long expectedSize = 0, string? expectedSha256 = null,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        // Before the request, not after: this is the check that decides whether we talk to
        // the host at all.
        if (!ReleaseDownloadPolicy.IsTrustedDownloadUrl(url))
        {
            throw new InvalidOperationException(
                $"Refusing to download an update from '{url}': not an HTTPS GitHub URL.");
        }

        var path = Path.Combine(
            Path.GetTempPath(), $"{Path.GetFileNameWithoutExtension(fileName)}-{Guid.NewGuid():N}.exe");

        try
        {
            var written = await StreamToFileAsync(url, path, progress, ct).ConfigureAwait(false);

            if (expectedSize > 0 && written != expectedSize)
            {
                throw new InvalidDataException(
                    $"The update download is {written:N0} bytes; the release publishes "
                    + $"{expectedSize:N0}. Nothing was installed.");
            }

            if (expectedSha256 is not null)
            {
                var actual = await Sha256OfAsync(path, ct).ConfigureAwait(false);
                if (!ReleaseDownloadPolicy.HashesMatch(expectedSha256, actual))
                {
                    throw new InvalidDataException(
                        "The update download does not match the checksum published with the "
                        + "release. Nothing was installed.");
                }
            }

            return path;
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    /// <summary>Streams the response body to <paramref name="path"/>, returning bytes written.</summary>
    private async Task<long> StreamToFileAsync(
        string url, string path, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = File.Create(path);

        var buffer = new byte[81920];
        long done = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            done += read;
            if (total is > 0) progress?.Report((double)done / total.Value);
        }

        return done;
    }

    private static async Task<string> Sha256OfAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var digest = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    /// <summary>Best-effort cleanup: a temp file we could not remove must not mask the real failure.</summary>
    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Starts the installer silently. The CALLER must exit the application right
    /// after: the setup's CloseApplications handling waits on this process, and the
    /// fixed AppId turns the run into an in-place upgrade. /NORESTART because an
    /// update to a mod manager must never reboot anyone's machine.
    /// </summary>
    public void RunInstaller(string path) =>
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            Arguments = "/SILENT /NORESTART",
            UseShellExecute = true,
        });
}
