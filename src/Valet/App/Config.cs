using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Valet.App;

internal sealed class Config
{
    public string KodiPath { get; set; } = "auto";
    public string SteamPath { get; set; } = "auto";
    public bool LaunchOnStartup { get; set; } = true;
    public int BootDelaySec { get; set; } = 4;
    public int WakeDelaySec { get; set; } = 4;
    /// <summary>How long to keep retrying a foreground steal before giving up.</summary>
    public int FocusRetrySec { get; set; } = 10;
    /// <summary>How long to wait for Kodi's window to appear after launch, before focusing.</summary>
    public int KodiWindowWaitSec { get; set; } = 20;
    /// <summary>Minimize the desktop Steam client when returning to MEDIA.</summary>
    public bool MinimizeSteamOnGameExit { get; set; } = true;
    /// <summary>
    /// Seconds the lifecycle must see "no game and no Big Picture" before relaunching Kodi, so the
    /// Big Picture window briefly vanishing between games doesn't bounce back to Kodi. Clamped 3–10.
    /// </summary>
    public int GamingExitGraceSec { get; set; } = 3;

    public int HttpPort { get; set; } = 5009;
    public string AuthToken { get; set; } = "";
    public string AllowedCidr { get; set; } = "192.168.69.0/24";
    /// <summary>auto = download + install unattended | notify = toast only | disabled = never check.</summary>
    public string AutoUpdateMode { get; set; } = "auto";
    /// <summary>Hours between background update checks. First check runs shortly after startup.</summary>
    public int AutoUpdateIntervalHours { get; set; } = 24;
    public string AutoUpdateChannel { get; set; } = "stable"; // stable | beta

    /// <summary>
    /// Superseded by <see cref="AutoUpdateMode"/>; retained so an existing config that opted out
    /// still migrates to "disabled" rather than silently gaining unattended installs.
    /// </summary>
    public bool AutoUpdateCheckOnStartup { get; set; } = true;

    public bool OsdEnabled { get; set; } = true;
    public string OsdPosition { get; set; } = "bottom-right"; // top-center | bottom-center | top-right | bottom-right
    public int OsdTimeoutMs { get; set; } = 2000;
    public double OsdScale { get; set; } = 1.0;

    public string KodiHttpUsername { get; set; } = "kodi"; // Kodi default
    public string KodiHttpPassword { get; set; } = "";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string ConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Valet");

    public static string ConfigPath => Path.Combine(ConfigDir, "config.json");

    public static Config Load()
    {
        Directory.CreateDirectory(ConfigDir);

        if (!File.Exists(ConfigPath))
        {
            var fresh = new Config { AuthToken = GenerateToken() };
            fresh.Save();
            return fresh;
        }

        var json = File.ReadAllText(ConfigPath);
        var cfg = JsonSerializer.Deserialize<Config>(json, JsonOpts) ?? new Config();
        var dirty = false;

        if (string.IsNullOrWhiteSpace(cfg.AuthToken))
        {
            cfg.AuthToken = GenerateToken();
            dirty = true;
        }

        if (MigrateAutoUpdateMode(json, cfg)) dirty = true;

        if (dirty) cfg.Save();
        return cfg;
    }

    public void Save()
    {
        Directory.CreateDirectory(ConfigDir);
        var json = JsonSerializer.Serialize(this, JsonOpts);
        File.WriteAllText(ConfigPath, json);
    }

    /// <summary>
    /// Carries a pre-0.1.8 config forward. Only acts when the file predates
    /// <see cref="AutoUpdateMode"/> — an explicit opt-out of startup checks becomes "disabled",
    /// so upgrading never turns unattended installs on for someone who had them off.
    /// </summary>
    private static bool MigrateAutoUpdateMode(string rawJson, Config cfg)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (doc.RootElement.TryGetProperty("autoUpdateMode", out _)) return false; // already migrated

            if (doc.RootElement.TryGetProperty("autoUpdateCheckOnStartup", out var legacy) &&
                legacy.ValueKind == JsonValueKind.False)
            {
                cfg.AutoUpdateMode = "disabled";
                return true;
            }

            // Present-and-true, or absent: the new default ("auto") already applies. Persist it so
            // the key shows up in the file and stops being inferred.
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string GenerateToken()
    {
        Span<byte> buf = stackalloc byte[32];
        RandomNumberGenerator.Fill(buf);
        return Convert.ToHexString(buf).ToLowerInvariant();
    }
}
