using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using RimManager.Core.Domain;
using RimManager.Core.Workshop;

namespace RimManager.Integrations.SteamCmd;

/// <summary>The full result of one SteamCMD invocation.</summary>
public sealed record SteamCmdRunResult(
    int ExitCode,
    string Output,
    ImmutableArray<WorkshopDownloadResult> Results);

/// <summary>
/// Drives a SteamCMD executable to download Workshop items <em>anonymously</em> —
/// RimWorld (294100) permits it, so no account or credentials are involved. Wraps the
/// process (spawn, capture output, parse) and lives in <c>RimManager.Integrations</c>
/// because it shells out; the outcome parsing is the pure <see cref="SteamCmdOutputParser"/>.
/// </summary>
public sealed class SteamCmdRunner(string exePath, TimeSpan? idleTimeout = null)
{
    private readonly string _exePath = exePath;

    /// <summary>
    /// How long SteamCMD may go completely silent before it is treated as wedged.
    /// <para>
    /// An IDLE budget, not a total one: a legitimate download of several hundred megabytes
    /// takes as long as it takes, and any total figure large enough to be safe is too large
    /// to be useful. SteamCMD prints progress continuously while it is working, so silence
    /// is the signal — its known wedges ("Waiting for client config", a stalled self-update)
    /// are silent ones. Before this existed the await was unbounded: a wedge latched
    /// <c>Collection.IsDownloading</c> true and killed the download feature for the rest of
    /// the session, with no cancel affordance anywhere.
    /// </para>
    /// </summary>
    private readonly TimeSpan _idleTimeout = idleTimeout ?? TimeSpan.FromMinutes(10);

    /// <summary>
    /// Runs <c>+login anonymous +workshop_download_item &lt;appId&gt; &lt;id&gt;… +quit</c>
    /// for all ids in one session (one login). <paramref name="onLine"/> receives each
    /// output line live (for progress); the full output is also returned and parsed.
    /// </summary>
    public async Task<SteamCmdRunResult> DownloadWorkshopItemsAsync(
        IReadOnlyCollection<string> publishedFileIds,
        int appId,
        string? forceInstallDir = null,
        Action<string>? onLine = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(publishedFileIds);
        if (!File.Exists(_exePath)) throw new FileNotFoundException("SteamCMD executable not found.", _exePath);

        var psi = new ProcessStartInfo
        {
            FileName = _exePath,
            WorkingDirectory = Path.GetDirectoryName(_exePath),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (forceInstallDir is not null)
        {
            psi.ArgumentList.Add("+force_install_dir");
            psi.ArgumentList.Add(forceInstallDir);
        }

        psi.ArgumentList.Add("+login");
        psi.ArgumentList.Add("anonymous");
        foreach (var id in publishedFileIds)
        {
            psi.ArgumentList.Add("+workshop_download_item");
            psi.ArgumentList.Add(appId.ToString());
            psi.ArgumentList.Add(id);
        }

        psi.ArgumentList.Add("+quit");

        using var process = new Process { StartInfo = psi };
        var output = new StringBuilder();
        var gate = new object();
        var lastActivity = DateTime.UtcNow;

        void OnData(object _, DataReceivedEventArgs e)
        {
            if (e.Data is null) return;
            lock (gate)
            {
                output.AppendLine(e.Data);
                lastActivity = DateTime.UtcNow;
            }

            onLine?.Invoke(e.Data);
        }

        process.OutputDataReceived += OnData;
        process.ErrorDataReceived += OnData;

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var wedged = false;
        try
        {
            await WaitOrGiveUpAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The user cancelled. Kill rather than return: disposing the Process object
            // closes our handle and leaves steamcmd running, still writing to the game's
            // folders and still consuming the bandwidth nobody wants any more.
            TryKill(process);
            throw;
        }

        string text;
        lock (gate) text = output.ToString();

        if (wedged)
        {
            text += Environment.NewLine
                + $"SteamCMD produced no output for {_idleTimeout.TotalMinutes:0} minutes and was stopped.";
        }

        // -1 for a run we ended ourselves: the exit code of a killed process says nothing
        // about the download, and reporting it as an ordinary failure would invite a retry
        // loop against a Steam client that is not ready.
        var exitCode = wedged ? -1 : process.ExitCode;
        return new SteamCmdRunResult(exitCode, text, SteamCmdOutputParser.Parse(text));

        static void TryKill(Process process)
        {
            try
            {
                // The whole tree: steamcmd re-executes itself after a self-update, so the
                // process we started is not always the one holding the download open.
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { /* already gone */ }
            catch (System.ComponentModel.Win32Exception) { /* exiting as we asked */ }
        }

        async Task WaitOrGiveUpAsync()
        {
            var exit = process.WaitForExitAsync(ct);
            var poll = TimeSpan.FromSeconds(5);

            while (true)
            {
                var finished = await Task.WhenAny(exit, Task.Delay(poll, ct)).ConfigureAwait(false);
                if (finished == exit)
                {
                    await exit.ConfigureAwait(false);   // observe cancellation, if any
                    return;
                }

                DateTime seen;
                lock (gate) seen = lastActivity;

                if (DateTime.UtcNow - seen < _idleTimeout) continue;

                wedged = true;
                TryKill(process);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                return;
            }
        }
    }
}
