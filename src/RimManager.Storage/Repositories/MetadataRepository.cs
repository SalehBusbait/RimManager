using System.Collections.Immutable;
using RimManager.Core.Abstractions;
using RimManager.Core.Domain;
using RimManager.Storage.Persistence;

namespace RimManager.Storage.Repositories;

/// <summary>
/// Identity-keyed organization data (spec §4.3): tag definitions, the category tree,
/// and per-mod metadata (notes/favorite/alias/tags/category), at the app root by
/// default. Each is its own diffable JSON file. All are source-of-truth user data.
/// </summary>
public sealed class MetadataRepository
{
    private readonly string _tagsFile;
    private readonly string _categoriesFile;
    private readonly string _modMetaFile;
    private readonly JsonDocumentStore<TagSet> _tags;
    private readonly JsonDocumentStore<CategorySet> _categories;
    private readonly JsonDocumentStore<ModMetadataSet> _modMeta;

    /// <summary>
    /// Serialises every read-modify-write of <c>modmeta.json</c>.
    /// <para>
    /// Without it the saves overlap, and both of <c>SerialWriter</c>'s failures follow.
    /// Quietly: every save here re-reads the whole document, applies one mod's change and
    /// writes it all back, so a save that read before another landed writes back a
    /// snapshot that never saw it and the newer entry is gone. Loudly: two atomic writes
    /// racing on one file collide inside <c>File.Replace</c> — the crash that put tags
    /// behind <c>SerialWriter</c> in the first place. Mod info fires this on note
    /// LostFocus and on every favourite flip, without awaiting, so overlap is the normal
    /// case rather than the unlucky one.
    /// </para>
    /// <para>
    /// Static rather than per instance: the hub mints a fresh repository on every scan
    /// (<c>WorkspaceService.Metadata()</c> returns a new one), so an instance gate would
    /// not cover a note still being written when a rescan swaps the instance out.
    /// Serialising unrelated roots costs nothing measurable — these writes happen at
    /// human speed.
    /// </para>
    /// </summary>
    private static readonly SemaphoreSlim ModMetaGate = new(1, 1);

    public MetadataRepository(IFileSystem fs, string? root = null)
    {
        root ??= AppPaths.Root;
        _tagsFile = Path.Combine(root, "tags.json");
        _categoriesFile = Path.Combine(root, "categories.json");
        _modMetaFile = Path.Combine(root, "modmeta.json");
        // v1 -> v2 moves tag colours from hex strings to a palette index (#6).
        _tags = new JsonDocumentStore<TagSet>(fs, [PaletteMigrations.TagsV1ToV2]);
        _categories = new JsonDocumentStore<CategorySet>(fs);
        _modMeta = new JsonDocumentStore<ModMetadataSet>(fs);
    }

    /// <summary>
    /// Where the per-mod metadata actually lives, for Settings ▸ Tags &amp; metadata to
    /// report. Exposed rather than reconstructed by the caller: rebuilding this path
    /// elsewhere is how the Settings page came to name <c>modMetadata.json</c>, a file
    /// that does not exist, and report its size as 0 B.
    /// </summary>
    public string ModMetadataPath => _modMetaFile;

    public TagSet LoadTags() => _tags.Load(_tagsFile) ?? TagSet.Empty;
    public Task SaveTagsAsync(TagSet tags, CancellationToken ct = default) => _tags.SaveAsync(_tagsFile, tags, ct: ct);

    public CategorySet LoadCategories() => _categories.Load(_categoriesFile) ?? CategorySet.Empty;
    public Task SaveCategoriesAsync(CategorySet categories, CancellationToken ct = default) =>
        _categories.SaveAsync(_categoriesFile, categories, ct: ct);

    public ModMetadataSet LoadModMetadata() => _modMeta.Load(_modMetaFile) ?? ModMetadataSet.Empty;

    /// <summary>Replaces the whole document. Gated, so it cannot race a per-mod save.</summary>
    public async Task SaveModMetadataAsync(ModMetadataSet meta, CancellationToken ct = default)
    {
        await ModMetaGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WriteModMetadataAsync(meta, ct).ConfigureAwait(false);
        }
        finally
        {
            ModMetaGate.Release();
        }
    }

    /// <summary>The ungated write, for callers that already hold <see cref="ModMetaGate"/>.
    /// SemaphoreSlim is not reentrant — taking it twice deadlocks the save.</summary>
    private Task WriteModMetadataAsync(ModMetadataSet meta, CancellationToken ct) =>
        _modMeta.SaveAsync(_modMetaFile, meta, ct: ct);

    /// <summary>Returns the metadata for one mod (keyed by canonical packageId), or empty.</summary>
    public ModMetadata MetadataFor(ModId packageId) =>
        LoadModMetadata().Entries.GetValueOrDefault(packageId.Value, ModMetadata.Empty);

    /// <summary>Sets (or clears, when empty) the metadata for one mod and persists.</summary>
    public async Task SetMetadataAsync(ModId packageId, ModMetadata metadata, CancellationToken ct = default)
    {
        await ModMetaGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // The read is INSIDE the gate, and that is the whole fix. Read outside it and
            // a second save reads a document that predates the first, then writes it all
            // back — losing the entry the first save had just added.
            var current = LoadModMetadata().Entries;
            var updated = metadata.IsEmpty
                ? current.Remove(packageId.Value)
                : current.SetItem(packageId.Value, metadata);
            await WriteModMetadataAsync(new ModMetadataSet(updated), ct).ConfigureAwait(false);
        }
        finally
        {
            ModMetaGate.Release();
        }
    }
}
