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

    [ObservableProperty] public partial bool IsWriting { get; set; }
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

        var current = Job.Titles.Count > 0 ? Job.Titles[Math.Min(Job.CurrentIndex, Job.Titles.Count - 1)] : null;
        Status = Job.State switch
        {
            RipJobState.Queued => "Waiting for " + Job.Device,
            RipJobState.Ripping when current is not null =>
                $"Saving title {current.Title.Id} ({Job.CurrentIndex + 1} of {Job.Titles.Count}) · makemkvcon",
            RipJobState.Writing when Job.BackgroundStep is not null => "Disc done · making the smaller copy",
            RipJobState.Writing => "Disc done · copying to the library",
            RipJobState.Done => "Done",
            RipJobState.Failed => "Failed",
            RipJobState.Cancelled => Job.Step == "Discarded" ? "Discarded" : "Cancelled",
            RipJobState.AwaitingReview => "Disc read · its names wait to be checked",
            _ => Job.State.ToString(),
        };

        Detail = Job.State switch
        {
            RipJobState.Ripping => $"{Percent:0}%" + (Job.Remaining is { } r ? $" · ETA {r:h\\:mm\\:ss}" : string.Empty)
                                   + (Job.Step is { } s ? $" · {s}" : string.Empty)
                                   + (Job.BackgroundStep is { } b ? Environment.NewLine + b : string.Empty),
            RipJobState.Writing when Job.BackgroundStep is { } b => b,
            RipJobState.Writing => $"{WritePercent:0}% copied",
            RipJobState.Failed => Job.Error ?? "Unknown error",
            RipJobState.Done => string.Join(Environment.NewLine, Job.SavedFiles),
            _ => string.Empty,
        };
        CancelCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(IsActive))]
    private void Cancel() => _queue.Cancel(Job);
}
