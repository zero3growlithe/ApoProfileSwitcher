using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ApoProfileSwitcher.Models;
using ApoProfileSwitcher.Services;

namespace ApoProfileSwitcher;

public partial class SettingsWindow : Window
{
    private readonly AppController controller;
    private readonly DispatcherTimer diagnosticsTimer = new DispatcherTimer();

    private List<ProfileChoice> profileChoices = new List<ProfileChoice>();
    private List<AudioDeviceInfo> devices = new List<AudioDeviceInfo>();
    private AppSettings workingSettings = new AppSettings();
    private HotkeyDefinition pendingHotkey = new HotkeyDefinition();
    private AudioDeviceInfo? selectedDevice;
    private bool isCapturingHotkey;
    private bool isSyncing;

    public SettingsWindow(AppController appController)
    {
        controller = appController;
        InitializeComponent();

        try
        {
            workingSettings = CloneSettings(controller.Settings);
            PopulateStaticChoices();
            LoadControls();
            RefreshDevices();
            UpdateDiagnostics();
        }
        catch (Exception exception)
        {
            LogService.Error("the settings window could not load its state", exception);
            FooterStatusText.Text = "Could not load the settings: " + exception.Message;
        }

        diagnosticsTimer.Interval = TimeSpan.FromSeconds(1);
        diagnosticsTimer.Tick += OnDiagnosticsTick;
        diagnosticsTimer.Start();
    }

    public event EventHandler<AppSettings>? SettingsApplied;

    // ── Loading the settings into the controls ──

    private void PopulateStaticChoices()
    {
        List<MappingKindChoice> mappingKinds = new List<MappingKindChoice>();
        mappingKinds.Add(new MappingKindChoice { Kind = DeviceMappingKind.None, Display = "No profile for this device" });
        mappingKinds.Add(new MappingKindChoice { Kind = DeviceMappingKind.SingleProfile, Display = "Always use one profile" });
        mappingKinds.Add(new MappingKindChoice { Kind = DeviceMappingKind.SharedSpeakersHeadphones, Display = "Speakers and headphone jack on one device (detect the jack)" });
        mappingKinds.Add(new MappingKindChoice { Kind = DeviceMappingKind.HeadphonesEndpoint, Display = "This device IS the headphone endpoint" });
        MappingKindBox.ItemsSource = mappingKinds;

        List<IntervalChoice> intervals = new List<IntervalChoice>();
        intervals.Add(new IntervalChoice { Milliseconds = 500, Display = "every 0.5 s" });
        intervals.Add(new IntervalChoice { Milliseconds = 1000, Display = "every 1 s" });
        intervals.Add(new IntervalChoice { Milliseconds = 1500, Display = "every 1.5 s" });
        intervals.Add(new IntervalChoice { Milliseconds = 3000, Display = "every 3 s" });
        intervals.Add(new IntervalChoice { Milliseconds = 5000, Display = "every 5 s" });
        IntervalBox.ItemsSource = intervals;
    }

    private void LoadControls()
    {
        isSyncing = true;

        ConfigPathBox.Text = workingSettings.EqualizerApoConfigPath;
        PresetFolderBox.Text = workingSettings.PresetFolderPath;

        pendingHotkey = workingSettings.ShowWindowHotkey.Copy();
        HotkeyButton.Content = pendingHotkey.Describe();
        HotkeyHintText.Text = "Click, then press a combination. Esc cancels.";

        HideWhenDeactivatedCheck.IsChecked = workingSettings.HideWhenDeactivated;
        KeepTrayIconCheck.IsChecked = workingSettings.KeepTrayIcon;
        StartWithWindowsCheck.IsChecked = workingSettings.StartWithWindows;
        StartHiddenCheck.IsChecked = workingSettings.StartHiddenToTray;
        TwoColumnsCheck.IsChecked = workingSettings.ProfileListColumns >= AppSettings.MaximumProfileListColumns;

        AutoSwitchCheck.IsChecked = workingSettings.AutoSwitchEnabled;
        SaveOverrideCheck.IsChecked = workingSettings.SaveOverrideForDevice;

        JackEnabledCheck.IsChecked = workingSettings.JackDetection.Enabled;
        UseFormFactorCheck.IsChecked = workingSettings.JackDetection.UseFormFactor;
        UseJackSubTypeCheck.IsChecked = workingSettings.JackDetection.UseJackSubTypePresence;
        KeywordsBox.Text = string.Join(", ", workingSettings.JackDetection.HeadphoneNameKeywords);

        RefreshProfileChoices();
        SelectProfileChoice(FallbackProfileBox, workingSettings.FallbackProfileName);
        SelectInterval(workingSettings.DevicePollMilliseconds);
        SelectMappingKind(DeviceMappingKind.None);

        StorageText.Text = "Settings file: " + SettingsService.SettingsFilePath + (SettingsService.IsPortable ? "  (portable mode)" : string.Empty);
        StartupModeText.Text = "Autostart is currently: reading...";

        isSyncing = false;
    }

    private void RefreshProfileChoices()
    {
        bool previousSyncing = isSyncing;
        isSyncing = true;

        List<ProfileChoice> choices = new List<ProfileChoice>();
        choices.Add(new ProfileChoice { Name = string.Empty, Display = "(none)" });
        foreach (ProfileDefinition profile in controller.Profiles)
        {
            string display = string.IsNullOrEmpty(profile.HotkeyLabel) ? profile.Name : profile.HotkeyLabel + "   " + profile.Name;
            choices.Add(new ProfileChoice { Name = profile.Name, Display = display });
        }
        profileChoices = choices;

        FallbackProfileBox.ItemsSource = choices;
        DeviceProfileBox.ItemsSource = choices;
        SpeakerProfileBox.ItemsSource = choices;
        HeadphoneProfileBox.ItemsSource = choices;

        SelectProfileChoice(FallbackProfileBox, workingSettings.FallbackProfileName);
        isSyncing = previousSyncing;
    }

    // ── Devices ──

    private void RefreshDevices()
    {
        devices = AudioDeviceService.EnumerateOutputDevices();
        LogService.Info("settings: enumerated " + devices.Count + " playback devices");
        DeviceList.ItemsSource = null;
        DeviceList.ItemsSource = devices;

        if (devices.Count == 0)
        {
            selectedDevice = null;
            LoadMappingEditor();
            return;
        }

        int defaultIndex = 0;
        for (int index = 0; index < devices.Count; index++)
        {
            if (devices[index].IsDefaultOutput)
            {
                defaultIndex = index;
                break;
            }
        }
        DeviceList.SelectedIndex = defaultIndex;
    }

    private void LoadMappingEditor()
    {
        isSyncing = true;

        if (selectedDevice == null)
        {
            SelectedDeviceText.Text = "No device selected.";
            MappingKindBox.SelectedIndex = 0;
            SelectProfileChoice(DeviceProfileBox, string.Empty);
            SelectProfileChoice(SpeakerProfileBox, string.Empty);
            SelectProfileChoice(HeadphoneProfileBox, string.Empty);
            SetMappingEditorsEnabled(false);
            MappingHintText.Text = string.Empty;
            isSyncing = false;
            return;
        }

        DeviceMapping mapping = workingSettings.EnsureMapping(selectedDevice.DeviceId, selectedDevice.FriendlyName);

        string suffix = selectedDevice.IsDefaultOutput ? "   (current default output)" : string.Empty;
        SelectedDeviceText.Text = selectedDevice.DisplayName + suffix;

        SelectMappingKind(mapping.Kind);
        SelectProfileChoice(DeviceProfileBox, mapping.ProfileName);
        SelectProfileChoice(SpeakerProfileBox, mapping.SpeakerProfileName);
        SelectProfileChoice(HeadphoneProfileBox, mapping.HeadphoneProfileName);
        UpdateMappingEditorState();

        isSyncing = false;
    }

    private DeviceMapping? GetSelectedMapping()
    {
        if (selectedDevice == null)
        {
            return null;
        }
        return workingSettings.FindMapping(selectedDevice.DeviceId, selectedDevice.FriendlyName);
    }

    private DeviceMappingKind GetSelectedMappingKind()
    {
        MappingKindChoice? choice = MappingKindBox.SelectedItem as MappingKindChoice;
        if (choice == null)
        {
            return DeviceMappingKind.None;
        }
        return choice.Kind;
    }

    private void UpdateMappingEditorState()
    {
        DeviceMappingKind kind = GetSelectedMappingKind();
        bool singleProfile = kind == DeviceMappingKind.SingleProfile || kind == DeviceMappingKind.HeadphonesEndpoint;
        bool sharedJack = kind == DeviceMappingKind.SharedSpeakersHeadphones;

        DeviceProfileBox.IsEnabled = singleProfile;
        SpeakerProfileBox.IsEnabled = sharedJack;
        HeadphoneProfileBox.IsEnabled = sharedJack;

        if (selectedDevice == null)
        {
            MappingHintText.Text = string.Empty;
            return;
        }

        if (kind == DeviceMappingKind.None)
        {
            MappingHintText.Text = "No profile is applied when this device is the default output (unless a saved override or the fallback profile matches).";
        }
        else if (kind == DeviceMappingKind.SingleProfile)
        {
            MappingHintText.Text = "This device always uses the chosen profile.";
        }
        else if (kind == DeviceMappingKind.HeadphonesEndpoint)
        {
            MappingHintText.Text = "Windows shows the headphones as their own endpoint, so the chosen profile is used whenever this device is the default output.";
        }
        else
        {
            ObservedState? observed = controller.Observed;
            string jackNow = "unknown";
            if (observed != null && observed.Device != null
                && string.Equals(observed.Device.DeviceId, selectedDevice.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                jackNow = observed.HeadphonesConnected ? "headphones detected" : "no headphones detected";
            }
            MappingHintText.Text = "One endpoint for both. The profile is picked from the jack signals below; right now: " + jackNow + ".";
        }
    }

    private void SetMappingEditorsEnabled(bool enabled)
    {
        MappingKindBox.IsEnabled = enabled;
        DeviceProfileBox.IsEnabled = enabled;
        SpeakerProfileBox.IsEnabled = enabled;
        HeadphoneProfileBox.IsEnabled = enabled;
    }

    // ── Selection helpers ──

    private void SelectProfileChoice(ComboBox comboBox, string profileName)
    {
        ProfileChoice? match = null;
        foreach (ProfileChoice choice in profileChoices)
        {
            if (string.Equals(choice.Name, profileName ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                match = choice;
                break;
            }
        }
        if (match == null && profileChoices.Count > 0)
        {
            match = profileChoices[0];
        }
        comboBox.SelectedItem = match;
    }

    private void SelectMappingKind(DeviceMappingKind kind)
    {
        List<MappingKindChoice>? choices = MappingKindBox.ItemsSource as List<MappingKindChoice>;
        if (choices == null)
        {
            return;
        }
        foreach (MappingKindChoice choice in choices)
        {
            if (choice.Kind == kind)
            {
                MappingKindBox.SelectedItem = choice;
                return;
            }
        }
        if (choices.Count > 0)
        {
            MappingKindBox.SelectedItem = choices[0];
        }
    }

    private void SelectInterval(int milliseconds)
    {
        List<IntervalChoice>? choices = IntervalBox.ItemsSource as List<IntervalChoice>;
        if (choices == null)
        {
            return;
        }
        IntervalChoice? best = null;
        foreach (IntervalChoice choice in choices)
        {
            if (choice.Milliseconds == milliseconds)
            {
                best = choice;
                break;
            }
        }
        if (best == null && choices.Count > 0)
        {
            best = choices[0];
        }
        IntervalBox.SelectedItem = best;
    }

    private static string GetSelectedProfileName(ComboBox comboBox)
    {
        ProfileChoice? choice = comboBox.SelectedItem as ProfileChoice;
        if (choice == null)
        {
            return string.Empty;
        }
        return choice.Name;
    }

    // ── Saving ──

    private void WriteControlsIntoSettings()
    {
        workingSettings.EqualizerApoConfigPath = ConfigPathBox.Text.Trim();
        workingSettings.PresetFolderPath = PresetFolderBox.Text.Trim();
        workingSettings.ShowWindowHotkey = pendingHotkey.Copy();
        workingSettings.HideWhenDeactivated = HideWhenDeactivatedCheck.IsChecked == true;
        workingSettings.KeepTrayIcon = KeepTrayIconCheck.IsChecked == true;
        workingSettings.StartHiddenToTray = StartHiddenCheck.IsChecked == true;
        workingSettings.ProfileListColumns = TwoColumnsCheck.IsChecked == true
            ? AppSettings.MaximumProfileListColumns
            : AppSettings.MinimumProfileListColumns;
        workingSettings.AutoSwitchEnabled = AutoSwitchCheck.IsChecked == true;
        workingSettings.SaveOverrideForDevice = SaveOverrideCheck.IsChecked == true;

        workingSettings.JackDetection.Enabled = JackEnabledCheck.IsChecked == true;
        workingSettings.JackDetection.UseFormFactor = UseFormFactorCheck.IsChecked == true;
        workingSettings.JackDetection.UseJackSubTypePresence = UseJackSubTypeCheck.IsChecked == true;
        workingSettings.JackDetection.HeadphoneNameKeywords = SplitKeywords(KeywordsBox.Text);

        workingSettings.FallbackProfileName = GetSelectedProfileName(FallbackProfileBox);

        IntervalChoice? interval = IntervalBox.SelectedItem as IntervalChoice;
        if (interval != null)
        {
            workingSettings.DevicePollMilliseconds = interval.Milliseconds;
        }

        DeviceMapping? mapping = GetSelectedMapping();
        if (mapping != null)
        {
            mapping.ProfileName = GetSelectedProfileName(DeviceProfileBox);
            mapping.SpeakerProfileName = GetSelectedProfileName(SpeakerProfileBox);
            mapping.HeadphoneProfileName = GetSelectedProfileName(HeadphoneProfileBox);
        }

        workingSettings.DeviceMappings.RemoveAll(IsUnusedMapping);
    }

    private static bool IsUnusedMapping(DeviceMapping mapping)
    {
        return mapping.Kind == DeviceMappingKind.None
            && string.IsNullOrEmpty(mapping.ProfileName)
            && string.IsNullOrEmpty(mapping.SpeakerProfileName)
            && string.IsNullOrEmpty(mapping.HeadphoneProfileName);
    }

    private static List<string> SplitKeywords(string text)
    {
        List<string> keywords = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return keywords;
        }
        string[] parts = text.Split(new char[] { ',', ';' });
        foreach (string part in parts)
        {
            string trimmed = part.Trim();
            if (trimmed.Length > 0)
            {
                keywords.Add(trimmed);
            }
        }
        return keywords;
    }

    // ── Diagnostics ──

    private void OnDiagnosticsTick(object? sender, EventArgs eventArguments)
    {
        UpdateDiagnostics();
    }

    private void UpdateDiagnostics()
    {
        ObservedState? observed = controller.Observed;
        List<string> lines = new List<string>();

        if (observed == null || observed.Device == null)
        {
            lines.Add("No default playback device found.");
        }
        else
        {
            lines.Add("Device: " + observed.Device.DisplayName);
            lines.Add("Form factor: " + observed.Device.FormFactorName + " (raw value " + observed.Device.FormFactor + ")");
            lines.Add("Jack sub type: " + (string.IsNullOrEmpty(observed.Device.JackSubType) ? "not reported" : observed.Device.JackSubType));
            lines.Add("Verdict: " + (observed.HeadphonesConnected ? "headphones" : "speakers") + " - " + observed.JackReason);
            lines.Add("Context key: " + observed.ContextKey);
        }

        lines.Add("Active profile: " + (string.IsNullOrEmpty(controller.ActiveProfileName) ? "custom config on disk" : controller.ActiveProfileName));
        lines.Add("Memory: " + MemoryService.DescribeBytes(MemoryService.WorkingSetBytes) + " working set, "
            + MemoryService.DescribeBytes(MemoryService.ManagedHeapBytes) + " managed heap");
        DiagnosticsText.Text = string.Join(Environment.NewLine, lines);
    }

    private static AppSettings CloneSettings(AppSettings source)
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
        catch (Exception)
        {
            // falls through to the copy below
        }
        return new AppSettings();
    }

    // ── Event handlers ──

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs eventArguments)
    {
        if (isCapturingHotkey)
        {
            HandleHotkeyCapture(eventArguments);
            return;
        }

        if (eventArguments.Key == Key.Escape)
        {
            eventArguments.Handled = true;
            Close();
        }
    }

    private void HandleHotkeyCapture(KeyEventArgs eventArguments)
    {
        Key pressedKey = eventArguments.Key == Key.System ? eventArguments.SystemKey : eventArguments.Key;
        eventArguments.Handled = true;

        if (pressedKey == Key.Escape)
        {
            isCapturingHotkey = false;
            HotkeyButton.Content = pendingHotkey.Describe();
            HotkeyHintText.Text = "Cancelled.";
            return;
        }

        if (pressedKey == Key.Back || pressedKey == Key.Delete)
        {
            pendingHotkey.Key = Key.None;
            isCapturingHotkey = false;
            HotkeyButton.Content = "not set";
            HotkeyHintText.Text = "Hotkey cleared. Press Save to apply.";
            return;
        }

        if (pressedKey == Key.None || IsModifierKey(pressedKey) || pressedKey == Key.System)
        {
            ModifierKeys heldModifiers = Keyboard.Modifiers;
            HotkeyButton.Content = heldModifiers == ModifierKeys.None ? "Press a combination..." : heldModifiers + " + ...";
            return;
        }

        ModifierKeys modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.None)
        {
            HotkeyHintText.Text = "Add Ctrl, Alt, Shift or Win - a bare key would collide with typing.";
            return;
        }

        pendingHotkey.Modifiers = modifiers;
        pendingHotkey.Key = pressedKey;
        isCapturingHotkey = false;
        HotkeyButton.Content = pendingHotkey.Describe();
        HotkeyHintText.Text = "Press Save to apply.";
    }

    private static bool IsModifierKey(Key key)
    {
        return key == Key.LeftCtrl || key == Key.RightCtrl
            || key == Key.LeftAlt || key == Key.RightAlt
            || key == Key.LeftShift || key == Key.RightShift
            || key == Key.LWin || key == Key.RWin;
    }

    private void OnHotkeyButtonClick(object sender, RoutedEventArgs eventArguments)
    {
        isCapturingHotkey = true;
        HotkeyButton.Content = "Press a combination...";
        HotkeyHintText.Text = "Esc cancels, Backspace clears.";
    }

    private void OnSaveButtonClick(object sender, RoutedEventArgs eventArguments)
    {
        WriteControlsIntoSettings();

        if (string.IsNullOrWhiteSpace(workingSettings.EqualizerApoConfigPath))
        {
            FooterStatusText.Text = "The Equalizer APO config path cannot be empty.";
            return;
        }
        if (string.IsNullOrWhiteSpace(workingSettings.PresetFolderPath))
        {
            FooterStatusText.Text = "The preset folder cannot be empty.";
            return;
        }

        string autostartMessage = string.Empty;
        bool autostartOk = true;
        bool wantsAutostart = StartWithWindowsCheck.IsChecked == true;
        bool hasAutostart = AutostartService.IsEnabled();
        if (wantsAutostart && !hasAutostart)
        {
            autostartOk = AutostartService.SetEnabled(true, out autostartMessage);
        }
        else if (!wantsAutostart && hasAutostart)
        {
            autostartOk = AutostartService.SetEnabled(false, out autostartMessage);
        }
        workingSettings.StartWithWindows = AutostartService.IsEnabled();
        StartWithWindowsCheck.IsChecked = workingSettings.StartWithWindows;
        RefreshAutostartText();

        if (!SettingsService.Save(workingSettings, out string saveError))
        {
            FooterStatusText.Text = "Could not save the settings: " + saveError;
            return;
        }

        EventHandler<AppSettings>? handler = SettingsApplied;
        if (handler != null)
        {
            handler(this, workingSettings);
        }

        RefreshProfileChoices();
        LoadMappingEditor();
        UpdateDiagnostics();

        if (!autostartOk)
        {
            FooterStatusText.Text = "Saved, but the autostart entry failed: " + autostartMessage;
        }
        else
        {
            FooterStatusText.Text = "Saved.";
        }
    }

    private void OnCloseButtonClick(object sender, RoutedEventArgs eventArguments)
    {
        Close();
    }

    public void ApplyExternalSettings(AppSettings settings)
    {
        try
        {
            workingSettings = SettingsService.Clone(settings);
            LoadControls();
            LoadMappingEditor();
            UpdateDiagnostics();
            RefreshAutostartText();
        }
        catch (Exception exception)
        {
            LogService.Error("the settings window could not pick up the new settings", exception);
        }
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs eventArguments)
    {
        RefreshAutostartText();
    }

    private void RefreshAutostartText()
    {
        try
        {
            StartupModeText.Text = "Autostart is currently: " + AutostartService.DescribeStartupMode()
                + ". Log file: " + LogService.LogFilePath;
        }
        catch (Exception exception)
        {
            LogService.Error("the autostart state could not be read", exception);
            StartupModeText.Text = "Autostart state unknown. Log file: " + LogService.LogFilePath;
        }
    }

    private void OnOpenApoEditorClick(object sender, RoutedEventArgs eventArguments)
    {
        App? application = Application.Current as App;
        if (application != null)
        {
            application.OpenEqualizerApoEditor();
        }
    }

    private void OnOpenApoConfiguratorClick(object sender, RoutedEventArgs eventArguments)
    {
        App? application = Application.Current as App;
        if (application != null)
        {
            application.OpenEqualizerApoConfigurator();
        }
    }

    private void OnOpenLogClick(object sender, RoutedEventArgs eventArguments)
    {
        App? application = Application.Current as App;
        if (application != null)
        {
            application.OpenLogFile();
        }
    }

    private void OnWindowClosed(object? sender, EventArgs eventArguments)
    {
        diagnosticsTimer.Stop();
        diagnosticsTimer.Tick -= OnDiagnosticsTick;
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs eventArguments)
    {
        if (eventArguments.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // the button was already released
        }
    }

    private void OnBrowseConfigClick(object sender, RoutedEventArgs eventArguments)
    {
        Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog();
        dialog.Title = "Select the Equalizer APO config file";
        dialog.Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*";
        dialog.CheckFileExists = true;
        if (dialog.ShowDialog(this) == true)
        {
            ConfigPathBox.Text = dialog.FileName;
        }
    }

    private void OnBrowsePresetFolderClick(object sender, RoutedEventArgs eventArguments)
    {
        using (System.Windows.Forms.FolderBrowserDialog dialog = new System.Windows.Forms.FolderBrowserDialog())
        {
            dialog.Description = "Select the folder that holds your Equalizer APO presets";
            dialog.UseDescriptionForTitle = true;
            if (!string.IsNullOrWhiteSpace(PresetFolderBox.Text) && System.IO.Directory.Exists(PresetFolderBox.Text))
            {
                dialog.SelectedPath = PresetFolderBox.Text;
            }
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                PresetFolderBox.Text = dialog.SelectedPath;
            }
        }
    }

    private void OnRefreshDevicesClick(object sender, RoutedEventArgs eventArguments)
    {
        RefreshDevices();
    }

    private void OnDeviceSelectionChanged(object sender, SelectionChangedEventArgs eventArguments)
    {
        if (isSyncing)
        {
            return;
        }
        selectedDevice = DeviceList.SelectedItem as AudioDeviceInfo;
        LoadMappingEditor();
    }

    private void OnMappingKindChanged(object sender, SelectionChangedEventArgs eventArguments)
    {
        if (isSyncing)
        {
            return;
        }
        DeviceMapping? mapping = GetSelectedMapping();
        if (mapping == null)
        {
            return;
        }
        mapping.Kind = GetSelectedMappingKind();
        UpdateMappingEditorState();
    }

    private void OnDeviceProfileChanged(object sender, SelectionChangedEventArgs eventArguments)
    {
        if (isSyncing)
        {
            return;
        }
        DeviceMapping? mapping = GetSelectedMapping();
        if (mapping == null)
        {
            return;
        }
        mapping.ProfileName = GetSelectedProfileName(DeviceProfileBox);
    }

    private void OnSpeakerProfileChanged(object sender, SelectionChangedEventArgs eventArguments)
    {
        if (isSyncing)
        {
            return;
        }
        DeviceMapping? mapping = GetSelectedMapping();
        if (mapping == null)
        {
            return;
        }
        mapping.SpeakerProfileName = GetSelectedProfileName(SpeakerProfileBox);
    }

    private void OnHeadphoneProfileChanged(object sender, SelectionChangedEventArgs eventArguments)
    {
        if (isSyncing)
        {
            return;
        }
        DeviceMapping? mapping = GetSelectedMapping();
        if (mapping == null)
        {
            return;
        }
        mapping.HeadphoneProfileName = GetSelectedProfileName(HeadphoneProfileBox);
    }

    private void OnFallbackProfileChanged(object sender, SelectionChangedEventArgs eventArguments)
    {
        if (isSyncing)
        {
            return;
        }
        workingSettings.FallbackProfileName = GetSelectedProfileName(FallbackProfileBox);
    }

    private void OnIntervalChanged(object sender, SelectionChangedEventArgs eventArguments)
    {
        if (isSyncing)
        {
            return;
        }
        IntervalChoice? interval = IntervalBox.SelectedItem as IntervalChoice;
        if (interval != null)
        {
            workingSettings.DevicePollMilliseconds = interval.Milliseconds;
        }
    }

    // ── Nested helper types ──

    private sealed class ProfileChoice
    {
        public string Name { get; set; } = string.Empty;

        public string Display { get; set; } = string.Empty;

        public override string ToString()
        {
            return Display;
        }
    }

    private sealed class MappingKindChoice
    {
        public DeviceMappingKind Kind { get; set; }

        public string Display { get; set; } = string.Empty;

        public override string ToString()
        {
            return Display;
        }
    }

    private sealed class IntervalChoice
    {
        public int Milliseconds { get; set; }

        public string Display { get; set; } = string.Empty;

        public override string ToString()
        {
            return Display;
        }
    }
}
