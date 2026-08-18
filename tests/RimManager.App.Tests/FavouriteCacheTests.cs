using FluentAssertions;
using Xunit;

namespace RimManager.App.Tests;

/// <summary>
/// The Favourites pseudo-tag filters against a CACHE, and every path that changed a
/// favourite left it behind.
/// <para>
/// <c>_favouriteIds</c> feeds <c>FilterCriteria.FavouriteIds</c> and <c>FavouriteCount</c>,
/// and was assigned in exactly one place: <c>RefreshTagFilters</c>. None of the three
/// favourite-mutating routes call it — <c>ToggleFavouriteAsync</c> (context menu, Ctrl+D),
/// the info pane's star, and the pill's x through <c>ClearFavourite</c> — so the file was
/// right and the set was a click behind. With the Favourites filter on, unfavouriting left
/// the row on screen and favouriting could not reveal it, and the flyout's count held the
/// old number until an unrelated TAG edit happened to rebuild it. AssignTag, ToggleTag and
/// RemoveAllTags all end in RefreshTagFilters, which is precisely why only the favourite
/// paths ever showed it.
/// </para>
/// <para>
/// Source checks, because <c>MainWindowViewModel</c> is not constructible under test and
/// the defect is a MISSING call rather than a wrong value — see the memory note "assert
/// the notification, not the value". Reading FavouriteCount proves nothing here; the
/// cache is correct right up until something changes a favourite.
/// </para>
/// </summary>
public sealed class FavouriteCacheTests
{
    [Fact]
    public void Toggling_a_favourite_rebuilds_the_cached_favourite_set()
    {
        var toggle = RepoPaths.HubMember(
            "private async Task ToggleFavouriteAsync(IReadOnlyList<ModRowViewModel> rows)");

        toggle.Should().Contain("RefreshFavourites()",
            "Ctrl+D and the context menu write the metadata file and nothing else — "
            + "without a rebuild the Favourites filter goes on matching the pre-click set "
            + "and the flyout's count keeps the old number");
    }

    [Fact]
    public void The_info_panes_own_writes_rebuild_the_cached_favourite_set()
    {
        var select = RepoPaths.HubMember("public void SelectMod(Mod mod)");

        select.Should().NotContain("_metadata?.SetMetadataAsync",
            "an anonymous fire-and-forget save is the shape that left the cache behind: "
            + "the star, and ClearFavourite which routes through it, persisted and told "
            + "nobody");
        select.Should().Contain("SaveDetailMetadataAsync",
            "the detail's save callback is the only route the star and the pill's x take, "
            + "so the refresh has to hang off it rather than off each caller");

        var save = RepoPaths.HubMember("private async Task SaveDetailMetadataAsync(");

        save.Should().MatchRegex(@"await[^;]*SetMetadataAsync[^;]*;[\s\S]*RefreshFavourites",
            "MetadataRepository holds no cache, so rebuilding before the save lands "
            + "re-reads the old document — the same trap ToggleTag records");
    }

    [Fact]
    public void The_favourite_refresh_rebuilds_the_set_and_announces_it()
    {
        var refresh = RepoPaths.HubMember("private void RefreshFavourites()");

        refresh.Should().Contain("_favouriteIds =",
            "the whole point of the method is the set RowFilter reads");
        refresh.Should().Contain("nameof(FavouriteCount)",
            "the Tags flyout binds the count; a rebuilt set nothing announces leaves it "
            + "frozen at whatever it showed when the view was built");
        refresh.Should().Contain("ApplyFilter()",
            "filtering hides rows and never rebuilds the collection, so a row whose "
            + "favourite bit moved stays as it was until the predicate re-runs over it");
    }

    /// <summary>
    /// The pill's x is covered only TRANSITIVELY — it sets ModDetailViewModel.Favorite and
    /// lets the save callback persist. Pinned so a rewrite that "simplifies" it into a
    /// direct write does not quietly reopen the same hole.
    /// </summary>
    [Fact]
    public void Clearing_the_favourite_pill_still_goes_through_the_detail_saver()
    {
        var clear = RepoPaths.HubMember("private void ClearFavourite()");

        clear.Should().Contain("Favorite = false",
            "the pill clears rather than toggles, and does it on the detail");
        clear.Should().NotContain("SetMetadataAsync",
            "writing the file here would bypass SaveDetailMetadataAsync and with it the "
            + "refresh, which is the exact defect this file exists for");
    }
}
