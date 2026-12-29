using Rewind.Core.Discs;

namespace Rewind.Core.Ripping;

/// <summary>Progress of one rip, for a progress bar.</summary>
/// <param name="ReadErrors">Sectors the drive could not read so far, for this title. Their part of the video is missing or damaged.</param>
public sealed record RipProgress(double Fraction, string? Step, string? Message, int ReadErrors = 0);

public sealed class RipFailedException(string message, IReadOnlyList<string>? details = null) : Exception(message)
{
    public IReadOnlyList<string> Details { get; } = details ?? Array.Empty<string>();
}

/// <summary>
/// Reads a disc's titles and saves titles as lossless MKV. makemkvcon is the backend today;
/// the interface leaves room for another, such as a libbluray-based one.
/// </summary>
public interface IDiscRipper
{
    /// <summary>Name and version of the backend, or null when it is not installed.</summary>
    Task<string?> GetVersionAsync(CancellationToken cancellationToken = default);

    Task<DiscInfo> ScanAsync(string device, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves one title into <paramref name="outputDirectory"/> and returns the path of the MKV it wrote.
    /// </summary>
    Task<string> RipTitleAsync(
        string device,
        int titleId,
        string outputDirectory,
        IProgress<RipProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
