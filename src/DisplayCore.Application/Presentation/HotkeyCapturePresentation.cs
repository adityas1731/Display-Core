namespace DisplayCore.Application.Presentation;

public static class HotkeyCapturePresentation
{
    public const string IdleStyle = "DisplayCoreHotkeyCaptureButtonStyle";
    public const string ArmedStyle = "DisplayCoreHotkeyCaptureArmedButtonStyle";

    public static string Style(bool armed) => armed ? ArmedStyle : IdleStyle;
}
