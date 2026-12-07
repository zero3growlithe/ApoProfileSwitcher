using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace ApoProfileSwitcher.Models;

public enum DeviceMappingKind
{
    None = 0,
    SingleProfile = 1,
    SharedSpeakersHeadphones = 2,
    HeadphonesEndpoint = 3,
}

public sealed class HotkeyDefinition
{
    public ModifierKeys Modifiers { get; set; } = ModifierKeys.Control | ModifierKeys.Alt;

    public Key Key { get; set; } = Key.O;

    [JsonIgnore]
    public bool IsEmpty
    {
        get { return Key == Key.None; }
    }

    [JsonIgnore]
    public bool HasModifier
    {
        get
        {
            return (Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows)) != ModifierKeys.None;
        }
    }

    public string Describe()
    {
        if (IsEmpty)
        {
            return "not set";
        }
        List<string> parts = new List<string>();
        if ((Modifiers & ModifierKeys.Control) != ModifierKeys.None)
        {
            parts.Add("Ctrl");
        }
        if ((Modifiers & ModifierKeys.Alt) != ModifierKeys.None)
        {
            parts.Add("Alt");
        }
        if ((Modifiers & ModifierKeys.Shift) != ModifierKeys.None)
        {
            parts.Add("Shift");
        }
        if ((Modifiers & ModifierKeys.Windows) != ModifierKeys.None)
        {
            parts.Add("Win");
        }
        parts.Add(DescribeKey(Key));
        return string.Join("+", parts);
    }

    private static string DescribeKey(Key key)
    {
        int numericKey = (int)key;
        if (numericKey >= (int)Key.D0 && numericKey <= (int)Key.D9)
        {
            return (numericKey - (int)Key.D0).ToString();
        }
        if (numericKey >= (int)Key.NumPad0 && numericKey <= (int)Key.NumPad9)
        {
            return "Num" + (numericKey - (int)Key.NumPad0);
        }
        return key.ToString();
    }

    public HotkeyDefinition Copy()
    {
        HotkeyDefinition copy = new HotkeyDefinition();
        copy.Modifiers = Modifiers;
        copy.Key = Key;
        return copy;
    }
}

public sealed class DeviceMapping
{
    public string DeviceId { get; set; } = string.Empty;

    public string DeviceName { get; set; } = string.Empty;

    public DeviceMappingKind Kind { get; set; } = DeviceMappingKind.None;

    public string ProfileName { get; set; } = string.Empty;

    public string SpeakerProfileName { get; set; } = string.Empty;

    public string HeadphoneProfileName { get; set; } = string.Empty;

    public bool Matches(string deviceId, string deviceName)
    {
        if (!string.IsNullOrEmpty(DeviceId) && string.Equals(DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (!string.IsNullOrEmpty(DeviceId))
        {
            return false;
        }
        return !string.IsNullOrEmpty(DeviceName) && string.Equals(DeviceName, deviceName, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class JackDetectionSettings
{
    public bool Enabled { get; set; } = true;

    public List<string> HeadphoneNameKeywords { get; set; } = new List<string> { "headphone", "headset", "sluchawki", "słuchawki" };

    public bool UseFormFactor { get; set; } = true;

    public bool UseJackSubTypePresence { get; set; } = false;
}

public sealed class AppSettings
{
    public const string DefaultConfigPath = @"C:\Program Files\EqualizerAPO\config\config.txt";

    public const int MinimumProfileListColumns = 1;

    public const int MaximumProfileListColumns = 2;

    public string EqualizerApoConfigPath { get; set; } = DefaultConfigPath;

    public string PresetFolderPath { get; set; } = string.Empty;

    /// <summary>False until the first-run wizard has been answered once.</summary>
    public bool IsConfigured { get; set; } = false;

    public HotkeyDefinition ShowWindowHotkey { get; set; } = new HotkeyDefinition();

    public bool HideWhenDeactivated { get; set; } = true;

    public bool AutoSwitchEnabled { get; set; } = true;

    public bool SaveOverrideForDevice { get; set; } = true;

    public bool KeepTrayIcon { get; set; } = true;

    public bool StartWithWindows { get; set; } = false;

    public bool StartHiddenToTray { get; set; } = true;

    public int DevicePollMilliseconds { get; set; } = 1500;

    /// <summary>How many columns the profile picker shows: 1 or 2.</summary>
    public int ProfileListColumns { get; set; } = MinimumProfileListColumns;

    public string FallbackProfileName { get; set; } = string.Empty;

    public List<DeviceMapping> DeviceMappings { get; set; } = new List<DeviceMapping>();

    public JackDetectionSettings JackDetection { get; set; } = new JackDetectionSettings();

    public Dictionary<string, string> ProfileOverridesByContext { get; set; } = new Dictionary<string, string>();

    public DeviceMapping? FindMapping(string deviceId, string deviceName)
    {
        foreach (DeviceMapping mapping in DeviceMappings)
        {
            if (mapping.Matches(deviceId, deviceName))
            {
                return mapping;
            }
        }
        return null;
    }

    public DeviceMapping EnsureMapping(string deviceId, string deviceName)
    {
        DeviceMapping? existing = FindMapping(deviceId, deviceName);
        if (existing != null)
        {
            return existing;
        }
        DeviceMapping created = new DeviceMapping();
        created.DeviceId = deviceId;
        created.DeviceName = deviceName;
        DeviceMappings.Add(created);
        return created;
    }
}
