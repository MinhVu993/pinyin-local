using System.Text.Json;
using System.Text.Json.Serialization;
using PinyinIme.Core.Models;

namespace PinyinIme.Core.Services;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsFilePath;

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PinyinIme",
        "settings.json");

    public SettingsStore(string settingsFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsFilePath);
        _settingsFilePath = settingsFilePath;
    }

    public (UserSettings Settings, bool RecoveredFromCorruption, string? BackupFilePath) Load()
    {
        if (!File.Exists(_settingsFilePath))
        {
            return (new UserSettings(), false, null);
        }

        try
        {
            var json = File.ReadAllText(_settingsFilePath);
            var settings = JsonSerializer.Deserialize<UserSettings>(json, SerializerOptions);
            if (settings is null)
            {
                return RecoverFromCorruption();
            }

            if (!HasJsonProperty(json, nameof(UserSettings.SkinId)))
            {
                settings.SkinId = settings.Theme switch
                {
                    ThemePreference.Light => SkinCatalog.FluentLightId,
                    ThemePreference.Dark => SkinCatalog.FluentDarkId,
                    _ => SkinCatalog.SystemSkinId
                };
            }

            Sanitize(settings);
            return (settings, false, null);
        }
        catch (JsonException)
        {
            return RecoverFromCorruption();
        }
    }

    public void Save(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var copy = settings.Clone();
        Sanitize(copy);

        var directory = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(copy, SerializerOptions);
        var tempPath = $"{_settingsFilePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsFilePath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup of temp file.
                }
            }

            throw;
        }
    }

    private (UserSettings Settings, bool RecoveredFromCorruption, string? BackupFilePath) RecoverFromCorruption()
    {
        var backupPath = CreateUniqueBackupPath(_settingsFilePath);
        if (File.Exists(_settingsFilePath))
        {
            File.Move(_settingsFilePath, backupPath);
        }

        var fresh = new UserSettings();
        Save(fresh);
        return (fresh, true, backupPath);
    }

    private static string CreateUniqueBackupPath(string originalPath)
    {
        var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var baseBackup = $"{originalPath}.bak.{timestamp}";
        if (!File.Exists(baseBackup))
        {
            return baseBackup;
        }

        for (var i = 1; i < 10_000; i++)
        {
            var candidate = $"{baseBackup}.{i}";
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return $"{baseBackup}.{Guid.NewGuid():N}";
    }

    private static void Sanitize(UserSettings settings)
    {
        settings.Clamp();

        if (!Enum.IsDefined(settings.ScriptMode))
        {
            settings.ScriptMode = ChineseScriptMode.Simplified;
        }

        if (!Enum.IsDefined(settings.DisplayMode))
        {
            settings.DisplayMode = CandidateDisplayMode.Learning;
        }

        if (!Enum.IsDefined(settings.Theme))
        {
            settings.Theme = ThemePreference.System;
        }

        if (!Enum.IsDefined(settings.UiLanguage))
        {
            settings.UiLanguage = UiLanguage.Vietnamese;
        }

        if (!Enum.IsDefined(settings.HoverTranslateModifier))
        {
            settings.HoverTranslateModifier = HoverTranslateModifier.Alt;
        }

        if (settings.ManualAnchorX.HasValue && !double.IsFinite(settings.ManualAnchorX.Value))
        {
            settings.ManualAnchorX = null;
        }

        if (settings.ManualAnchorY.HasValue && !double.IsFinite(settings.ManualAnchorY.Value))
        {
            settings.ManualAnchorY = null;
        }
    }

    private static bool HasJsonProperty(string json, string propertyName)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
