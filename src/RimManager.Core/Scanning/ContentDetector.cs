using System.Collections.Immutable;
using System.Text.RegularExpressions;
using RimManager.Core.Abstractions;
using RimManager.Core.Domain;
using RimManager.Core.Parsing;

namespace RimManager.Core.Scanning;

/// <summary>
/// Derives <see cref="ContentFlags"/> from a mod folder by checking which content
/// subfolders exist. Cheap (file-existence only) so it stays inside the warm-scan
/// budget.
/// </summary>
public static partial class ContentDetector
{
    [GeneratedRegex(@"^\d+\.\d+$")]
    private static partial Regex VersionFolderRegex();

    /// <summary>
    /// Detects content across the folders a mod actually loads for the active game
    /// version. If the mod ships <c>LoadFolders.xml</c> (~38% do) that is authoritative;
    /// otherwise the game's default layout applies — one version folder, plus
    /// <c>Common</c>, plus the root. <paramref name="activeMajorMinor"/> (e.g. <c>1.6</c>)
    /// scopes both paths; when null, all versions/subfolders are considered.
    /// </summary>
    public static ContentFlags Detect(IFileSystem fs, string modRoot, string? activeMajorMinor = null)
    {
        var flags = ContentFlags.None;
        foreach (var dir in ContentDirectories(fs, modRoot, activeMajorMinor))
        {
            flags |= DetectIn(fs, dir);
        }

        // NF-10 · a `.rwlist` payload, at the ROOT only — that is the Workshop-item
        // shape RimManager defines, and version subfolders never carry one. A fact
        // like the others; whether it makes the mod a LIST ITEM is Mod's call,
        // where content wins over payload.
        if (fs.EnumerateEntries(modRoot).Any(e =>
                !e.IsDirectory && e.FullPath.EndsWith(".rwlist", StringComparison.OrdinalIgnoreCase)))
        {
            flags |= ContentFlags.RwList;
        }

        return flags;
    }

    /// <summary>
    /// The absolute directories whose content applies for the active version (root
    /// and/or version subfolders, resolved through <c>LoadFolders.xml</c>). Conflict
    /// analysis uses this to look only where a mod's Defs/Textures actually load.
    /// </summary>
    public static IReadOnlyList<string> LoadedDirectories(IFileSystem fs, string modRoot, string? activeMajorMinor) =>
        ContentDirectories(fs, modRoot, activeMajorMinor).ToList();

    /// <summary>
    /// The absolute directories whose content applies for the active version, in the
    /// game's own order (chosen version folder, then <c>Common</c>, then the root).
    /// <para>
    /// This mirrors <c>Verse.ModContentPack.InitLoadFolders</c>, read out of the shipped
    /// <c>Assembly-CSharp.dll</c> rather than inferred: guessing here is not free, because
    /// every consumer of this list — the content badges, the Harmony analyzer, the Def,
    /// patch and texture collision analyzers — reports on folders it believes the game
    /// loads. Guess too narrow and conflicts go undetected; too wide and the app invents
    /// conflicts in content the game never reads.
    /// </para>
    /// </summary>
    private static IEnumerable<string> ContentDirectories(IFileSystem fs, string modRoot, string? activeMajorMinor)
    {
        var loadFoldersPath = Path.Combine(modRoot, "LoadFolders.xml");
        if (fs.FileExists(loadFoldersPath))
        {
            var loadFolders = LoadFolders.Parse(fs.ReadAllText(loadFoldersPath));
            var relative = LoadFolderEntriesFor(loadFolders, activeMajorMinor);

            if (relative.Length > 0)
            {
                foreach (var rel in relative)
                {
                    yield return ResolveLoadFolder(modRoot, rel);
                }

                yield break; // LoadFolders.xml is authoritative
            }
            // Nothing it defines applies -> the default layout below, as the game does.
        }

        foreach (var versionDir in DefaultVersionFolders(fs, modRoot, activeMajorMinor))
        {
            yield return versionDir;
        }

        // Common is not a mod-author convention: the game appends it to every mod whose
        // folder exists, whichever version folder was picked (CommonFolderName).
        var common = Path.Combine(modRoot, CommonFolderName);
        if (fs.DirectoryExists(common)) yield return common;

        yield return modRoot;
    }

    private const string CommonFolderName = "Common";

    /// <summary>
    /// Which <c>LoadFolders.xml</c> entry applies: the running version's own, else the
    /// highest defined version at or below it, else <c>default</c>. Unioning every entry
    /// — the previous behaviour — reports content from other versions as if it loaded.
    /// </summary>
    /// <remarks>
    /// The game orders the fallback candidates as STRINGS, which will pick <c>1.9</c>
    /// over <c>1.10</c> if Ludeon ever ships a two-digit minor. We order numerically:
    /// the intent is unambiguous and the divergence is unreachable today.
    /// </remarks>
    private static ImmutableArray<string> LoadFolderEntriesFor(
        LoadFolders loadFolders, string? activeMajorMinor)
    {
        // Version unknown: keep the widest reading rather than inventing a version.
        if (activeMajorMinor is null) return loadFolders.AllFolders();

        if (loadFolders.HasVersion(activeMajorMinor)) return loadFolders.FoldersFor(activeMajorMinor);

        if (ParseVersion(activeMajorMinor) is { } active)
        {
            var best = loadFolders.Versions
                .Select(v => (Name: v, Version: ParseVersion(v)))
                .Where(v => v.Version is not null && v.Version <= active)
                .OrderByDescending(v => v.Version)
                .Select(v => v.Name)
                .FirstOrDefault();

            if (best is not null) return loadFolders.FoldersFor(best);
        }

        return loadFolders.FoldersFor("default");
    }

    /// <summary>
    /// The version folder the game would load when there is no usable
    /// <c>LoadFolders.xml</c>: the exact match if it exists, otherwise the best of the
    /// version-named subfolders — highest at or below the running version, or, when every
    /// folder is newer, the lowest of those (the game loads SOMETHING rather than nothing).
    /// Exactly one is chosen, never a union.
    /// </summary>
    private static IEnumerable<string> DefaultVersionFolders(
        IFileSystem fs, string modRoot, string? activeMajorMinor)
    {
        // Version unknown: every version subfolder is in play, as before.
        if (activeMajorMinor is null)
        {
            foreach (var dir in VersionSubfolders(fs, modRoot)) yield return dir.Path;
            yield break;
        }

        var exact = Path.Combine(modRoot, activeMajorMinor);
        if (fs.DirectoryExists(exact))
        {
            yield return exact;
            yield break;
        }

        if (ParseVersion(activeMajorMinor) is not { } active) yield break;

        var candidates = VersionSubfolders(fs, modRoot).OrderBy(v => v.Version).ToList();
        if (candidates.Count == 0) yield break;

        var atOrBelow = candidates.Where(c => c.Version <= active).ToList();
        yield return atOrBelow.Count > 0 ? atOrBelow[^1].Path : candidates[0].Path;
    }

    private static IEnumerable<(string Path, Version Version)> VersionSubfolders(
        IFileSystem fs, string modRoot)
    {
        foreach (var entry in fs.EnumerateEntries(modRoot))
        {
            if (!entry.IsDirectory) continue;

            var name = Path.GetFileName(entry.FullPath.TrimEnd('/', '\\'));
            if (ParseVersion(name) is { } version) yield return (entry.FullPath, version);
        }
    }

    /// <summary>A <c>major.minor</c> folder or element name, or null when it is neither.</summary>
    private static Version? ParseVersion(string? name)
    {
        if (name is null) return null;

        var trimmed = name.TrimStart('v', 'V').Trim();
        return VersionFolderRegex().IsMatch(trimmed) && Version.TryParse(trimmed, out var version)
            ? version
            : null;
    }

    private static string ResolveLoadFolder(string modRoot, string relative)
    {
        var trimmed = relative.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (trimmed is "" or "." or "/" or "\\") return modRoot;
        return Path.Combine(modRoot, trimmed.TrimStart(Path.DirectorySeparatorChar));
    }


    private static ContentFlags DetectIn(IFileSystem fs, string baseDir)
    {
        var flags = ContentFlags.None;

        if (fs.DirectoryExists(Path.Combine(baseDir, "Defs"))) flags |= ContentFlags.Defs;
        if (fs.DirectoryExists(Path.Combine(baseDir, "Patches"))) flags |= ContentFlags.Patches;
        if (fs.DirectoryExists(Path.Combine(baseDir, "Textures"))) flags |= ContentFlags.Textures;
        if (fs.DirectoryExists(Path.Combine(baseDir, "Sounds"))) flags |= ContentFlags.Sounds;
        if (fs.DirectoryExists(Path.Combine(baseDir, "Languages"))) flags |= ContentFlags.Languages;
        if (fs.DirectoryExists(Path.Combine(baseDir, "Sources"))) flags |= ContentFlags.Sources;

        var assemblies = Path.Combine(baseDir, "Assemblies");
        if (fs.DirectoryExists(assemblies)
            && fs.EnumerateEntries(assemblies).Any(e =>
                !e.IsDirectory && e.FullPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
        {
            flags |= ContentFlags.Assemblies;
        }

        return flags;
    }
}
