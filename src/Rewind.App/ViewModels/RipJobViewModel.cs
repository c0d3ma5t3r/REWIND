using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.Core.Ripping;

namespace Rewind.App.ViewModels;

/// <summary>A queued or running rip. <see cref="Refresh"/> copies the job's state on the UI thread.</summary>
public sealed partial class RipJobViewModel : ObservableObject
{
    private readonly RipQueue _queue;

    public RipJobViewModel(RipJob job, RipQueue queue)
    {
        Job = job;
        _queue = queue;
        Refresh();
    }

    public RipJob Job { get; }

    /// <summary>The state at the last refresh, to tell a new state from a new percentage.</summary>
    public DiscProgressState State { get; private set; }

    [ObservableProperty] public partial string Status { get; set; } = string.Empty;
    [ObservableProperty] public partial double Percent { get; set; }
    [ObservableProperty] public partial string Detail { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial bool IsFailed { get; set; }
    [ObservableProperty] public partial bool IsDone { get; set; }

    /// <summary>Saved, but the check found skips or damage in a file.</summary>
    [ObservableProperty] public partial bool IsDamaged { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StopText), nameof(StopTip))]
    public partial bool IsWriting { get; set; }

    [ObservableProperty] public partial bool CanResume { get; set; }

    /// <summary>Why it could not be resumed, until it is.</summary>
    private string? _resumeProblem;

    // Once the disc is read, its files are kept, so the work can carry on later.
    public string StopText => IsWriting ? "Stop" : "Cancel";
    public string StopTip => IsWriting ? "Stop for now. The files read from the disc are kept, so you can resume without it." : "Cancel this rip";

    [ObservableProperty] public partial double WritePercent { get; set; }

    public void Refresh()
    {
        State = SessionProgress.StateOf(Job).State;
        Percent = Math.Round(Job.Fraction * 100, 1);
        WritePercent = Math.Round(Job.WriteFraction * 100, 1);
        IsActive = Job.IsActive;
        IsWriting = Job.State == RipJobState.Writing;
        IsFailed = Job.State == RipJobState.Failed;
        IsDone = Job.State == RipJobState.Done;
        IsDamaged = Job.Damaged.Count > 0;
        CanResume = Job.CanResume;
        if (!CanResume) _resumeProblem = null;

        var current = Job.Titles.Count > 0 ? Job.Titles[Math.Min(Job.CurrentIndex, Job.Titles.Count - 1)] : null;
        Status = Job.State switch
        {
            RipJobState.Queued => "Waiting for " + Job.Device,
            RipJobState.Ripping when current is not null =>
                $"Saving title {current.Title.Id} ({Job.CurrentIndex + 1} of {Job.Titles.Count}) · makemkvcon",
            RipJobState.Writing when Job.BackgroundStep is not null => "Disc done · making the smaller copy",
            RipJobState.Writing => "Disc done · copying to the library",
            RipJobState.Done when Job.Damaged.Count > 0 => "Done · some files skip",
            RipJobState.Done => "Done",
            RipJobState.Failed => "Failed",
            RipJobState.Cancelled => Job.Step == "Discarded" ? "Discarded" : CanResume ? "Stopped" : "Cancelled",
            RipJobState.AwaitingReview => "Disc read · its names wait to be checked",
            _ => Job.State.ToString(),
        };

        Detail = _resumeProblem ?? Job.State switch
        {
            RipJobState.Cancelled when CanResume => "The files read from the disc are kept. Resume carries on from the first file not yet saved, without the disc.",
            RipJobState.Ripping => $"{Percent:0}%" + (Job.Remaining is { } r ? $" · ETA {r:h\\:mm\\:ss}" : string.Empty)
                                   + (Job.Step is { } s ? $" · {s}" : string.Empty)
                                   + (Job.BackgroundStep is { } b ? Environment.NewLine + b : string.Empty),
            RipJobState.Writing when Job.BackgroundStep is { } b => b,
            RipJobState.Writing => $"{WritePercent:0}% copied",
            RipJobState.Failed => Job.Error ?? "Unknown error",
            RipJobState.Done => RipQueue.DamageNote(Job) is { } damage
                ? damage + Environment.NewLine + string.Join(Environment.NewLine, Job.SavedFiles)
                : string.Join(Environment.NewLine, Job.SavedFiles),
            _ => string.Empty,
        };
        CancelCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(IsActive))]
    private void Cancel() => _queue.Cancel(Job);

    [RelayCommand(CanExecute = nameof(CanResume))]
    private void Resume()
    {
        var problems = _queue.Resume(Job);
        _resumeProblem = problems.Count > 0 ? "Could not resume: " + string.Join(Environment.NewLine, problems) : null;
        Refresh();
    }
}
