using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Processes;
using Rewind.Core.Tools;

namespace Rewind.App.ViewModels;

public sealed partial class DrivesViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly Action<string> _navigate;

    public DrivesViewModel(AppServices services, DiscSession session, Action<string> navigate)
    {
        _services = services;
        _navigate = navigate;
        Session = session;
    }

    public DiscSession Session { get; }

    [ObservableProperty]
    public partial string? ActionMessage { get; set; }

    [RelayCommand]
    private void Select(DriveCardViewModel card) => Session.Select(card);

    [RelayCommand]
    private async Task Rescan()
    {
        _services.DriveMonitor.RescanNow();
        await Session.RescanDiscAsync();
    }

    [RelayCommand]
    private void GoRip() => _navigate("rip");

    [RelayCommand]
    private void GoBurn() => _navigate("burn");

    [RelayCommand]
    private async Task Eject()
    {
        if (Session.Selected is not { } card) return;
        var eject = _services.Runner.Resolve("eject");
        if (eject is null)
        {
            ActionMessage = "The eject command was not found (package: eject or util-linux).";
            return;
        }
        var result = await _services.Runner.RunAsync(new ProcessSpec(eject, card.Device));
        ActionMessage = result.Succeeded ? null : $"Could not eject {card.Device}: {string.Join(' ', result.StdErr)}";
        _services.DriveMonitor.RescanNow();
    }

    /// <summary>
    /// Opens the main feature in mpv's own window. The Player screen, which controls mpv over IPC,
    /// comes in a later milestone.
    /// </summary>
    [RelayCommand]
    private void PlayMain()
    {
        if (Session.Selected is not { } card) return;
        var mpv = _services.Runner.Resolve(_services.Settings.EffectiveMpv);
        if (mpv is null)
        {
            ActionMessage = "mpv was not found. The AppImage includes it; with the Flatpak or a source build, install mpv (for example sudo apt install mpv), or set its path in Settings.";
            return;
        }
        try
        {
            _services.Runner.StartDetached(MpvLauncher.ForMainFeature(mpv, card.Drive));
            ActionMessage = $"Opened {Session.DiscName} in mpv.";
        }
        catch (Exception ex)
        {
            ActionMessage = $"Could not start mpv: {ex.Message}";
        }
    }
}
