namespace DisplayCore.Platform.Windows.Diagnostics;

public static class DisplayCoreLogPaths
{
    public static string DefaultDirectory => Resolve(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static string Resolve(string localApplicationData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localApplicationData);
        return Path.Combine(Path.GetFullPath(localApplicationData), "DisplayCore", "logs");
    }
}
