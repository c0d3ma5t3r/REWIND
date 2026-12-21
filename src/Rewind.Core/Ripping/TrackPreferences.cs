using Rewind.Core.Discs;

namespace Rewind.Core.Ripping;

/// <summary>
/// Which audio and subtitle tracks match the preferred languages. The Rip screen uses it to show
/// what will be kept; MakeMKV applies its own selection rule when it rips.
/// </summary>
public static class TrackPreferences
{
    public static bool IsPreferred(TrackInfo track, IReadOnlyCollection<string> languages, bool includeCommentary)
    {
        if (track.Type == TrackType.Video) return true;
        if (track.IsCommentary && !includeCommentary) return false;
        if (string.IsNullOrEmpty(track.LanguageCode)) return true;
        return languages.Contains(track.LanguageCode, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A MakeMKV default selection rule (app_DefaultSelectionString) for these preferences, built on
    /// MakeMKV's own default rule with the preferred languages in place of "favlang".
    /// </summary>
    public static string ToMakeMkvSelectionRule(IReadOnlyCollection<string> languages, bool includeCommentary)
    {
        var langs = languages.Where(l => l.Length == 3 && l.All(char.IsAsciiLetterLower)).ToList();
        var favs = langs.Count > 0 ? string.Join('|', langs) : "favlang";
        var rule = $"-sel:all,+sel:({favs}|nolang|single),-sel:(havemulti|havecore),-sel:mvcvideo";
        if (!includeCommentary) rule += ",-sel:special";
        return rule + ",=100:all,-10:favlang";
    }
}
