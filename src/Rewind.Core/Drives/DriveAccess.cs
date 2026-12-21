using System.Runtime.InteropServices;
using Rewind.Core.Processes;

namespace Rewind.Core.Drives;

/// <summary>Result of checking whether the user may open the optical drives.</summary>
public sealed record DriveAccessReport(bool CanAccess, string? Problem, string? Fix);

/// <summary>
/// Checks that the user can read and write <c>/dev/sr*</c>. That needs membership of the
/// <c>cdrom</c> group on Debian and Ubuntu, or <c>optical</c> on Arch.
/// </summary>
public static partial class DriveAccess
{
    private const int R_OK = 4;
    private const int W_OK = 2;

    [LibraryImport("libc", EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Access(string path, int mode);

    public static async Task<DriveAccessReport> CheckAsync(
        IProcessRunner runner,
        IReadOnlyList<OpticalDrive> drives,
        string groupFile = "/etc/group",
        CancellationToken cancellationToken = default)
    {
        if (drives.Count == 0 || !OperatingSystem.IsLinux())
            return new DriveAccessReport(true, null, null);

        var denied = drives.Where(d => !HasAccess(d.Device)).Select(d => d.Device).ToList();
        if (denied.Count == 0) return new DriveAccessReport(true, null, null);

        var group = PickGroup(File.Exists(groupFile) ? await File.ReadAllLinesAsync(groupFile, cancellationToken) : []);
        var inGroup = false;
        var id = runner.Resolve("id");
        if (id is not null)
        {
            var groups = await runner.RunAsync(new ProcessSpec(id, "-nG"), cancellationToken: cancellationToken);
            inGroup = groups.StdOut.SelectMany(l => l.Split(' ')).Contains(group);
        }

        var problem = $"REWIND cannot open {string.Join(", ", denied)}.";
        var fix = inGroup
            ? $"You are in the '{group}' group, but this session started before you joined it. Log out and back in."
            : $"Add yourself to the '{group}' group: sudo usermod -aG {group} $USER, then log out and back in.";
        return new DriveAccessReport(false, problem, fix);
    }

    internal static string PickGroup(IEnumerable<string> groupLines)
    {
        var names = groupLines.Select(l => l.Split(':')[0]).ToHashSet(StringComparer.Ordinal);
        if (names.Contains("cdrom")) return "cdrom";
        if (names.Contains("optical")) return "optical";
        return "cdrom";
    }

    private static bool HasAccess(string device)
    {
        try
        {
            return Access(device, R_OK | W_OK) == 0;
        }
        catch (DllNotFoundException)
        {
            return true;
        }
        catch (EntryPointNotFoundException)
        {
            return true;
        }
    }
}
