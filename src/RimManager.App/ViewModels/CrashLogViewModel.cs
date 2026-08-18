using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RimManager.Core.Analysis;
using RimManager.Core.Domain;
using RimManager.Core.Locators;

namespace RimManager.App.ViewModels;

/// <summary>
/// "Which mod broke my game?" — the window over the crash-log analysis.
/// <para>
/// The engine (<c>CrashLogRanker</c>, <c>CrashLogAnalyzer</c>) has existed and been tested
/// since the spec was written and was reachable from nothing: a shipped capability with no
/// door on it, while the question it answers is the one every RimWorld player asks after a
/// crash. This is the door.
/// </para>
/// <para>
/// Non-modal, like the rule editor: a reference you keep open beside the load order while
/// you act on it, not a dialog that holds the app hostage. The analysis is handed in as a
/// delegate rather than reaching for the workspace itself, which keeps this view model
/// constructible — and therefore testable — without a scan, a filesystem or Cecil.
/// </para>
/// </summary>
public sealed partial class CrashLogViewModel : ObservableObject
{
    private readonly Func<string, Task<CrashReport>> _analyse;
    private readonly Func<Task<string?>> _pickFile;
    private readonly Action<ModId> _reveal;
    private readonly Func<string, Task> _copy;
    private readonly Func<DateTimeOffset> _now;

    private CrashReport _report = CrashReport.Empty;

    public CrashLogViewModel(
        IReadOnlyList<CrashLogCandidate> candidates,
        Func<string, Task<CrashReport>> analyse,
        Func<Task<string?>> pickFile,
        Action<ModId> reveal,
        Func<string, Task> copy,
        Func<DateTimeOffset>? now = null)
    {
        _analyse = analyse;
        _pickFile = pickFile;
        _reveal = reveal;
        _copy = copy;
        _now = now ?? (() => DateTimeOffset.UtcNow);

        foreach (var row in CrashLogPresenter.Sources(candidates, _now())) Sources.Add(row);
        Selected = Sources.Count > 0 ? Sources[0] : null;

        Message = Sources.Count == 0
            ? CrashLogPresenter.NoCandidatesMessage()
            : CrashLogPresenter.EmptyMessage(_report, analysed: false);
    }

    /// <summary>The logs the game has written, newest first, plus anything the user opened.</summary>
    public ObservableCollection<CrashLogCandidateRow> Sources { get; } = [];

    public ObservableCollection<CrashSuspectRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedDescription))]
    [NotifyCanExecuteChangedFor(nameof(AnalyseCommand))]
    private CrashLogCandidateRow? _selected;

    /// <summary>"Previous session · 30 minutes ago".</summary>
    public string SelectedDescription => Selected?.Text ?? string.Empty;

    /// <summary>The sentence above the table — the shape of the evidence, never a verdict.</summary>
    [ObservableProperty] private string _summary = string.Empty;

    /// <summary>Shown INSTEAD of the table, and only when there is no table to show.</summary>
    [ObservableProperty] private string _message = string.Empty;

    public bool HasRows => Rows.Count > 0;

    public bool HasMessage => Message.Length > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AnalyseCommand))]
    private bool _isBusy;

    private bool CanAnalyse => !IsBusy && Selected is not null;

    /// <summary>
    /// Reads the log and ranks the mods named in it. Off the UI thread by the caller's
    /// delegate — the analysis opens every active mod's assemblies with Cecil, which is
    /// the same cost as a conflict scan and nothing a window may do inline.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAnalyse))]
    private async Task Analyse()
    {
        if (Selected?.Candidate is not { } source) return;

        IsBusy = true;
        Message = "Reading the log…";
        Rows.Clear();
        OnPropertyChanged(nameof(HasRows));

        try
        {
            _report = await _analyse(source.Path);

            foreach (var row in CrashLogPresenter.Rows(_report)) Rows.Add(row);

            Summary = CrashLogPresenter.Summarise(_report);
            Message = CrashLogPresenter.EmptyMessage(_report, analysed: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Named, because the two ways this fails need different acts from the user:
            // a file being rewritten right now (relaunch the game and take the other log)
            // is not a file they are not allowed to read.
            _report = CrashReport.Empty;
            Summary = string.Empty;
            Message = $"Could not read that log — {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(HasRows));
            OnPropertyChanged(nameof(HasMessage));
        }
    }

    /// <summary>Any log, from anywhere — a friend's file, or one kept from last week.</summary>
    [RelayCommand]
    private async Task OpenOther()
    {
        if (await _pickFile() is not { } path) return;

        var opened = new CrashLogCandidate("Opened file", path, _now());
        var row = new CrashLogCandidateRow(CrashLogPresenter.Describe(opened, _now()), opened);
        Sources.Add(row);
        Selected = row;

        await Analyse();
    }

    /// <summary>Selects the mod in the load order behind this window.</summary>
    [RelayCommand]
    private void Reveal(CrashSuspectRow? row)
    {
        if (row is not null) _reveal(ModId.From(row.PackageId));
    }

    /// <summary>The whole finding as text, for the thread where the help actually is.</summary>
    [RelayCommand]
    private Task CopyReport() => _copy(CrashLogPresenter.CopyText(_report, Selected?.Candidate, _now()));
}
