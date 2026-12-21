namespace Rewind.Core.Ripping.MakeMkv;

/// <summary>
/// Follows makemkvcon's progress lines: <c>PRGT</c> (total operation name), <c>PRGC</c> (current
/// step name) and <c>PRGV:current,total,max</c>, plus <c>MSG</c> lines.
/// </summary>
public sealed class MakeMkvProgressParser
{
    public string? Operation { get; private set; }
    public string? Step { get; private set; }

    /// <summary>Progress of the whole operation, 0 to 1.</summary>
    public double Total { get; private set; }

    /// <summary>Progress of the current step, 0 to 1.</summary>
    public double Current { get; private set; }

    public string? LastMessage { get; private set; }

    /// <summary>Returns true when the line changed progress, step names or the last message.</summary>
    public bool Feed(string line)
    {
        var l = RobotLine.Parse(line);
        if (l is null) return false;
        switch (l.Kind)
        {
            case "PRGV":
                var max = l.Long(2);
                if (max <= 0) return false;
                Current = Math.Clamp((double)l.Long(0) / max, 0, 1);
                Total = Math.Clamp((double)l.Long(1) / max, 0, 1);
                return true;
            case "PRGT":
                Operation = l.Field(2);
                return true;
            case "PRGC":
                Step = l.Field(2);
                return true;
            case "MSG":
                LastMessage = l.Field(3);
                return true;
            default:
                return false;
        }
    }
}
