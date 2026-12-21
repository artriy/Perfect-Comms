namespace VoiceChatPlugin.VoiceChat;

internal enum SettingKind
{
    Option,
    Parent,
    Child,
    CompactChild,
    Grandchild,
    ActionHeading,
    Banner
}

internal readonly record struct SettingPosition(
    float Top, float Height, float Indent, float Width, bool StartGroup, bool ShowHeading, bool Divider);

internal struct VoiceSettingsLayout
{
    internal const float HeadingHeight = 53f;
    internal const float Indent = 32f;
    internal const float Gutter = 22f;
    private string? _section;
    private SettingKind _previous;
    internal float Height { get; private set; }

    internal SettingPosition Place(string? section, SettingKind kind, float height, float width)
    {
        bool start = section == null || section != _section || kind == SettingKind.Parent;
        bool heading = start && !string.IsNullOrEmpty(section) && kind != SettingKind.Parent;
        bool divider = !start && _previous != SettingKind.Parent;
        if (start && Height > 0f)
            Height += _previous == SettingKind.ActionHeading ? 12f : 34f;
        if (heading) Height += HeadingHeight;
        float indent = kind switch
        {
            SettingKind.Child or SettingKind.CompactChild => Indent,
            SettingKind.Grandchild => 2f * Indent,
            _ => 0f,
        };
        var position = new SettingPosition(Height, height, indent, width - indent, start, heading, divider);
        _section = section;
        _previous = kind;
        Height += height;
        return position;
    }
}
