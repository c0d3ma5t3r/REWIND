namespace Rewind.Core.Ripping.MakeMkv;

/// <summary>Attribute ids used in CINFO, TINFO and SINFO lines (AP_ItemAttributeId in apdefs.h).</summary>
internal static class MakeMkvAttribute
{
    public const int Type = 1;
    public const int Name = 2;
    public const int LangCode = 3;
    public const int LangName = 4;
    public const int CodecId = 5;
    public const int CodecShort = 6;
    public const int CodecLong = 7;
    public const int ChapterCount = 8;
    public const int Duration = 9;
    public const int DiskSize = 10;
    public const int DiskSizeBytes = 11;
    public const int SourceFileName = 16;
    public const int VideoSize = 19;
    public const int StreamFlags = 22;
    public const int OutputFileName = 27;
    public const int MetadataLanguageCode = 28;
    public const int MetadataLanguageName = 29;
    public const int VolumeName = 32;
    public const int AudioChannelLayoutName = 40;
}
