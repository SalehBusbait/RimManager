using FluentAssertions;
using RimManager.Core.Abstractions;
using RimManager.Core.Domain;
using RimManager.Storage;
using RimManager.Storage.Repositories;
using Xunit;

namespace RimManager.Integration.Tests;

public sealed class RepositoriesTests : IDisposable
{
    private readonly string _dir;
    private readonly MutableClock _clock = new(DateTimeOffset.Parse("2026-07-24T00:00:00Z"));
    private readonly PhysicalFileSystem _fs;

    public RepositoriesTests()
    {
        _fs = new PhysicalFileSystem(_clock);
        _dir = Path.Combine(Path.GetTempPath(), "rimmanager-repo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best-effort */ }
    }

    private sealed class MutableClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    // --- install paths ------------------------------------------------------

    [Fact]
    public async Task Install_paths_repository_round_trips()
    {
        var repo = new InstallPathsRepository(_fs, _dir);
        repo.Load().Should().BeNull("nothing has been saved yet — that is the first-run signal");

        await repo.SaveAsync(new InstallPaths { GameDir = "/g", ConfigDir = "/c" });

        var loaded = repo.Load();
        loaded!.GameDir.Should().Be("/g");
        loaded.ConfigDir.Should().Be("/c");
    }

    /// <summary>
    /// Backups are bounded. Constraint #2 requires one before every overwrite; it does not
    /// require keeping every one forever — and the surfaces that save on every edit make
    /// that distinction expensive. A real install accumulated 55 tags.json backups in a
    /// few days before this existed.
    /// </summary>
    [Fact]
    public async Task Backups_are_pruned_to_the_last_twenty()
    {
        var file = Path.Combine(_dir, "churn.json");

        for (var i = 0; i < PhysicalFileSystem.BackupsKept + 15; i++)
        {
            _clock.UtcNow = _clock.UtcNow.AddSeconds(1);   // one stamp per write
            await _fs.AtomicWriteAsync(file, System.Text.Encoding.UTF8.GetBytes($"{{\"n\":{i}}}"));
        }

        var backups = Directory.GetFiles(_dir, "churn.json.*.bak");

        backups.Should().HaveCount(PhysicalFileSystem.BackupsKept);
        File.ReadAllText(file).Should().Contain($"{PhysicalFileSystem.BackupsKept + 14}",
            "pruning is housekeeping and must never disturb the file itself");
    }

    /// <summary>The ones kept are the NEWEST — the oldest are what nobody needs.</summary>
    [Fact]
    public async Task The_backups_that_survive_are_the_newest_ones()
    {
        var file = Path.Combine(_dir, "churn.json");

        for (var i = 0; i < PhysicalFileSystem.BackupsKept + 5; i++)
        {
            _clock.UtcNow = _clock.UtcNow.AddSeconds(1);
            await _fs.AtomicWriteAsync(file, System.Text.Encoding.UTF8.GetBytes($"v{i}"));
        }

        var newest = Directory.GetFiles(_dir, "churn.json.*.bak").Order(StringComparer.Ordinal).ToList();

        // 25 writes make 24 backups — the FIRST write has nothing to back up — so four
        // are pruned and the oldest survivor holds v4.
        newest.Should().HaveCount(PhysicalFileSystem.BackupsKept);
        File.ReadAllText(newest[0]).Should().Be("v4");
    }

    /// <summary>A write that asks for no backup writes none, and prunes nothing.</summary>
    [Fact]
    public async Task Opting_out_of_backups_leaves_none_behind()
    {
        var file = Path.Combine(_dir, "prefs.json");

        for (var i = 0; i < 5; i++)
        {
            await _fs.AtomicWriteAsync(file, System.Text.Encoding.UTF8.GetBytes($"v{i}"), backup: false);
        }

        Directory.GetFiles(_dir, "prefs.json.*.bak").Should().BeEmpty();
    }

    // --- metadata -----------------------------------------------------------

    [Fact]
    public async Task Metadata_repository_round_trips_and_removes_empty()
    {
        var repo = new MetadataRepository(_fs, _dir);
        var id = ModId.From("Brrainz.Harmony");

        await repo.SetMetadataAsync(id, new ModMetadata { Favorite = true, Note = "essential", TagIds = ["framework"] });
        var loaded = repo.MetadataFor(id);
        loaded.Favorite.Should().BeTrue();
        loaded.Note.Should().Be("essential");
        loaded.TagIds.Should().Equal("framework");

        // Setting empty metadata removes the entry.
        await repo.SetMetadataAsync(id, ModMetadata.Empty);
        repo.LoadModMetadata().Entries.Should().NotContainKey(id.Value);
    }

    /// <summary>
    /// Two saves in flight at once must both land.
    /// <para>
    /// <c>SetMetadataAsync</c> is a read-modify-write of the WHOLE document, and mod info
    /// fires it without awaiting — on note LostFocus and on every favourite flip — so a
    /// second save routinely starts while the first is still inside its write. With the
    /// read outside a gate the second one reads a document that never saw the first,
    /// writes it back, and one of the two entries is gone with nothing on screen to say
    /// so. (The loud version of the same race is what SerialWriter exists for: two
    /// concurrent writes colliding inside File.Replace.)
    /// </para>
    /// </summary>
    [Fact]
    public async Task Concurrent_metadata_saves_do_not_lose_one_another()
    {
        var firstWriteReached = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var repo = new MetadataRepository(new HoldsTheFirstWrite(_fs, firstWriteReached, release.Task), _dir);

        var harmony = ModId.From("Brrainz.Harmony");
        var hugslib = ModId.From("UnlimitedHugs.HugsLib");

        // Held INSIDE its write — exactly where an unawaited save from the detail pane
        // sits when the next one arrives.
        var first = repo.SetMetadataAsync(harmony, new ModMetadata { Note = "essential" });
        await firstWriteReached.Task;

        var second = repo.SetMetadataAsync(hugslib, new ModMetadata { Favorite = true });
        release.SetResult();
        await Task.WhenAll(first, second);

        var entries = repo.LoadModMetadata().Entries;
        entries.Should().ContainKey(harmony.Value, "the note was saved and nothing removed it");
        entries.Should().ContainKey(hugslib.Value, "the favourite was saved and nothing removed it");
    }

    /// <summary>
    /// Holds the first write open so a second save begins while it is in flight, and
    /// serialises the physical writes so the test measures the REPOSITORY's race — a
    /// File.Replace collision would fail it for a second, noisier reason.
    /// </summary>
    private sealed class HoldsTheFirstWrite(
        IFileSystem inner, TaskCompletionSource reached, Task release) : IFileSystem
    {
        private readonly SemaphoreSlim _oneAtATime = new(1, 1);
        private int _writes;

        public async Task<string?> AtomicWriteAsync(
            string path, ReadOnlyMemory<byte> contents, bool backup = true, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref _writes) == 1)
            {
                reached.SetResult();
                await release.ConfigureAwait(false);
            }

            await _oneAtATime.WaitAsync(ct).ConfigureAwait(false);
            try { return await inner.AtomicWriteAsync(path, contents, backup, ct).ConfigureAwait(false); }
            finally { _oneAtATime.Release(); }
        }

        public bool FileExists(string path) => inner.FileExists(path);
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public FileEntry? Stat(string path) => inner.Stat(path);
        public IEnumerable<FileEntry> EnumerateEntries(string directory) => inner.EnumerateEntries(directory);
        public Stream OpenRead(string path) => inner.OpenRead(path);
        public string ReadAllText(string path) => inner.ReadAllText(path);
        public Task<string> ReadAllTextAsync(string path, CancellationToken ct = default) =>
            inner.ReadAllTextAsync(path, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void DeleteFile(string path) => inner.DeleteFile(path);
        public void DeleteDirectory(string path, bool recursive) => inner.DeleteDirectory(path, recursive);
    }

    [Fact]
    public async Task Tags_and_categories_round_trip()
    {
        var repo = new MetadataRepository(_fs, _dir);
        await repo.SaveTagsAsync(new TagSet([new Tag { Id = "t1", Name = "Framework", PaletteIndex = Palette.Violet }]));
        await repo.SaveCategoriesAsync(new CategorySet([new Category("c1", "Core"), new Category("c2", "QoL", "c1")]));

        repo.LoadTags().Tags.Should().ContainSingle(t => t.Name == "Framework" && t.PaletteIndex == Palette.Violet);
        repo.LoadCategories().Categories.Should().Contain(c => c.Id == "c2" && c.ParentId == "c1");
    }
}
