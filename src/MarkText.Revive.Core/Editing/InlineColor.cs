using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Editing;

/// <summary>Text and background color of a <c>span</c>, as style sheet colors.</summary>
public readonly record struct InlineColor(string? Text, string? Background)
{
    public bool IsEmpty => Text is null && Background is null;

    /// <summary>What a tag says about colors, whatever else it carries.</summary>
    public static InlineColor Of(HtmlTag tag) => Read(tag, out _);

    /// <summary>The colors of a span that has no other purpose, so that it may be rewritten or removed.</summary>
    public static InlineColor? OfPlainSpan(HtmlTag tag) =>
        tag is { Name: "span", IsClosing: false, Attributes: [{ Key: "style" }] } && Read(tag, out bool hasOther) is { IsEmpty: false } color && !hasOther ? color : null;

    private static InlineColor Read(HtmlTag tag, out bool hasOther)
    {
        hasOther = false;
        string? text = tag["color"], background = null;
        foreach (var declaration in (tag["style"] ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = declaration.IndexOf(':');
            string name = colon < 0 ? "" : declaration[..colon].TrimEnd().ToLowerInvariant(), value = declaration[(colon + 1)..].Trim();
            if (name == "color") text = value;
            else if (name is "background-color" or "background") background = value;
            else hasOther = true;
        }
        return new InlineColor(text, background);
    }

    public string ToTag() => (Text, Background) switch
    {
        (null, null) => "",
        (_, null) => $"<span style=\"color:{Text}\">",
        (null, _) => $"<span style=\"background-color:{Background}\">",
        _ => $"<span style=\"color:{Text};background-color:{Background}\">",
    };

    /// <summary>Both colors in one string, as a run of text carries them.</summary>
    public string? Pack() => IsEmpty ? null : Background is null ? Text : $"{Text}|{Background}";

    public static InlineColor Unpack(string? packed)
    {
        if (packed is null) return default;
        int bar = packed.IndexOf('|');
        return bar < 0 ? new InlineColor(packed, null) : new InlineColor(bar == 0 ? null : packed[..bar], packed[(bar + 1)..]);
    }

    /// <summary>These colors, completed by those of the text around.</summary>
    public string? PackOver(string? outer)
    {
        if (IsEmpty) return outer;
        var under = Unpack(outer);
        return new InlineColor(Text ?? under.Text, Background ?? under.Background).Pack();
    }
}
