using Avalonia.Media;

namespace Rewind.App.Controls;

/// <summary>The app's line icons, drawn on a 24 by 24 grid and stroked by <see cref="Icon"/>.</summary>
public static class Icons
{
    public static Geometry Drives { get; } = Geometry.Parse("M12 3a9 9 0 1 0 0 18a9 9 0 0 0 0-18M12 9.5a2.5 2.5 0 1 0 0 5a2.5 2.5 0 0 0 0-5");
    public static Geometry Rip { get; } = Geometry.Parse("M12 3v11M7.5 10l4.5 4.5L16.5 10M4 16v4h16v-4");
    public static Geometry Library { get; } = Geometry.Parse("M4 4h4v16H4zM10 4h4v16h-4zM16.2 5l3.6-.8L22 19l-3.6 .8z");
    public static Geometry Play { get; } = Geometry.Parse("M7 4l13 8L7 20z");
    public static Geometry Pause { get; } = Geometry.Parse("M8 4v16M16 4v16");
    public static Geometry Stop { get; } = Geometry.Parse("M6 6h12v12H6z");
    public static Geometry PreviousChapter { get; } = Geometry.Parse("M19 5l-9 7l9 7zM5 5v14");
    public static Geometry NextChapter { get; } = Geometry.Parse("M5 5l9 7l-9 7zM19 5v14");
    public static Geometry Volume { get; } = Geometry.Parse("M4 9v6h4l5 4V5L8 9zM16.5 8.5a5 5 0 0 1 0 7");
    public static Geometry Burn { get; } = Geometry.Parse("M12 3c1 4 6 6 6 11a6 6 0 0 1-12 0c0-2 1-3.5 2-4.5c.5 1.5 1.5 2 2 2C10 8 11 5 12 3z");
    public static Geometry Refresh { get; } = Geometry.Parse("M20 11a8 8 0 0 0-14.5-4L3 9.5M3 4v5.5h5.5M4 13a8 8 0 0 0 14.5 4l2.5-2.5M21 20v-5.5h-5.5");
    public static Geometry Settings { get; } = Geometry.Parse("M4 7h9M19 7h1M4 17h1M11 17h9M16 4.5a2.5 2.5 0 1 0 0 5a2.5 2.5 0 0 0 0-5M8 14.5a2.5 2.5 0 1 0 0 5a2.5 2.5 0 0 0 0-5");
    public static Geometry Eject { get; } = Geometry.Parse("M12 4l8 10H4zM4 19h16");
    public static Geometry Folder { get; } = Geometry.Parse("M3 6h6l2 2.5h10V19H3z");
    public static Geometry Search { get; } = Geometry.Parse("M10.5 4a6.5 6.5 0 1 0 0 13a6.5 6.5 0 0 0 0-13M15.5 15.5L21 21");
    public static Geometry Link { get; } = Geometry.Parse("M14 4h6v6M20 4l-9 9M18 14v6H4V6h6");
    public static Geometry Chevron { get; } = Geometry.Parse("M9 5l7 7l-7 7");
    public static Geometry Key { get; } = Geometry.Parse("M8 11a4 4 0 1 0 0 8a4 4 0 0 0 0-8M11 12l8-8M16 7l3 3");
    public static Geometry Tracks { get; } = Geometry.Parse("M4 14v-2a8 8 0 0 1 16 0v2M4 14h3v6H4zM17 14h3v6h-3z");
    public static Geometry Quality { get; } = Geometry.Parse("M3 5h18v14H3zM7 5v14M17 5v14M3 12h18");
    public static Geometry Subtitles { get; } = Geometry.Parse("M3 5h18v14H3zM7 11h3M13 11h4M7 15h6M16 15h1");
    public static Geometry Check { get; } = Geometry.Parse("M5 12.5l5 5L19 7");
    public static Geometry Plus { get; } = Geometry.Parse("M12 5v14M5 12h14");
    public static Geometry Close { get; } = Geometry.Parse("M6 6l12 12M18 6L6 18");
}
