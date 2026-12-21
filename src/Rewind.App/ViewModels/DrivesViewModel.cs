using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Processes;

namespace Rewind.App.ViewModels;

public sealed partial class DrivesViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly Action<string> _navigate;

    private readonly PlayerViewModel _player;

    public DrivesViewModel(AppServices services, DiscSession session, PlayerViewModel player, Action<string> navigate)
    {
        _player = player;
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

    /// <summary>Plays the main feature on the Player screen.</summary>
    [RelayCommand]
    private async Task PlayMain()
    {
        if (Session.Selected is null) return;
        _navigate("player");
        await _player.PlayDiscCommand.ExecuteAsync(null);
    }
}
