namespace Rewind.Core.Updates;

/// <summary>
/// The dependency versions this REWIND release is built with. They must match packaging/mpv/versions.env
/// and packaging/makemkv/versions.env (a test checks), and the Avalonia package version.
/// </summary>
public static class PinnedVersions
{
    public const string MakeMkv = "2.1.0";
    public const string Mpv = "0.42.0";
    public const string LibBluray = "1.5.1";
    public const string HandBrake = "1.11.2";
    public const string Avalonia = "12.2.2";
}
