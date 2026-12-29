using System.Text.RegularExpressions;
using Rewind.Core.Discs;
using Rewind.Core.Processes;

namespace Rewind.Core.Ripping.MakeMkv;

/// <summary>Wraps <c>makemkvcon</c> in robot mode for scanning and ripping.</summary>
public sealed partial class MakeMkvRipper : IDiscRipper
{
    private readonly IProcessRunner _runner;
    private readonly Func<string> _executable;
    private readonly Func<int> _minLengthSeconds;
    private readonly Func<MakeMkvRunOptions> _runOptions;

    /// <param name="executable">Returns the makemkvcon path or name; read on each call so Settings changes apply.</param>
    /// <param name="minLengthSeconds">
    /// Passed as --minlength to both info and mkv, so title ids from a scan match the ids makemkvcon rips.
    /// </param>
    /// <param name="runOptions">--noscan and --cache, read on each call.</param>
    public MakeMkvRipper(
        IProcessRunner runner,
        Func<string>? executable = null,
        Func<int>? minLengthSeconds = null,
        Func<MakeMkvRunOptions>? runOptions = null)
    {
        _runOptions = runOptions ?? (() => MakeMkvRunOptions.Default);
        _runner = runner;
        _executable = executable ?? (() => "makemkvcon");
        _minLengthSeconds = minLengthSeconds ?? (() => 120);
    }

    public async Task<string?> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        var exe = _runner.Resolve(_executable());
        if (exe is null) return null;
        // "info disc:9999" lists drives without opening a disc; the first message names the version.
        var result = await _runner.RunAsync(
            new ProcessSpec(exe, "-r", "--cache=1", "info", "disc:9999"),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var line in result.StdOut)
        {
            var l = RobotLine.Parse(line);
            if (l?.Kind != "MSG") continue;
            var m = VersionRegex().Match(l.Field(3));
            if (m.Success) return m.Groups[1].Value;
        }
        return "unknown version";
    }

    public async Task<DiscInfo> ScanAsync(string device, CancellationToken cancellationToken = default)
    {
        var exe = RequireExecutable();
        var parser = new MakeMkvInfoParser();
        var result = await _runner.RunAsync(
            new ProcessSpec(exe, [.. CommonArgs(), "info", "dev:" + device]),
            onStdOut: parser.Feed,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var disc = parser.Build();
        if (!result.Succeeded || disc.Titles.Count == 0)
        {
            var problem = DescribeFailure(parser.Messages.Select(m => m.Text))?.Replace("/dev/srN", device, StringComparison.Ordinal)
                ?? $"makemkvcon could not read the disc in {device} (exit code {result.ExitCode}).";
            throw new RipFailedException(problem, Collapse(parser.Messages.Select(m => m.Text)));
        }
        return disc;
    }

    public async Task<string> RipTitleAsync(
        string device,
        int titleId,
        string outputDirectory,
        IProgress<RipProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var exe = RequireExecutable();
        Directory.CreateDirectory(outputDirectory);
        var before = Directory.GetFiles(outputDirectory, "*.mkv").ToHashSet(StringComparer.Ordinal);

        var parser = new MakeMkvProgressParser();
        var messages = new List<string>();
        var readErrors = 0;
        var result = await _runner.RunAsync(
            new ProcessSpec(exe, [.. CommonArgs(), "--progress=-same",
                "mkv", "dev:" + device, titleId.ToString(System.Globalization.CultureInfo.InvariantCulture), outputDirectory]),
            onStdOut: line =>
            {
                if (!parser.Feed(line)) return;
                if (line.StartsWith("MSG:", StringComparison.Ordinal) && parser.LastMessage is { } msg)
                {
                    lock (messages) messages.Add(msg);
                    readErrors = CountReadErrors(msg, readErrors);
                }
                progress?.Report(new RipProgress(parser.Total, parser.Step ?? parser.Operation, parser.LastMessage, readErrors));
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var written = Directory.GetFiles(outputDirectory, "*.mkv").Where(f => !before.Contains(f)).ToList();
        if (!result.Succeeded || written.Count == 0)
        {
            List<string> snapshot;
            lock (messages) snapshot = messages.ToList();
            var problem = DescribeFailure(snapshot)?.Replace("/dev/srN", device, StringComparison.Ordinal)
                ?? $"makemkvcon did not save title {titleId} (exit code {result.ExitCode}).";
            throw new RipFailedException(problem, Collapse(snapshot));
        }

        progress?.Report(new RipProgress(1, "Done", parser.LastMessage, readErrors));
        return written.OrderByDescending(f => new FileInfo(f).Length).First();
    }

    /// <summary>
    /// The read errors so far, after one more message. Each unreadable spot is reported as "Error 'Scsi error
    /// - MEDIUM ERROR:L-EC UNCORRECTABLE ERROR' occurred while reading '/VIDEO_TS/VTS_02_1.VOB' at offset …",
    /// or on a Blu-ray as "Hash check failed for file … at offset …"; at the end MakeMKV sums them up as
    /// "Encountered 12 errors of type 'Read Error'". MakeMKV leaves those sectors out and carries on.
    /// </summary>
    internal static int CountReadErrors(string message, int soFar)
    {
        var total = TotalErrorsRegex().Match(message);
        if (total.Success && int.TryParse(total.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var n))
            return Math.Max(soFar, n);
        return message.Contains("occurred while reading", StringComparison.OrdinalIgnoreCase)
               || message.Contains("hash check failed", StringComparison.OrdinalIgnoreCase)
            ? soFar + 1
            : soFar;
    }

    [GeneratedRegex(@"Encountered (\d+) errors? of type '(?:Read Error|Hash check)", RegexOptions.IgnoreCase)]
    private static partial Regex TotalErrorsRegex();

    /// <summary>Picks out the messages people need to act on, such as an expired beta key.</summary>
    internal static string? DescribeFailure(IEnumerable<string> messages)
    {
        var list = messages.ToList();
        if (list.FirstOrDefault(IsRegionMismatch) is not null) return RegionMismatch;
        foreach (var m in list)
        {
            if (m.Contains("evaluation period", StringComparison.OrdinalIgnoreCase)
                || m.Contains("registration key", StringComparison.OrdinalIgnoreCase)
                || m.Contains("too old", StringComparison.OrdinalIgnoreCase))
                return "MakeMKV refused to run: " + m + " Paste the current beta key in MakeMKV, or update MakeMKV.";
            if (m.Contains("no disc", StringComparison.OrdinalIgnoreCase))
                return "There is no disc in the drive.";
        }
        return list.LastOrDefault(m => m.Contains("fail", StringComparison.OrdinalIgnoreCase)
                                           || m.Contains("error", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Robot mode, --minlength, and the options that let several makemkvcon processes share the drives.</summary>
    private List<string> CommonArgs()
    {
        var args = new List<string> { "-r", $"--minlength={_minLengthSeconds()}" };
        var options = _runOptions();
        // --noscan: don't touch other drives' media while starting. Each process then reads only the drive it was given.
        if (options.NoScan) args.Add("--noscan");
        if (options.CacheMegabytes > 0)
            args.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"--cache={options.CacheMegabytes}"));
        return args;
    }

    /// <summary>
    /// An RPC-2 drive refuses a DVD whose region code differs from the drive's region, or any region-coded
    /// DVD while the drive has no region set yet. The drive reports it as a SCSI "ILLEGAL REQUEST" sense.
    /// </summary>
    internal static bool IsRegionMismatch(string message) =>
        message.Contains("REGION CODE IS MISMATCHED", StringComparison.OrdinalIgnoreCase)
        || message.Contains("MEDIA REGION CODE", StringComparison.OrdinalIgnoreCase);

    public const string RegionMismatch =
        "The drive won't read this DVD because the disc's region doesn't match the drive's region. "
        + "Most drives are region-locked (RPC-2), and a new drive has no region set until you set one. "
        + "To set it: sudo apt install regionset, then sudo regionset /dev/srN. "
        + "The drive allows only a few region changes (usually 5), and the last one is permanent. "
        + "REWIND never changes the region itself.";

    /// <summary>Folds runs of the same message into one line with a count, so a repeated error doesn't fill the screen.</summary>
    internal static IReadOnlyList<string> Collapse(IEnumerable<string> messages)
    {
        var result = new List<string>();
        string? last = null;
        var count = 0;
        void Flush()
        {
            if (last is not null) result.Add(count > 1 ? $"{last} (×{count})" : last);
        }
        foreach (var m in messages)
        {
            if (m == last) { count++; continue; }
            Flush();
            last = m;
            count = 1;
        }
        Flush();
        return result;
    }

    private string RequireExecutable() =>
        _runner.Resolve(_executable())
        ?? throw new RipFailedException(
            "makemkvcon was not found. The AppImage includes it; when running with dotnet run, use packaging/build.sh tools, or set its path in Settings.");

    [GeneratedRegex(@"MakeMKV v?([0-9][^\s]*)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionRegex();
}

/// <summary>makemkvcon options that matter when several drives rip at once.</summary>
/// <param name="NoScan">Pass --noscan, so a makemkvcon process does not open the other drives' discs.</param>
/// <param name="CacheMegabytes">--cache read buffer in MB; 0 keeps MakeMKV's own setting.</param>
public sealed record MakeMkvRunOptions(bool NoScan, int CacheMegabytes)
{
    public static MakeMkvRunOptions Default { get; } = new(true, 0);
}
