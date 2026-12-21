using Rewind.Core.Processes;

namespace Rewind.Core.Drives;

public interface IDriveScanner
{
    Task<IReadOnlyList<OpticalDrive>> ScanAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Lists optical drives from <c>/sys/class/block/sr*</c> and asks udev about each one. Works the same
/// for USB and internal drives. Without udevadm it still lists drives, but cannot see the disc.
/// </summary>
public sealed class DriveScanner : IDriveScanner
{
    private readonly IProcessRunner _runner;
    private readonly string _sysBlock;

    public DriveScanner(IProcessRunner runner, string sysBlock = "/sys/class/block")
    {
        _runner = runner;
        _sysBlock = sysBlock;
    }

    public async Task<IReadOnlyList<OpticalDrive>> ScanAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_sysBlock)) return Array.Empty<OpticalDrive>();

        var names = Directory.EnumerateFileSystemEntries(_sysBlock, "sr*")
            .Select(Path.GetFileName)
            .OfType<string>()
            .OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal)
            .ToList();

        var udevadm = _runner.Resolve("udevadm");
        var drives = new List<OpticalDrive>(names.Count);
        foreach (var name in names)
        {
            var device = "/dev/" + name;
            var sysName = ReadSysName(name);
            IReadOnlyDictionary<string, string> props = new Dictionary<string, string>();
            if (udevadm is not null)
            {
                var result = await _runner.RunAsync(
                    new ProcessSpec(udevadm, "info", "--query=property", "--name=" + device),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (result.Succeeded) props = UdevProperties.Parse(result.StdOut);
            }
            drives.Add(UdevProperties.ToDrive(device, props, sysName) with { GenericDevice = ReadGenericDevice(name) });
        }
        return drives;
    }

    /// <summary>The sg node from /sys/class/block/srN/device/scsi_generic/, present only when the sg module is loaded.</summary>
    private string? ReadGenericDevice(string name)
    {
        try
        {
            var dir = Path.Combine(_sysBlock, name, "device", "scsi_generic");
            if (!Directory.Exists(dir)) return null;
            var sg = Directory.EnumerateFileSystemEntries(dir, "sg*").Select(Path.GetFileName).FirstOrDefault();
            return sg is null ? null : "/dev/" + sg;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private string? ReadSysName(string name)
    {
        string Read(string file)
        {
            try { return File.ReadAllText(Path.Combine(_sysBlock, name, "device", file)).Trim(); }
            catch (IOException) { return string.Empty; }
            catch (UnauthorizedAccessException) { return string.Empty; }
        }
        var s = $"{Read("vendor")} {Read("model")}".Trim();
        return s.Length == 0 ? null : s;
    }
}
