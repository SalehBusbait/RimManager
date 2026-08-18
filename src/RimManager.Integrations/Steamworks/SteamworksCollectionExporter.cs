using System.Diagnostics;
using System.Globalization;

namespace RimManager.Integrations.Steamworks;

/// <summary>What the child reported back: the collection's id, or why not.</summary>
public sealed record CollectionExportResult(
    ulong? CollectionId, string? Error, bool LegalAgreementPending, string? AddedNote);

/// <summary>
/// The parent half of "Export as Steam collection" (NF-10 slice 4): spawns the
/// <see cref="SteamworksCollectionCreate"/> child and reads the created collection's
/// id off its stdout — the one Steamworks child that must hand a value back, because
/// the whole point is opening the new collection's page for the user to review.
/// </summary>
public sealed class SteamworksCollectionExporter(
    string selfExecutable, string gameDirectory, int appId)
{
    private const int ChildTimeoutSeconds = 120;

    public async Task<CollectionExportResult> CreateAsync(
        string title, IReadOnlyList<string> publishedFileIds,
        CancellationToken cancellationToken = default)
    {
        var info = new ProcessStartInfo
        {
            FileName = selfExecutable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        info.ArgumentList.Add(SteamworksCollectionCreate.ArgumentMarker);
        info.ArgumentList.Add(gameDirectory);
        info.ArgumentList.Add(appId.ToString(CultureInfo.InvariantCulture));
        info.ArgumentList.Add(title);
        foreach (var id in publishedFileIds) info.ArgumentList.Add(id);

        using var child = Process.Start(info)
            ?? throw new InvalidOperationException("The Steam collection helper failed to start.");

        // Started, NOT awaited — the difference between a timeout and a decoration.
        // Awaiting the read to completion here first meant waiting until the child closed
        // stdout, which only happens when it exits: by the time CancelAfter was armed the
        // child was already gone, so the 120s budget could never elapse and the Kill below
        // was unreachable. A child wedged in SteamAPI_Init (routine while the Steam client
        // is updating) hung the export until the app was restarted, with no cancel to
        // press — the one caller passes no token. The sibling updater documents this exact
        // trap about this exact class; it is now fixed rather than only described.
        var readStdout = child.StandardOutput.ReadToEndAsync(CancellationToken.None);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(ChildTimeoutSeconds));
        try
        {
            await child.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { child.Kill(entireProcessTree: true); } catch { }
            return new CollectionExportResult(null, "The Steam collection helper did not finish.", false, null);
        }

        // The child has exited, so the pipe is closed and this completes at once.
        var stdout = await readStdout;

        ulong? collectionId = null;
        var legalPending = false;
        string? added = null;
        string? eresult = null;
        foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("collection=", StringComparison.Ordinal)
                && ulong.TryParse(line["collection=".Length..], out var id))
                collectionId = id;
            else if (line.StartsWith("added=", StringComparison.Ordinal))
                added = line["added=".Length..];
            else if (line.StartsWith("eresult=", StringComparison.Ordinal))
                eresult = line["eresult=".Length..];
            else if (line == "legal-agreement=pending")
                legalPending = true;
        }

        var error = child.ExitCode switch
        {
            SteamworksCollectionCreate.Ok => null,
            SteamworksCollectionCreate.ClientUnreachable =>
                "Couldn't reach the Steam client — is Steam running and logged in?",
            SteamworksCollectionCreate.NoSteamApiLibrary =>
                "The game install has no Steamworks library — a non-Steam copy can't create collections.",
            SteamworksCollectionCreate.MissingExport =>
                "The game's Steamworks library doesn't offer the collection APIs.",
            SteamworksCollectionCreate.CreateFailed =>
                $"Steam refused to create the collection (result {eresult ?? "?"}).",
            SteamworksCollectionCreate.SubmitFailed =>
                $"The collection was created but naming it failed (result {eresult ?? "?"}).",
            SteamworksCollectionCreate.TimedOut =>
                "Steam did not answer in time.",
            _ => $"The Steam collection helper failed (exit {child.ExitCode}).",
        };

        return new CollectionExportResult(collectionId, error, legalPending, added);
    }
}
