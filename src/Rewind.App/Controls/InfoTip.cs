using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Rewind.App.Controls;

/// <summary>
/// A small "i" that holds an explanation in its tooltip, so the page itself stays short. Shows on
/// hover, on a click and on keyboard focus.
/// </summary>
public sealed class InfoTip : Border
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<InfoTip, string?>(nameof(Text));

    static InfoTip()
    {
        FocusableProperty.OverrideDefaultValue<InfoTip>(true);
        TextProperty.Changed.AddClassHandler<InfoTip>((tip, e) =>
        {
            ToolTip.SetTip(tip, e.NewValue);
            AutomationProperties.SetName(tip, e.NewValue as string);
        });
    }

    public InfoTip()
    {
        ToolTip.SetShowDelay(this, 150);
        Child = new TextBlock
        {
            Text = "i",
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        // Inside a switch's label, a click on the "i" must not flip the switch.
        e.Handled = true;
        ToolTip.SetIsOpen(this, true);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional) ToolTip.SetIsOpen(this, true);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        ToolTip.SetIsOpen(this, false);
    }
}
