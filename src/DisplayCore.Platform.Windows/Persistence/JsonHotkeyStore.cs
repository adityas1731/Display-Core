using System.Text.Json;
using DisplayCore.Application.Hotkeys;

namespace DisplayCore.Platform.Windows.Persistence;

public sealed class JsonHotkeyStore(string filePath) : IHotkeyStore
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "hotkeys.json");
    private const int MaxBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private sealed record Document(int SchemaVersion, ProfileHotkeyBinding[] Bindings);

    public async Task<IReadOnlyList<ProfileHotkeyBinding>> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var path = Path.GetFullPath(filePath);
            if (!File.Exists(path)) return [];
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes) throw new HotkeyConfigurationException("Hotkey configuration exceeds the size limit.");
            var document = await JsonSerializer.DeserializeAsync<Document>(stream, Options, cancellationToken);
            if (document is null || document.SchemaVersion is not (1 or 2))
                throw new HotkeyConfigurationException("Unsupported hotkey configuration schema.");
            Validate(document.Bindings);
            return Array.AsReadOnly(document.Bindings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new HotkeyConfigurationException("Could not read the hotkey configuration.", exception);
        }
    }

    public async Task SaveAsync(IReadOnlyList<ProfileHotkeyBinding> bindings,
        CancellationToken cancellationToken = default)
    {
        Validate(bindings);
        var path = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(path)!;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(2, bindings.ToArray()), Options);
            if (bytes.Length > MaxBytes) throw new HotkeyConfigurationException("Hotkey configuration exceeds the size limit.");
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
            else File.Move(temporary, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new HotkeyConfigurationException("Could not save the hotkey configuration.", exception);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void Validate(IReadOnlyList<ProfileHotkeyBinding>? bindings)
    {
        const HotkeyModifiers allowed = HotkeyModifiers.Alt | HotkeyModifiers.Control
            | HotkeyModifiers.Shift | HotkeyModifiers.Windows;
        if (bindings is null || bindings.Count > 256
            || bindings.Any(binding => binding is null || binding.Id == Guid.Empty || !Enum.IsDefined(binding.Action)
                || (binding.Action == HotkeyAction.ApplyProfile && binding.ProfileId == Guid.Empty)
                || binding.Modifiers == HotkeyModifiers.None || (binding.Modifiers & ~allowed) != 0
                || binding.VirtualKey is 0 or > 0xfe)
            || bindings.Select(binding => binding.Id).Distinct().Count() != bindings.Count
            || bindings.Select(binding => (binding.Modifiers, binding.VirtualKey)).Distinct().Count() != bindings.Count)
            throw new HotkeyConfigurationException("Hotkey configuration is invalid; original preserved.");
    }
}
