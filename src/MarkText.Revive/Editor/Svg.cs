namespace MarkText.Revive.Editor;

internal static class Svg
{
    public static bool LooksLikeSvg(byte[] bytes) => false;
    public static (Drawing, Size) Render(string svg) => throw new NotSupportedException();
}
