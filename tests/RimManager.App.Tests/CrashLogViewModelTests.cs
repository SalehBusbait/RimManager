using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using RimManager.App.ViewModels;
using RimManager.Core.Analysis;
using RimManager.Core.Domain;
using RimManager.Core.Locators;
using Xunit;

namespace RimManager.App.Tests;

/// <summary>
/// The crash-log window's behaviour, driven without a UI — the analysis, the file picker,
/// reveal and copy all arrive as delegates precisely so this can be.
/// </summary>
public sealed class CrashLogViewModelTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-08-18T14:40:00Z");

    private static CrashLogCandidate Candidate(string label = "This session", int minutesAgo = 5) =>
        new(label, $"/logs/{label}.log", Now.AddMinutes(-minutesAgo));

    private static CrashReport Report(params (string Id, int Hits)[] suspects) =>
        new([.. suspects.Select(s => new CrashSuspect(
            ModId.From(s.Id), s.Id, s.Hits, ImmutableArray.Create(s.Id)))]);

    private sealed class Harness
    {
        public List<ModId> Revealed { get; } = [];
        public string? Copied { get; private set; }
        public string? Analysed { get; private set; }
        public Func<string, Task<CrashReport>> Analyse { get; set; } = _ => Task.FromResult(CrashReport.Empty);
        public Func<Task<string?>> Pick { get; set; } = () => Task.FromResult<string?>(null);

        public CrashLogViewModel Build(params CrashLogCandidate[] candidates) =>
            new(candidates,
                path => { Analysed = path; return Analyse(path); },
                Pick,
                Revealed.Add,
                text => { Copied = text; return Task.CompletedTask; },
                () => Now);
    }

    [Fact]
    public void The_newest_log_is_selected_so_Analyze_is_one_click()
    {
        var vm = new Harness().Build(Candidate("This session"), Candidate("Previous session", 90));

        vm.Selected!.Candidate.Label.Should().Be("This session");
        vm.AnalyseCommand.CanExecute(null).Should().BeTrue();
        vm.SelectedDescription.Should().Be("This session · 5 minutes ago");
    }

    /// <summary>
    /// An install that has never run is not an error and not an empty table — it is a
    /// sentence telling the user what to do, and nothing to press.
    /// </summary>
    [Fact]
    public void With_no_logs_there_is_a_reason_on_screen_and_nothing_to_press()
    {
        var vm = new Harness().Build();

        vm.Selected.Should().BeNull();
        vm.AnalyseCommand.CanExecute(null).Should().BeFalse();
        vm.HasMessage.Should().BeTrue();
        vm.Message.Should().Contain("RimWorld");
    }

    [Fact]
    public async Task Analysing_fills_the_table_and_summarises_the_shape_of_the_evidence()
    {
        var harness = new Harness { Analyse = _ => Task.FromResult(Report(("a.mod", 12), ("b.mod", 2))) };
        var vm = harness.Build(Candidate());

        await vm.AnalyseCommand.ExecuteAsync(null);

        harness.Analysed.Should().Be("/logs/This session.log", "the SELECTED log is the one read");
        vm.Rows.Select(r => r.Name).Should().Equal("a.mod", "b.mod");
        vm.HasRows.Should().BeTrue();
        vm.Summary.Should().Contain("a.mod");
        vm.HasMessage.Should().BeFalse("the table is the answer, so no message competes with it");
    }

    /// <summary>
    /// Finding nothing is a RESULT — very likely "this crash was not a mod" — and the
    /// window has to say it. An empty table with no words reads as a broken tool.
    /// </summary>
    [Fact]
    public async Task A_log_with_no_mod_code_reports_that_as_a_finding()
    {
        var vm = new Harness().Build(Candidate());

        await vm.AnalyseCommand.ExecuteAsync(null);

        vm.Rows.Should().BeEmpty();
        vm.HasMessage.Should().BeTrue();
        vm.Message.Should().Contain("not a mod");
    }

    [Fact]
    public async Task An_unreadable_log_says_so_and_leaves_the_window_usable()
    {
        var harness = new Harness
        {
            Analyse = _ => throw new IOException("The process cannot access the file."),
        };
        var vm = harness.Build(Candidate());

        await vm.AnalyseCommand.ExecuteAsync(null);

        vm.Message.Should().Contain("Could not read");
        vm.IsBusy.Should().BeFalse("the finally releases it, so Analyze can be pressed again");
        vm.AnalyseCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task Opening_another_file_selects_and_analyses_it()
    {
        var harness = new Harness
        {
            Pick = () => Task.FromResult<string?>("/elsewhere/friend.log"),
            Analyse = _ => Task.FromResult(Report(("x.mod", 4))),
        };
        var vm = harness.Build(Candidate());

        await vm.OpenOtherCommand.ExecuteAsync(null);

        vm.Selected!.Candidate.Path.Should().Be("/elsewhere/friend.log");
        harness.Analysed.Should().Be("/elsewhere/friend.log");
        vm.Rows.Should().ContainSingle();
    }

    [Fact]
    public async Task Cancelling_the_file_picker_changes_nothing()
    {
        var harness = new Harness();
        var vm = harness.Build(Candidate());

        await vm.OpenOtherCommand.ExecuteAsync(null);

        vm.Sources.Should().ContainSingle("a cancelled pick must not add a phantom source");
        harness.Analysed.Should().BeNull();
    }

    [Fact]
    public async Task Revealing_a_suspect_hands_its_id_to_the_list()
    {
        var harness = new Harness { Analyse = _ => Task.FromResult(Report(("Brrainz.Harmony", 7))) };
        var vm = harness.Build(Candidate());
        await vm.AnalyseCommand.ExecuteAsync(null);

        vm.RevealCommand.Execute(vm.Rows[0]);

        harness.Revealed.Should().ContainSingle()
            .Which.Should().Be(ModId.From("Brrainz.Harmony"));
    }

    [Fact]
    public async Task The_copied_report_carries_the_source_and_the_ranking()
    {
        var harness = new Harness { Analyse = _ => Task.FromResult(Report(("a.mod", 9))) };
        var vm = harness.Build(Candidate("Previous session", 30));
        await vm.AnalyseCommand.ExecuteAsync(null);

        await vm.CopyReportCommand.ExecuteAsync(null);

        harness.Copied.Should().Contain("Previous session").And.Contain("a.mod").And.Contain("9");
    }
}
