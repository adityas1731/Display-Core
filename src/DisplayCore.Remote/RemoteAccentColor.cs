namespace DisplayCore.Remote;

public static class RemoteAccentColor
{
    public const string Default = "#007A55";

    // Only opaque RGB values may cross into the browser's CSS palette.
    public static string Normalize(string? color) => color is { Length: 7 }
        && color[0] == '#' && color[1..].All(Uri.IsHexDigit)
        ? color.ToUpperInvariant() : Default;
}
