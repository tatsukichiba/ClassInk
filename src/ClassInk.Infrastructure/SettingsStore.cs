using System.Text.Json;
using ClassInk.Core;

namespace ClassInk.Infrastructure;

public static class SettingsStore
{
    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClassInk");
    public static string RecoveryPath => Path.Combine(DataDirectory, "recovery.classink");
    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public static async Task<ApplicationSettings> LoadAsync()
    {
        if (!File.Exists(SettingsPath)) return new();
        await using var stream = File.OpenRead(SettingsPath);
        var settings = await JsonSerializer.DeserializeAsync<ApplicationSettings>(stream, ModelJson.Options) ?? throw new InvalidDataException("設定が空です。");
        if (settings.Hotkeys is not { Length: 4 } || settings.Hotkeys.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("ショートカット設定が不正です。");
        return settings;
    }
    public static Task SaveAsync(ApplicationSettings settings) => AtomicFile.WriteAsync(SettingsPath, stream => JsonSerializer.SerializeAsync(stream, settings, ModelJson.Options));
}
