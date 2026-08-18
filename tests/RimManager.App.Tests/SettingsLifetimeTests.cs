using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using RimManager.App.ViewModels;
using Xunit;

namespace RimManager.App.Tests;

/// <summary>
/// Settings is built fresh on EVERY open and is handed the hub itself as its preferences
/// — an object that lives for the whole session. Its constructor subscribes to that
/// object's PropertyChanged to mirror theme, density and log level, so with no matching
/// detach each open permanently roots a complete view-model graph (ThemeChoices, TagRows,
/// ModlistRows, the path SerialWriter) on the hub, and after N opens one theme pick fans
/// out to N view models whose window closed long ago.
/// <para>
/// The leak is invisible: it builds, it passes, and nothing on screen is wrong until the
/// window has been opened enough times to notice the cost. So it is pinned as behaviour.
/// </para>
/// </summary>
public sealed class SettingsLifetimeTests
{
    /// <summary>The detach half. A disposed view model is no longer resynced by the hub.</summary>
    [Fact]
    public void A_disposed_settings_view_model_stops_mirroring_the_preferences()
    {
        var (vm, prefs, _) = SettingsHarness.Build();
        var follow = vm.ThemeChoices.Single(c => c.Theme == AppTheme.FollowSystem);
        follow.IsSelected.Should().BeTrue("the fixture starts on follow-system");

        vm.Dispose();
        prefs.Theme = AppTheme.DropPodsDark;

        follow.IsSelected.Should().BeTrue(
            "a closed Settings window must not still be resynced from the live preferences "
            + "— that subscription is what keeps its whole graph alive for the session");
    }

    /// <summary>
    /// The other half, pinned beside it so the fix cannot quietly become "never subscribe":
    /// the toolbar can change the theme while Settings is open, and the gallery has to follow.
    /// </summary>
    [Fact]
    public void An_open_settings_view_model_still_mirrors_the_preferences()
    {
        var (vm, prefs, _) = SettingsHarness.Build();

        prefs.Theme = AppTheme.DropPodsDark;

        vm.ThemeChoices.Where(c => c.IsSelected).Should().ContainSingle()
            .Which.Theme.Should().Be(AppTheme.DropPodsDark);
    }

    /// <summary>
    /// And the view has to CALL it. An IDisposable nobody invokes is the same leak with a
    /// method attached. MainWindow is a Window and cannot be constructed headlessly (see
    /// DriftIndicator), so the close path is pinned at the source, as the shortcut and
    /// pane-share guards in MainWindowMarkupTests are.
    /// </summary>
    [Fact]
    public void The_settings_close_path_disposes_the_view_model()
    {
        File.ReadAllText(Path.Combine(RepoPaths.AppProject, "MainWindow.axaml.cs"))
            .Should().Contain("settings.Dispose()",
                "every Settings open builds a new view model on the app-lifetime hub's "
                + "PropertyChanged, and nothing else anywhere detaches it");
    }
}
