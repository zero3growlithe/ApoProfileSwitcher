using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Threading;
using ApoProfileSwitcher.Models;

namespace ApoProfileSwitcher.Services;

/// <summary>
/// The engine: polls the default playback endpoint, decides which preset that device should use,
/// writes the preset into the Equalizer APO config and remembers what the user picked by hand.
/// </summary>
public sealed class AppController : IDisposable
{
    private readonly DispatcherTimer pollTimer = new DispatcherTimer();

    private AppSettings settings;
    private List<ProfileDefinition> profiles = new List<ProfileDefinition>();
    private ObservedState? observedState;
    private string activeProfileName = string.Empty;
    private string statusMessage = string.Empty;
    private string lastObservationSignature = string.Empty;
    private DateTime lastConfigWriteTime = DateTime.MinValue;
    private long lastConfigLength = -1;
    private bool disposed;

    public AppController(AppSettings initialSettings)
    {
        settings = initialSettings;
        pollTimer.Tick += OnPollTimerTick;
        ApplyPollInterval();
    }

    public event EventHandler? StateChanged;

    public AppSettings Settings
    {
        get { return settings; }
    }

    public IReadOnlyList<ProfileDefinition> Profiles
    {
        get { return profiles; }
    }

    public ObservedState? Observed
    {
        get { return observedState; }
    }

    public string ActiveProfileName
    {
        get { return activeProfileName; }
    }

    public string StatusMessage
    {
        get { return statusMessage; }
    }

    public void Start()
    {
        ReloadProfiles();
        pollTimer.Start();
        Poll();
    }

    public void ApplySettings(AppSettings updatedSettings)
    {
        settings = updatedSettings;
        ApplyPollInterval();
        ReloadProfiles();
        Poll();
    }

    /// <summary>Stores how many columns the profile picker uses and writes it to disk right away.</summary>
    public void UpdateProfileListColumns(int columnCount)
    {
        int requestedColumns = columnCount;
        if (requestedColumns < AppSettings.MinimumProfileListColumns)
        {
            requestedColumns = AppSettings.MinimumProfileListColumns;
        }
        if (requestedColumns > AppSettings.MaximumProfileListColumns)
        {
            requestedColumns = AppSettings.MaximumProfileListColumns;
        }
        if (settings.ProfileListColumns == requestedColumns)
        {
            return;
        }
        settings.ProfileListColumns = requestedColumns;
        if (!SettingsService.Save(settings, out string error) && !string.IsNullOrEmpty(error))
        {
            statusMessage = "the column setting could not be saved: " + error;
        }
        RaiseStateChanged();
    }

    public void ReloadProfiles()
    {
        profiles = ProfileService.LoadProfiles(settings.PresetFolderPath, out string? error);
        if (!string.IsNullOrEmpty(error))
        {
            statusMessage = error;
        }
        if (FindProfile(activeProfileName) == null)
        {
            activeProfileName = string.Empty;
        }
        lastConfigWriteTime = DateTime.MinValue;
        lastConfigLength = -1;
        RefreshActiveProfileFromDisk();
        RaiseStateChanged();
    }

    /// <summary>Manual switch: writes the profile, and remembers it for the current device when asked to.</summary>
    public bool SwitchToProfile(string profileName, out string message)
    {
        bool switched = SwitchToProfileInternal(profileName, true);
        message = statusMessage;
        RaiseStateChanged();
        return switched;
    }

    public ProfileDefinition? FindProfile(string profileName)
    {
        if (string.IsNullOrEmpty(profileName))
        {
            return null;
        }
        foreach (ProfileDefinition profile in profiles)
        {
            if (string.Equals(profile.Name, profileName, StringComparison.OrdinalIgnoreCase))
            {
                return profile;
            }
        }
        return null;
    }

    /// <summary>Where the active preset comes from, for the window hint under the profile name.</summary>
    public string DescribeActiveProfileSource()
    {
        if (observedState == null)
        {
            return string.Empty;
        }
        if (settings.SaveOverrideForDevice
            && settings.ProfileOverridesByContext.TryGetValue(observedState.ContextKey, out string overrideName)
            && !string.IsNullOrEmpty(overrideName))
        {
            return "your override for this device";
        }
        DeviceMapping? mapping = FindMappingForObservedDevice();
        if (mapping != null && mapping.Kind != DeviceMappingKind.None)
        {
            return "mapped to this device";
        }
        if (!string.IsNullOrEmpty(settings.FallbackProfileName))
        {
            return "fallback profile";
        }
        return string.Empty;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        pollTimer.Stop();
        pollTimer.Tick -= OnPollTimerTick;
    }

    // ── Polling ──

    private void OnPollTimerTick(object? sender, EventArgs eventArguments)
    {
        Poll();
    }

    private void ApplyPollInterval()
    {
        int milliseconds = settings.DevicePollMilliseconds;
        if (milliseconds < 250)
        {
            milliseconds = 1500;
        }
        pollTimer.Interval = TimeSpan.FromMilliseconds(milliseconds);
    }

    private void Poll()
    {
        if (disposed)
        {
            return;
        }

        RefreshActiveProfileFromDisk();

        AudioDeviceInfo? device = AudioDeviceService.GetDefaultOutputDevice();
        DeviceMapping? mapping = device == null ? null : settings.FindMapping(device.DeviceId, device.FriendlyName);
        JackEvaluation jackEvaluation = JackStateEvaluator.Evaluate(device, settings.JackDetection);

        bool isSharedJackDevice = mapping != null && mapping.Kind == DeviceMappingKind.SharedSpeakersHeadphones;
        bool isHeadphoneEndpoint = mapping != null && mapping.Kind == DeviceMappingKind.HeadphonesEndpoint;

        bool headphonesConnected = false;
        if (isHeadphoneEndpoint)
        {
            headphonesConnected = true;
        }
        else if (isSharedJackDevice)
        {
            headphonesConnected = jackEvaluation.IsHeadphones;
        }

        string contextKey = BuildContextKey(device, isSharedJackDevice, headphonesConnected);
        string observationSignature = contextKey
            + "#" + (device == null ? string.Empty : device.FriendlyName)
            + "#" + (device == null ? -1 : device.FormFactor)
            + "#" + jackEvaluation.Reason;

        ObservedState? previousState = observedState;
        ObservedState currentState = new ObservedState();
        currentState.Device = device;
        currentState.HeadphonesConnected = headphonesConnected;
        currentState.ContextKey = contextKey;
        currentState.JackReason = jackEvaluation.Reason;
        observedState = currentState;

        bool contextChanged = previousState == null
            || !string.Equals(previousState.ContextKey, contextKey, StringComparison.Ordinal);
        bool visibleChange = !string.Equals(lastObservationSignature, observationSignature, StringComparison.Ordinal);
        lastObservationSignature = observationSignature;

        if (contextChanged && settings.AutoSwitchEnabled)
        {
            AutoSwitchForCurrentContext();
        }
        else if (contextChanged)
        {
            statusMessage = "Device changed, automatic switching is turned off.";
            visibleChange = true;
        }

        if (visibleChange)
        {
            RaiseStateChanged();
        }
    }

    private void AutoSwitchForCurrentContext()
    {
        string desiredProfileName = ResolveProfileForCurrentContext();
        if (string.IsNullOrEmpty(desiredProfileName))
        {
            statusMessage = "No profile is mapped to " + (observedState == null ? "this device" : observedState.DeviceDisplayName) + ".";
            LogService.Info("no profile mapped for context " + (observedState == null ? "none" : observedState.ContextKey));
            return;
        }

        string? profileOnDisk = ProfileService.DetermineActiveProfile(settings.EqualizerApoConfigPath, profiles);
        if (!string.IsNullOrEmpty(profileOnDisk)
            && string.Equals(profileOnDisk, desiredProfileName, StringComparison.OrdinalIgnoreCase))
        {
            activeProfileName = profileOnDisk;
            statusMessage = "Using " + profileOnDisk + " for " + (observedState == null ? "this device" : observedState.DeviceDisplayName) + ".";
            return;
        }

        SwitchToProfileInternal(desiredProfileName, false);
    }

    private bool SwitchToProfileInternal(string profileName, bool manual)
    {
        ProfileDefinition? profile = FindProfile(profileName);
        if (profile == null)
        {
            statusMessage = "Profile not found: " + profileName;
            return false;
        }

        if (!File.Exists(profile.FilePath))
        {
            statusMessage = "Preset file is gone: " + profile.FilePath;
            return false;
        }

        bool applied = ProfileService.ApplyProfile(profile, settings.EqualizerApoConfigPath, SettingsService.BackupsFolder, out string error);
        if (!applied)
        {
            statusMessage = "Could not write the Equalizer APO config: " + error;
            return false;
        }

        activeProfileName = profile.Name;
        UpdateConfigStamp();
        statusMessage = (manual ? "Switched to " : "Auto-switched to ") + profile.Name;
        LogService.Info("applied '" + profile.Name + "' (manual=" + manual + ") because "
            + (observedState == null ? "unknown context" : observedState.ContextKey));

        if (manual && settings.SaveOverrideForDevice && observedState != null)
        {
            settings.ProfileOverridesByContext[observedState.ContextKey] = profile.Name;
            bool saved = SettingsService.Save(settings, out string saveError);
            statusMessage = statusMessage + " · remembered for " + observedState.DeviceDisplayName;
            if (!saved)
            {
                statusMessage = statusMessage + " (settings not saved: " + saveError + ")";
            }
        }

        return true;
    }

    private string ResolveProfileForCurrentContext()
    {
        if (observedState == null)
        {
            return string.Empty;
        }

        // 1. a manual override the user asked to remember, for this device (and jack state)
        if (settings.SaveOverrideForDevice
            && settings.ProfileOverridesByContext.TryGetValue(observedState.ContextKey, out string overrideName)
            && !string.IsNullOrEmpty(overrideName)
            && FindProfile(overrideName) != null)
        {
            return overrideName;
        }

        // 2. the mapping configured in the settings window
        DeviceMapping? mapping = FindMappingForObservedDevice();
        if (mapping != null)
        {
            if (mapping.Kind == DeviceMappingKind.SingleProfile || mapping.Kind == DeviceMappingKind.HeadphonesEndpoint)
            {
                if (!string.IsNullOrEmpty(mapping.ProfileName))
                {
                    return mapping.ProfileName;
                }
            }
            if (mapping.Kind == DeviceMappingKind.SharedSpeakersHeadphones)
            {
                string jackChoice = observedState.HeadphonesConnected ? mapping.HeadphoneProfileName : mapping.SpeakerProfileName;
                if (!string.IsNullOrEmpty(jackChoice))
                {
                    return jackChoice;
                }
                if (!string.IsNullOrEmpty(mapping.ProfileName))
                {
                    return mapping.ProfileName;
                }
            }
        }

        // 3. the fallback profile
        if (!string.IsNullOrEmpty(settings.FallbackProfileName))
        {
            return settings.FallbackProfileName;
        }

        return string.Empty;
    }

    private DeviceMapping? FindMappingForObservedDevice()
    {
        if (observedState == null || observedState.Device == null)
        {
            return null;
        }
        return settings.FindMapping(observedState.Device.DeviceId, observedState.Device.FriendlyName);
    }

    private static string BuildContextKey(AudioDeviceInfo? device, bool isSharedJackDevice, bool headphonesConnected)
    {
        string deviceKey = device == null ? "none" : device.DeviceId;
        if (isSharedJackDevice)
        {
            return deviceKey + (headphonesConnected ? "|headphones" : "|speakers");
        }
        return deviceKey + "|single";
    }

    private void RefreshActiveProfileFromDisk()
    {
        try
        {
            FileInfo configInfo = new FileInfo(settings.EqualizerApoConfigPath);
            if (!configInfo.Exists)
            {
                if (lastConfigLength != -2)
                {
                    lastConfigLength = -2;
                    lastConfigWriteTime = DateTime.MinValue;
                    string previousMissing = activeProfileName;
                    activeProfileName = string.Empty;
                    if (!string.Equals(previousMissing, activeProfileName, StringComparison.Ordinal))
                    {
                        RaiseStateChanged();
                    }
                }
                return;
            }

            if (configInfo.LastWriteTimeUtc == lastConfigWriteTime && configInfo.Length == lastConfigLength)
            {
                return;
            }

            lastConfigWriteTime = configInfo.LastWriteTimeUtc;
            lastConfigLength = configInfo.Length;

            string? detectedProfileName = ProfileService.DetermineActiveProfile(settings.EqualizerApoConfigPath, profiles);
            string previousProfileName = activeProfileName;
            activeProfileName = detectedProfileName ?? string.Empty;
            if (!string.Equals(previousProfileName, activeProfileName, StringComparison.Ordinal))
            {
                RaiseStateChanged();
            }
        }
        catch (Exception)
        {
            // a locked config file is retried on the next tick
        }
    }

    private void UpdateConfigStamp()
    {
        try
        {
            FileInfo configInfo = new FileInfo(settings.EqualizerApoConfigPath);
            if (configInfo.Exists)
            {
                lastConfigWriteTime = configInfo.LastWriteTimeUtc;
                lastConfigLength = configInfo.Length;
            }
        }
        catch (Exception)
        {
            lastConfigWriteTime = DateTime.MinValue;
            lastConfigLength = -1;
        }
    }

    private void RaiseStateChanged()
    {
        EventHandler? handler = StateChanged;
        if (handler != null)
        {
            handler(this, EventArgs.Empty);
        }
    }
}
