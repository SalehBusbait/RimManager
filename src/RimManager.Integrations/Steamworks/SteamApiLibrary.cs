namespace RimManager.Integrations.Steamworks;

/// <summary>
/// Where the game's own Steamworks library is — and, the reason this type exists, where
/// it is never looked for.
/// <para>
/// <b>The path handed to <c>NativeLibrary.Load</c> is code that runs.</b> Loading a
/// library executes its <c>DllMain</c> and initialisers in this process with this user's
/// rights. It used to be chosen by <c>Directory.EnumerateFiles(gameDirectory, name,
/// SearchOption.AllDirectories).FirstOrDefault()</c>, and the game directory contains
/// <c>Mods/</c> — third-party Workshop content that RimManager installs there itself.
/// Enumeration order is unspecified; NTFS returns entries alphabetically and <c>Mods</c>
/// sorts before <c>RimWorldWin64_Data</c>. A mod shipping any file named
/// <c>steam_api64.dll</c>, anywhere in its tree, therefore won that race and was executed.
/// Nothing about that requires a malicious author — a mod that vendors the SDK by accident
/// is enough to load the wrong binary.
/// </para>
/// <para>
/// So the known plugin folders are probed by name first, and the fallback walk that
/// remains is rooted only in folders Steam's own build writes. A mod cannot place a
/// candidate in any of them: a mod is a folder under <c>Mods/</c>, and no path here passes
/// through it.
/// </para>
/// <para>
/// The rationale of the comment this replaces still holds — Unity has moved its plugin
/// folder between versions (<c>Plugins/</c> vs <c>Plugins/x86_64/</c>) — which is why both
/// are listed and why the bounded walk survives. It was the search's <i>root</i> that was
/// wrong, not the fact of searching.
/// </para>
/// </summary>
public static class SteamApiLibrary
{
    /// <summary>
    /// The library's file name on the running platform. One name, not a set: only this
    /// platform's binary can be loaded into this process.
    /// </summary>
    public static string FileName =>
        OperatingSystem.IsWindows() ? "steam_api64.dll"
        : OperatingSystem.IsMacOS() ? "libsteam_api.dylib"
        : "libsteam_api.so";

    /// <summary>
    /// The plugin folders RimWorld ships the library in, relative to the game directory,
    /// current layout first. Windows is measured rather than assumed: the live 1.6.4871
    /// install has it at <c>RimWorldWin64_Data\Plugins\x86_64\steam_api64.dll</c>. The bare
    /// <c>Plugins/</c> entries are the older Unity layout, kept because an older branch or a
    /// downgrade still has to work. macOS carries both bundle shapes because the game
    /// directory may be the folder holding <c>RimWorldMac.app</c> or the bundle itself.
    /// </summary>
    public static IReadOnlyList<string> PluginDirectories
    {
        get
        {
            if (OperatingSystem.IsWindows())
                return
                [
                    Path.Combine("RimWorldWin64_Data", "Plugins", "x86_64"),
                    Path.Combine("RimWorldWin64_Data", "Plugins"),
                ];

            if (OperatingSystem.IsMacOS())
                return
                [
                    Path.Combine("RimWorldMac.app", "Contents", "Plugins"),
                    Path.Combine("RimWorldMac.app", "Contents", "Frameworks"),
                    Path.Combine("Contents", "Plugins"),
                    Path.Combine("Contents", "Frameworks"),
                ];

            return
            [
                Path.Combine("RimWorldLinux_Data", "Plugins", "x86_64"),
                Path.Combine("RimWorldLinux_Data", "Plugins"),
            ];
        }
    }

    /// <summary>
    /// Every path probed by name, in order. All of them sit in folders Steam owns; none
    /// descends through <c>Mods/</c>, and a test pins that.
    /// </summary>
    public static IEnumerable<string> Candidates(string gameDirectory)
    {
        foreach (var directory in PluginDirectories)
            yield return Path.Combine(gameDirectory, directory, FileName);

        // Beside the executable, last: some depots ship it at the root. Still Steam's own
        // folder — a mod is a directory under Mods/ and can write nothing here.
        yield return Path.Combine(gameDirectory, FileName);
    }

    /// <summary>The library to load, or null when this install has none.</summary>
    public static string? Find(string gameDirectory) => Find(gameDirectory, SearchPluginRoots);

    /// <summary>
    /// The seam, for the failure modes a real directory walk has and a temp folder cannot
    /// reproduce. <c>CallbackLayout.ReadCreateItemResult</c> takes its pack size for the
    /// same reason: the branch that only fires on someone else's machine still gets a test.
    /// </summary>
    /// <param name="searchPluginRoots">The bounded fallback walk, given the game directory.</param>
    public static string? Find(string gameDirectory, Func<string, IEnumerable<string>> searchPluginRoots)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory)) return null;

        // File.Exists answers false for everything that can go wrong — a denied folder, a
        // malformed path — so this pass, the one that answers in practice, cannot throw.
        foreach (var candidate in Candidates(gameDirectory))
        {
            if (File.Exists(candidate)) return candidate;
        }

        try
        {
            return searchPluginRoots(gameDirectory).FirstOrDefault();
        }
        // BOTH of the first two, which is the second half of this fix.
        // UnauthorizedAccessException does NOT derive from IOException, and an
        // AllDirectories walk throws it the moment recursion reaches a folder this user may
        // not read. With only IOException caught, the child died with an unhandled
        // exception and the parent reported "helper failed (exit N)" instead of the
        // NoSteamApiLibrary message written for exactly this case. ArgumentException
        // because the game directory is a user-typed setting, and a helper must never be
        // able to crash on one.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The fallback, bounded to the folders Unity's build writes, so a future layout move
    /// is still found without ever walking a tree a mod can put a file in.
    /// </summary>
    private static IEnumerable<string> SearchPluginRoots(string gameDirectory)
    {
        foreach (var root in PluginRoots(gameDirectory))
        {
            if (!Directory.Exists(root)) continue;

            foreach (var hit in Directory.EnumerateFiles(root, FileName, SearchOption.AllDirectories))
                yield return hit;
        }
    }

    /// <summary>
    /// <c>&lt;gameDir&gt;/*_Data/Plugins</c> — Unity's own naming, whatever it calls the
    /// folder next — plus the macOS bundle's <c>Contents</c>. <c>Mods</c> matches neither
    /// and cannot: it is not a <c>*_Data</c> folder and it sits beside <c>Contents</c>,
    /// not inside it.
    /// </summary>
    private static IEnumerable<string> PluginRoots(string gameDirectory)
    {
        foreach (var data in Directory.EnumerateDirectories(gameDirectory, "*_Data", SearchOption.TopDirectoryOnly))
            yield return Path.Combine(data, "Plugins");

        yield return Path.Combine(gameDirectory, "RimWorldMac.app", "Contents");
        yield return Path.Combine(gameDirectory, "Contents");
    }
}
