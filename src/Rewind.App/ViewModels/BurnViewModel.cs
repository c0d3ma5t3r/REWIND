namespace Rewind.App.ViewModels;

/// <summary>
/// The Burn screen, laid out but not working yet: burning comes in a later milestone. It already shows
/// the blank disc it would use.
/// </summary>
public sealed class BurnViewModel : ViewModelBase
{
    private readonly DiscSession _session;

    public BurnViewModel(DiscSession session)
    {
        _session = session;
        // Raised after every look at the drives.
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(DiscSession.DrivesSummary)) return;
            OnPropertyChanged(nameof(DiscText));
            OnPropertyChanged(nameof(DriveText));
        };
    }

    private DriveCardViewModel? Blank => _session.Drives.FirstOrDefault(d => d.IsBlank);

    public string DiscText => Blank?.MediaText ?? "No blank disc";
    public string DriveText => Blank is { } d ? $"{d.Name}, {d.BusLabel}" : "Insert a blank DVD or Blu-ray.";
}
