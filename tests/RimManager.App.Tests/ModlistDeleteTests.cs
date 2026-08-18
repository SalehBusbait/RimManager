using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace RimManager.App.Tests;

/// <summary>
/// Deleting the OPEN modlist must rebuild the panes from the survivor. It did not:
/// <c>DeleteAsync</c> nulled the selection and gated its reload on
/// <c>SelectedModlist is null</c> — but the <c>RefreshModlistsAsync</c> it awaits in
/// between reassigns a non-null survivor on every path (<c>EnsureDefaultAsync</c>
/// guarantees at least one list and <c>Selected</c> falls back to the first), so the
/// guard could never fire. The panes kept showing the deleted list's rows while
/// <c>SelectedModlist</c> pointed at the survivor, and the next edit persisted the
/// deleted list's arrangement over the survivor's file.
/// <para>
/// Pinned as a source check because the hub is not constructible under test and the
/// defect is the dead-guard shape: it compiles, runs, and silently does nothing.
/// </para>
/// </summary>
public sealed class ModlistDeleteTests
{
    private static string DeleteBody()
    {
        var hub = RepoPaths.HubSource();
        var start = hub.IndexOf("IModlistStore.DeleteAsync", System.StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, "the store's delete lives on the hub");

        // The method body, by brace balance from the first opening brace.
        var open = hub.IndexOf('{', start);
        var depth = 0;
        var end = open;
        for (; end < hub.Length; end++)
        {
            if (hub[end] == '{') depth++;
            else if (hub[end] == '}' && --depth == 0) break;
        }

        return hub[start..(end + 1)];
    }

    [Fact]
    public void Deleting_the_open_modlist_rebuilds_the_panes_from_the_survivor()
    {
        var body = DeleteBody();

        Regex.IsMatch(body, @"if\s*\(wasOpen\)\s*\{?\s*await\s+ReloadAsync\(\)")
            .Should().BeTrue(
                "the reload must be gated on the flag captured BEFORE the refresh — "
                + "wasOpen is the one fact that survives RefreshModlistsAsync reassigning "
                + "the selection");
    }

    [Fact]
    public void The_reload_gate_is_not_a_null_check_the_refresh_makes_unreachable()
    {
        var body = DeleteBody();

        body.Should().NotContain("SelectedModlist is null",
            "RefreshModlistsAsync reassigns a non-null survivor on every path, so a "
            + "null gate awaited after it can never fire — the guard that left the panes "
            + "showing a deleted list while the next edit overwrote the survivor");
    }
}
