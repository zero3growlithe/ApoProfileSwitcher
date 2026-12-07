using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using ApoProfileSwitcher.Models;

namespace ApoProfileSwitcher.Services;

/// <summary>
/// Owns the location of everything the application keeps on disk, and the settings.json file itself.
/// A portable.flag next to the executable switches the storage folder to the executable folder.
/// </summary>
public static class SettingsService
{
    private const string PortableMarkerFileName = "portable.flag";
    private const string SettingsFileName = "settings.json";

    private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
    {
        WriteIndented = true,
    };

    private static readonly string storageFolderPath = ResolveStorageFolder();

    public static bool IsPortable
    {
        get { return File.Exists(Path.Combine(AppContext.BaseDirectory, PortableMarkerFileName)); }
    }

    public static string StorageFolderPath
    {
        get { return storageFolderPath; }
    }

    public static string SettingsFilePath
    {
        get { return Path.Combine(storageFolderPath, SettingsFileName); }
    }

    public static string DefaultPresetFolder
    {
        get { return Path.Combine(storageFolderPath, "Presets"); }
    }

    public static string BackupsFolder
    {
        get { return Path.Combine(storageFolderPath, "Backups"); }
    }

    public static AppSettings Load(out string? notice)
    {
        notice = null;
        AppSettings? settings = null;
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                settings = JsonSerializer.Deserialize<AppSettings>(json);
            }
        }
        catch (Exception exception)
        {
            notice = "Could not read " + SettingsFileName + " (" + exception.Message + "), starting from defaults.";
        }

        if (settings == null)
        {
            settings = new AppSettings();
            settings.IsConfigured = false;
            if (notice == null)
            {
                notice = "Started with a fresh configuration.";
            }
        }

        Normalize(settings);
        return settings;
    }

    public static bool Save(AppSettings settings, out string error)
    {
        error = string.Empty;
        try
        {
            Directory.CreateDirectory(storageFolderPath);
            string json = JsonSerializer.Serialize(settings, SerializerOptions);
            File.WriteAllText(SettingsFilePath, json);
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
    }

    public static AppSettings Clone(AppSettings source)
    {
        try
        {
            string json = JsonSerializer.Serialize(source);
            AppSettings? clone = JsonSerializer.Deserialize<AppSettings>(json);
            if (clone != null)
            {
                return clone;
            }
        }
        catch (Exception exception)
        {
            LogService.Error("settings could not be cloned", exception);
        }
        return new AppSettings();
    }

    public static void EnsureFolders(AppSettings settings)
    {
        TryCreateDirectory(storageFolderPath);
        TryCreateDirectory(BackupsFolder);
        TryCreateDirectory(settings.PresetFolderPath);

        try
        {
            bool isDefaultFolder = string.Equals(
                Path.GetFullPath(settings.PresetFolderPath).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(DefaultPresetFolder).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
            if (isDefaultFolder && Directory.GetFiles(settings.PresetFolderPath, "*.txt").Length == 0)
            {
                SeedPresets(settings.PresetFolderPath);
            }
        }
        catch (Exception)
        {
            // an unreadable preset folder is reported by the profile loader instead
        }
    }

    private static void Normalize(AppSettings settings)
    {
        if (settings.ShowWindowHotkey == null)
        {
            settings.ShowWindowHotkey = new HotkeyDefinition();
        }
        if (settings.DeviceMappings == null)
        {
            settings.DeviceMappings = new List<DeviceMapping>();
        }
        if (settings.JackDetection == null)
        {
            settings.JackDetection = new JackDetectionSettings();
        }
        if (settings.JackDetection.HeadphoneNameKeywords == null)
        {
            settings.JackDetection.HeadphoneNameKeywords = new List<string>();
        }
        if (settings.JackDetection.HeadphoneNameKeywords.Count == 0)
        {
            settings.JackDetection.HeadphoneNameKeywords.Add("headphone");
            settings.JackDetection.HeadphoneNameKeywords.Add("headset");
            settings.JackDetection.HeadphoneNameKeywords.Add("słuchawki");
        }
        if (settings.ProfileOverridesByContext == null)
        {
            settings.ProfileOverridesByContext = new Dictionary<string, string>();
        }
        if (string.IsNullOrWhiteSpace(settings.EqualizerApoConfigPath))
        {
            settings.EqualizerApoConfigPath = AppSettings.DefaultConfigPath;
        }
        if (string.IsNullOrWhiteSpace(settings.PresetFolderPath))
        {
            settings.PresetFolderPath = DefaultPresetFolder;
        }
        if (settings.DevicePollMilliseconds < 250)
        {
            settings.DevicePollMilliseconds = 1500;
        }
        if (settings.ProfileListColumns < AppSettings.MinimumProfileListColumns
            || settings.ProfileListColumns > AppSettings.MaximumProfileListColumns)
        {
            settings.ProfileListColumns = AppSettings.MinimumProfileListColumns;
        }
    }

    private static string ResolveStorageFolder()
    {
        string portableMarkerPath = Path.Combine(AppContext.BaseDirectory, PortableMarkerFileName);
        if (File.Exists(portableMarkerPath))
        {
            return AppContext.BaseDirectory;
        }
        string applicationData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(applicationData, "ApoProfileSwitcher");
    }

    private static void TryCreateDirectory(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && !Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }
        }
        catch (Exception)
        {
            // the caller surfaces write failures through the status line
        }
    }

    private static void SeedPresets(string folderPath)
    {
        WriteSeed(folderPath, "01 Flat.txt", "# Flat reference\r\nPreamp: 0 dB\r\n");
        WriteSeed(folderPath, "02 Bass boost.txt",
            "# Bass boost\r\nPreamp: -6 dB\r\nFilter 1: ON PK Fc 45 Hz Gain 6 dB Q 0.7\r\nFilter 2: ON PK Fc 110 Hz Gain 4 dB Q 0.9\r\n");
        WriteSeed(folderPath, "03 Vocal clarity.txt",
            "# Vocal clarity\r\nPreamp: -3 dB\r\nFilter 1: ON PK Fc 2200 Hz Gain 3 dB Q 1.2\r\nFilter 2: ON HSC Fc 7500 Hz Gain 2 dB Q 0.7\r\n");
    }

    private static void WriteSeed(string folderPath, string fileName, string content)
    {
        try
        {
            File.WriteAllText(Path.Combine(folderPath, fileName), content);
        }
        catch (Exception)
        {
            // seeding is best effort
        }
    }
}
