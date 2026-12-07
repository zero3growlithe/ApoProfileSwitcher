using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ApoProfileSwitcher.Models;
using ApoProfileSwitcher.Services;
using ApoProfileSwitcher.ViewModels;

namespace ApoProfileSwitcher;

public partial class ProfileWindow : Window
{
    private readonly AppController controller;
    private readonly ObservableCollection<ProfileRowViewModel> rows = new ObservableCollection<ProfileRowViewModel>();
    private bool hasBeenActivated;
    private bool autoHideSuspended;

    public ProfileWindow(AppController appController)
    {
        controller = appController;
        InitializeComponent();
        ProfileList.ItemsSource = rows;
        RefreshFromController();
    }

    /// <summary>Creates the native handle while the window is still hidden, so the hotkey can bind to it.</summary>
    public void PrepareHandle()
    {
        WindowInteropHelper helper = new WindowInteropHelper(this);
        helper.EnsureHandle();
    }

    public void ShowFromTray()
    {
        RefreshFromController();
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        Topmost = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FocusProfileList));
    }

    public void HideToTray()
    {
        hasBeenActivated = false;
        Hide();
    }

    public void SuspendAutoHide(bool suspended)
    {
        autoHideSuspended = suspended;
    }

    public void RefreshFromController()
    {
        ObservedState? observed = controller.Observed;
        if (observed == null)
        {
            DeviceText.Text = "looking for the output device...";
        }
        else if (observed.Device == null)
        {
            DeviceText.Text = "no playback device is active";
        }
        else
        {
            DeviceText.Text = observed.DeviceDisplayName + " · " + observed.JackLabel + " · " + observed.JackReason;
        }

        if (string.IsNullOrEmpty(controller.ActiveProfileName))
        {
            ActiveProfileText.Text = "custom config on disk";
        }
        else
        {
            ActiveProfileText.Text = controller.ActiveProfileName;
        }

        string source = controller.DescribeActiveProfileSource();
        string status = controller.StatusMessage;
        if (!string.IsNullOrEmpty(source))
        {
            status = string.IsNullOrEmpty(status) ? source : status + " · " + source;
        }
        StatusText.Text = status;

        SyncRows();
    }

    // ── Rows ──

    private void SyncRows()
    {
        IReadOnlyList<ProfileDefinition> profiles = controller.Profiles;

        for (int index = rows.Count - 1; index >= 0; index--)
        {
            if (controller.FindProfile(rows[index].Name) == null)
            {
                rows.RemoveAt(index);
            }
        }

        for (int index = 0; index < profiles.Count; index++)
        {
            ProfileDefinition profile = profiles[index];
            ProfileRowViewModel? row = FindRow(profile.Name);
            if (row == null)
            {
                row = new ProfileRowViewModel();
                row.Name = profile.Name;
                int insertIndex = index < rows.Count ? index : rows.Count;
                rows.Insert(insertIndex, row);
            }
            row.HotkeyLabel = profile.HotkeyLabel;
            row.MappingHint = BuildMappingHint(profile.Name);
            row.IsActive = string.Equals(profile.Name, controller.ActiveProfileName, StringComparison.OrdinalIgnoreCase);
        }

        if (profiles.Count == 0)
        {
            EmptyText.Text = "No .txt presets in " + controller.Settings.PresetFolderPath
                + ". Put Equalizer APO config files there, then press \"Reload presets\".";
            EmptyText.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyText.Visibility = Visibility.Collapsed;
        }
    }

    private ProfileRowViewModel? FindRow(string profileName)
    {
        foreach (ProfileRowViewModel row in rows)
        {
            if (string.Equals(row.Name, profileName, StringComparison.OrdinalIgnoreCase))
            {
                return row;
            }
        }
        return null;
    }

    private string BuildMappingHint(string profileName)
    {
        foreach (DeviceMapping mapping in controller.Settings.DeviceMappings)
        {
            if (mapping.Kind == DeviceMappingKind.None)
            {
                continue;
            }

            string deviceLabel = DescribeDevice(mapping);
            if (mapping.Kind == DeviceMappingKind.SingleProfile
                && string.Equals(mapping.ProfileName, profileName, StringComparison.OrdinalIgnoreCase))
            {
                return "for " + deviceLabel;
            }
            if (mapping.Kind == DeviceMappingKind.HeadphonesEndpoint
                && string.Equals(mapping.ProfileName, profileName, StringComparison.OrdinalIgnoreCase))
            {
                return "for " + deviceLabel + " (headphones)";
            }
            if (mapping.Kind == DeviceMappingKind.SharedSpeakersHeadphones)
            {
                if (string.Equals(mapping.SpeakerProfileName, profileName, StringComparison.OrdinalIgnoreCase))
                {
                    return "for " + deviceLabel + " (jack unplugged)";
                }
                if (string.Equals(mapping.HeadphoneProfileName, profileName, StringComparison.OrdinalIgnoreCase))
                {
                    return "for " + deviceLabel + " (jack plugged in)";
                }
            }
        }

        if (string.Equals(profileName, controller.Settings.FallbackProfileName, StringComparison.OrdinalIgnoreCase))
        {
            return "fallback profile for unmapped devices";
        }

        return string.Empty;
    }

    private static string DescribeDevice(DeviceMapping mapping)
    {
        if (!string.IsNullOrEmpty(mapping.DeviceName))
        {
            return mapping.DeviceName;
        }
        if (!string.IsNullOrEmpty(mapping.DeviceId) && mapping.DeviceId.Length > 24)
        {
            return mapping.DeviceId.Substring(0, 24) + "...";
        }
        return mapping.DeviceId;
    }

    // ── Input ──

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs eventArguments)
    {
        if (eventArguments.Key == Key.Escape)
        {
            eventArguments.Handled = true;
            HideToTray();
            return;
        }

        ModifierKeys modifiers = Keyboard.Modifiers;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != ModifierKeys.None)
        {
            return;
        }

        string? profileName = FindProfileNameForKey(eventArguments.Key);
        if (string.IsNullOrEmpty(profileName))
        {
            return;
        }

        eventArguments.Handled = true;
        ActivateProfile(profileName);
    }

    private string? FindProfileNameForKey(Key key)
    {
        string? hotkeyLabel = GetHotkeyLabelForKey(key);
        if (string.IsNullOrEmpty(hotkeyLabel))
        {
            return null;
        }
        foreach (ProfileDefinition profile in controller.Profiles)
        {
            if (string.Equals(profile.HotkeyLabel, hotkeyLabel, StringComparison.Ordinal))
            {
                return profile.Name;
            }
        }
        return null;
    }

    private static string? GetHotkeyLabelForKey(Key key)
    {
        int numericKey = (int)key;
        if (numericKey >= (int)Key.D1 && numericKey <= (int)Key.D9)
        {
            return ((char)('1' + (numericKey - (int)Key.D1))).ToString();
        }
        if (numericKey >= (int)Key.NumPad1 && numericKey <= (int)Key.NumPad9)
        {
            return ((char)('1' + (numericKey - (int)Key.NumPad1))).ToString();
        }
        if (key == Key.D0 || key == Key.NumPad0)
        {
            return "0";
        }
        if (numericKey >= (int)Key.A && numericKey <= (int)Key.Z)
        {
            return ((char)('A' + (numericKey - (int)Key.A))).ToString();
        }
        return null;
    }

    private void ActivateProfile(string profileName)
    {
        if (string.Equals(profileName, controller.ActiveProfileName, StringComparison.OrdinalIgnoreCase))
        {
            HideToTray();
            return;
        }

        controller.SwitchToProfile(profileName, out string message);
        RefreshFromController();
        StatusText.Text = message;
    }

    private void FocusProfileList()
    {
        Activate();
        ProfileScrollViewer.Focus();
    }

    // ── Event handlers ──

    private void OnWindowActivated(object sender, EventArgs eventArguments)
    {
        hasBeenActivated = true;
    }

    private void OnWindowDeactivated(object sender, EventArgs eventArguments)
    {
        if (!hasBeenActivated || autoHideSuspended || !IsVisible)
        {
            return;
        }
        if (!controller.Settings.HideWhenDeactivated)
        {
            return;
        }
        HideToTray();
    }

    private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs eventArguments)
    {
        App? application = Application.Current as App;
        if (application != null && application.IsExiting)
        {
            return;
        }
        eventArguments.Cancel = true;
        HideToTray();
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
            // drag started while the button was already released
        }
    }

    private void OnProfileRowClick(object sender, RoutedEventArgs eventArguments)
    {
        Button? clickedButton = sender as Button;
        if (clickedButton == null)
        {
            return;
        }
        string? profileName = clickedButton.Tag as string;
        if (string.IsNullOrEmpty(profileName))
        {
            return;
        }
        ActivateProfile(profileName);
    }

    private void OnHideButtonClick(object sender, RoutedEventArgs eventArguments)
    {
        HideToTray();
    }

    private void OnSettingsButtonClick(object sender, RoutedEventArgs eventArguments)
    {
        App? application = Application.Current as App;
        if (application != null)
        {
            application.ShowSettingsWindow();
        }
    }

    private void OnReloadButtonClick(object sender, RoutedEventArgs eventArguments)
    {
        controller.ReloadProfiles();
        RefreshFromController();
    }

    private void OnOpenApoEditorClick(object sender, RoutedEventArgs eventArguments)
    {
        App? application = Application.Current as App;
        if (application != null)
        {
            application.OpenEqualizerApoEditor();
        }
    }
}
