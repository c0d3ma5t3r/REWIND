namespace Rewind.Core.Drives;

/// <summary>
/// Turns the KEY=VALUE output of <c>udevadm info --query=property</c> into an <see cref="OpticalDrive"/>.
/// </summary>
public static class UdevProperties
{
    public static IReadOnlyDictionary<string, string> Parse(IEnumerable<string> lines)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            // udevadm monitor prefixes nothing; udevadm info --export quotes values. Handle both.
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq];
            var value = line[(eq + 1)..];
            if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'') value = value[1..^1];
            props[key] = value;
        }
        return props;
    }

    public static OpticalDrive ToDrive(string device, IReadOnlyDictionary<string, string> props, string? fallbackName = null)
    {
        return new OpticalDrive(
            device,
            DriveName(props, fallbackName, device),
            Bus(props),
            Media(props),
            Capabilities(props));
    }

    internal static DriveBus Bus(IReadOnlyDictionary<string, string> props)
    {
        var bus = props.GetValueOrDefault("ID_BUS");
        var path = props.GetValueOrDefault("ID_PATH") ?? string.Empty;
        // Some USB-SATA bridges report ID_BUS=scsi, but the device path still goes through USB.
        if (bus == "usb" || path.Contains("-usb-", StringComparison.Ordinal) || props.ContainsKey("ID_USB_DRIVER"))
            return DriveBus.Usb;
        return bus is "ata" or "scsi" ? DriveBus.Internal : DriveBus.Unknown;
    }

    internal static DiscMedia Media(IReadOnlyDictionary<string, string> props)
    {
        if (!IsSet(props, "ID_CDROM_MEDIA")) return DiscMedia.Empty;

        var blank = props.GetValueOrDefault("ID_CDROM_MEDIA_STATE") == "blank";
        var kind = MediaKind.Unknown;
        foreach (var key in props.Keys)
        {
            if (!key.StartsWith("ID_CDROM_MEDIA_", StringComparison.Ordinal) || !IsSet(props, key)) continue;
            var rest = key["ID_CDROM_MEDIA_".Length..];
            if (rest.StartsWith("BD", StringComparison.Ordinal)) { kind = MediaKind.BluRay; break; }
            if (rest.StartsWith("DVD", StringComparison.Ordinal)) kind = MediaKind.Dvd;
            else if (rest.StartsWith("CD", StringComparison.Ordinal) && kind == MediaKind.Unknown) kind = MediaKind.Cd;
        }

        var label = props.GetValueOrDefault("ID_FS_LABEL");
        return new DiscMedia(kind, blank, string.IsNullOrWhiteSpace(label) ? null : label);
    }

    internal static BurnCapabilities Capabilities(IReadOnlyDictionary<string, string> props)
    {
        var caps = BurnCapabilities.None;
        void Flag(string key, BurnCapabilities c) { if (IsSet(props, key)) caps |= c; }
        Flag("ID_CDROM_CD_R", BurnCapabilities.CdR);
        Flag("ID_CDROM_CD_RW", BurnCapabilities.CdRw);
        Flag("ID_CDROM_DVD_R", BurnCapabilities.DvdR);
        Flag("ID_CDROM_DVD_RW", BurnCapabilities.DvdRw);
        Flag("ID_CDROM_DVD_PLUS_R", BurnCapabilities.DvdPlusR);
        Flag("ID_CDROM_DVD_PLUS_RW", BurnCapabilities.DvdPlusRw);
        Flag("ID_CDROM_DVD_PLUS_R_DL", BurnCapabilities.DvdPlusRDl);
        Flag("ID_CDROM_DVD_R_DL", BurnCapabilities.DvdRDl);
        Flag("ID_CDROM_BD_R", BurnCapabilities.BdR);
        Flag("ID_CDROM_BD_RE", BurnCapabilities.BdRe);
        return caps;
    }

    private static string DriveName(IReadOnlyDictionary<string, string> props, string? fallback, string device)
    {
        static string Clean(string? s) => (s ?? string.Empty).Replace('_', ' ').Trim();
        var vendor = Clean(props.GetValueOrDefault("ID_VENDOR"));
        var model = Clean(props.GetValueOrDefault("ID_MODEL"));
        var name = string.Join(' ', new[] { vendor, model }.Where(s => s.Length > 0));
        if (name.Length > 0) return name;
        return string.IsNullOrWhiteSpace(fallback) ? device : fallback.Trim();
    }

    private static bool IsSet(IReadOnlyDictionary<string, string> props, string key) =>
        props.TryGetValue(key, out var v) && v == "1";
}
