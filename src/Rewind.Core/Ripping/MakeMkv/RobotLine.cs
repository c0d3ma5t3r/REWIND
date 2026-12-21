using System.Text;

namespace Rewind.Core.Ripping.MakeMkv;

/// <summary>
/// One line of makemkvcon robot-mode (-r) output, such as
/// <c>TINFO:0,9,0,"2:28:14"</c>: a prefix, then comma-separated fields where strings are quoted.
/// </summary>
public sealed record RobotLine(string Kind, IReadOnlyList<string> Fields)
{
    public static RobotLine? Parse(string line)
    {
        var colon = line.IndexOf(':');
        if (colon <= 0) return null;
        var kind = line[..colon];
        if (!kind.All(char.IsAsciiLetterUpper)) return null;
        return new RobotLine(kind, SplitFields(line.AsSpan(colon + 1)));
    }

    public string Field(int i) => i < Fields.Count ? Fields[i] : string.Empty;

    public int Int(int i) => int.TryParse(Field(i), out var v) ? v : 0;

    public long Long(int i) => long.TryParse(Field(i), out var v) ? v : 0;

    internal static List<string> SplitFields(ReadOnlySpan<char> s)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (inQuotes)
            {
                if (c == '\\' && i + 1 < s.Length && s[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"' && i + 1 < s.Length && s[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') inQuotes = false;
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }
}
