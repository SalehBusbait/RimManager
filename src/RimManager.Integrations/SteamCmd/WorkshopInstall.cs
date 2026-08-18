namespace RimManager.Integrations.SteamCmd;

/// <summary>
/// Puts a freshly downloaded Workshop item where the game will load it, without ever
/// leaving the user without the copy they already had.
/// <para>
/// The order matters and used to be the wrong way round: the installed folder was deleted
/// and only then copied into. A copy that failed part way — a file held by the running
/// game or an antivirus scanner, a full disk on the game's volume — left the user's
/// working mod missing or half-written, with the only intact copy sitting in a staging
/// directory they would have to know about. Every other user file in this project is
/// written the other way round (back up, then write, then swap), and there is no reason
/// this one should be the exception.
/// </para>
/// </summary>
public static class WorkshopInstall
{
    /// <summary>
    /// Copies <paramref name="source"/> over <paramref name="destination"/> so that the
    /// destination is either the old copy or the new one, never a mixture: the new files
    /// are assembled beside it first, and only a rename — the cheapest operation the
    /// filesystem offers — is done with the old copy out of the way.
    /// </summary>
    public static void Replace(string source, string destination)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(destination))
            ?? throw new ArgumentException("Destination has no parent directory.", nameof(destination));
        Directory.CreateDirectory(parent);

        var name = Path.GetFileName(destination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var staged = Path.Combine(parent, $".{name}.incoming");
        var retired = Path.Combine(parent, $".{name}.previous");

        Delete(staged);
        Delete(retired);

        // Assemble first. A throw here has touched nothing the user can see.
        try
        {
            CopyDirectory(source, staged);
        }
        catch
        {
            Delete(staged);
            throw;
        }

        // Then swap. Two renames within one directory: the window where neither copy is
        // in place is as short as the filesystem can make it, and if the second rename
        // fails the old copy is still on disk under a name that survives to be restored.
        try
        {
            if (Directory.Exists(destination)) Directory.Move(destination, retired);
            Directory.Move(staged, destination);
        }
        catch
        {
            if (!Directory.Exists(destination) && Directory.Exists(retired))
                Directory.Move(retired, destination);
            Delete(staged);
            throw;
        }

        Delete(retired);
    }

    private static void Delete(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    /// <summary>Recursive copy — SteamCMD's cache and the game are often on different
    /// volumes, so a rename/move won't do.</summary>
    private static void CopyDirectory(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var dir in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(dir.Replace(src, dest));
        }

        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, file.Replace(src, dest), overwrite: true);
        }
    }
}
