using System.Text.Json;
using LanUsb.Shared;

namespace LanUsb.Client.Linux;

public sealed class LinuxClientSettings
{
    public List<string> ManualServers { get; set; } = new();
    public HashSet<string> AutoConnectKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static string SettingsPath
    {
        get
        {
            var configRoot = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(configRoot))
                configRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(configRoot, "lanusb", "client-settings.json");
        }
    }

    public static string MakeAutoKey(string serverHostOrIp, string vidPid) =>
        $"{serverHostOrIp}|{vidPid}".ToLowerInvariant();

    public static LinuxClientSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<LinuxClientSettings>(json, NetworkHelper.JsonOptions) ?? new LinuxClientSettings();
            }
        }
        catch
        {
        }
        return new LinuxClientSettings();
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
        }
    }
}
