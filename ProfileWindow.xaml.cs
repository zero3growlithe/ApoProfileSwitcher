using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ApoProfileSwitcher.Models;
using ApoProfileSwitcher.Services;
using ApoProfileSwitcher.ViewModels;

namespace ApoProfileSwitcher;

public partial class ProfileWindow : Window
{
    private const double OneColumnWidth = 430;
    private const double TwoColumnWidth = 780;

    public static readonly DependencyProperty ProfileListColumnsProperty = DependencyProperty.Register(
        nameof(ProfileListColumns),
        typeof(int),
        typeof(ProfileWindow),
        new PropertyMetadata(AppSettings.MinimumProfileListColumns, OnProfileListColumnsChanged));

    private readonly AppController controller;
    private readonly ObservableCollection<ProfileRowViewModel> rows = new ObservableCollection<ProfileRowViewModel>();
    private readonly List<ProfileRowViewModel> naturalOrderRows = new List<ProfileRowViewModel>();
    private bool hasBeenActivated;
    private bool autoHideSuspended;

    public ProfileWindow(AppController appController)
    {
        controller = appController;
        InitializeComponent();
        ProfileList.ItemsSource = rows;
        RefreshFromController();
    }

    /// <summary>How many columns the profile list uses (1 or 2). Bound by the items panel.</summary>
    public int ProfileListColumns
    {
        get { return (int)GetValue(ProfileListColumnsProperty); }
        set { SetValue(ProfileListColumnsProperty, value); }
    }

    private static void OnProfileListColumnsChanged(DependencyObject sender, DependencyPropertyChangedEventArgs eventArguments)
    {
        ProfileWindow? window = sender as ProfileWindow;
        if (window != null)
        {
            window.ApplyColumnLayout();
        }
    }

    /// <summary>Resizes the window and relabels the toggle so one and two columns both look deliberate.</summary>
    private void ApplyColumnLayout()
    {
        bool twoColumns = ProfileListColumns >= AppSettings.MaximumProfileListColumns;
        int columnCount = twoColumns ? AppSettings.MaximumProfileListColumns : AppSettings.MinimumProfileListColumns;
        Width = twoColumns ? TwoColumnWidth : OneColumnWidth;

        UniformGrid? profilePanel = FindProfilePanel();
        if (profilePanel != null && profilePanel.Columns != columnCount)
        {
            profilePanel.Columns = columnCount;
        }

        ColumnsButton.Content = twoColumns ? "2 col" : "1 col";
        ColumnsButton.ToolTip = twoColumns
            ? "Showing two columns. Click for one column."
            : "Showing one column. Click for two columns.";
        FooterHintText.Text = twoColumns
            ? "0-9 and A-Z switch profiles. The same key again hides the window. Esc hides."
            : "Press 0-9 or A-Z to switch. The same key again hides the window. Esc hides.";

        ApplyDisplayOrder();
    }

    /// <summary>
    /// Throws away the row view models (and with them the realised buttons and text blocks) while the
    /// window is out of sight. RefreshFromController rebuilds them on the next show.
    /// </summary>
    public void ReleaseRowsWhileHidden()
    {
        if (rows.Count == 0)
        {
            return;
        }
        naturalOrderRows.Clear();
        rows.Clear();
        LogService.Info("profile rows released while the window is hidden");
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

        int configuredColumns = controller.Settings.ProfileListColumns;
        if (configuredColumns < AppSettings.MinimumProfileListColumns
            || configuredColumns > AppSettings.MaximumProfileListColumns)
        {
            configuredColumns = AppSettings.MinimumProfileListColumns;
        }
        if (ProfileListColumns != configuredColumns)
        {
            ProfileListColumns = configuredColumns;
        }

        SyncRows();
    }

    // ── Rows ──

    private void SyncRows()
    {
        IReadOnlyList<ProfileDefinition> profiles = controller.Profiles;

        naturalOrderRows.Clear();
        for (int index = 0; index < profiles.Count; index++)
        {
            ProfileDefinition profile = profiles[index];
            ProfileRowViewModel? row = FindRow(profile.Name);
            if (row == null)
            {
                row = new ProfileRowViewModel();
                row.Name = profile.Name;
            }
            row.HotkeyLabel = profile.HotkeyLabel;
            row.MappingHint = BuildMappingHint(profile.Name);
            row.IsActive = string.Equals(profile.Name, controller.ActiveProfileName, StringComparison.OrdinalIgnoreCase);
            naturalOrderRows.Add(row);
        }

        for (int index = rows.Count - 1; index >= 0; index--)
        {
            if (controller.FindProfile(rows[index].Name) == null)
            {
                rows.RemoveAt(index);
            }
        }

        ApplyDisplayOrder();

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

    /// <summary>
    /// Puts the rows in the order the panel draws them. A UniformGrid fills left to right, so with two
    /// columns the source list is interleaved: the first half becomes the left column, top to bottom,
    /// and the second half the right column.
    /// </summary>
    private void ApplyDisplayOrder()
    {
        int columnCount = ProfileListColumns >= AppSettings.MaximumProfileListColumns
            ? AppSettings.MaximumProfileListColumns
            : AppSettings.MinimumProfileListColumns;

        List<ProfileRowViewModel> displayOrder = new List<ProfileRowViewModel>(naturalOrderRows.Count);
        if (columnCount <= AppSettings.MinimumProfileListColumns || naturalOrderRows.Count == 0)
        {
            displayOrder.AddRange(naturalOrderRows);
        }
        else
        {
            int rowCount = (naturalOrderRows.Count + columnCount - 1) / columnCount;
            for (int rowIndex = 0; rowIndex < rowCount; rowIndex++)
            {
                for (int columnIndex = 0; columnIndex < columnCount; columnIndex++)
                {
                    int sourceIndex = (columnIndex * rowCount) + rowIndex;
                    if (sourceIndex < naturalOrderRows.Count)
                    {
                        displayOrder.Add(naturalOrderRows[sourceIndex]);
                    }
                }
            }
        }

        bool orderUnchanged = displayOrder.Count == rows.Count;
        if (orderUnchanged)
        {
            for (int index = 0; index < displayOrder.Count; index++)
            {
                if (!ReferenceEquals(displayOrder[index], rows[index]))
                {
                    orderUnchanged = false;
                    break;
                }
            }
        }
        if (orderUnchanged)
        {
            return;
        }

        rows.Clear();
        foreach (ProfileRowViewModel row in displayOrder)
        {
            rows.Add(row);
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

    private void OnWindowLoaded(object sender, RoutedEventArgs eventArguments)
    {
        ApplyColumnLayout();
    }

    private UniformGrid? FindProfilePanel()
    {
        return FindUniformGrid(ProfileList);
    }

    private static UniformGrid? FindUniformGrid(DependencyObject parent)
    {
        int childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < childCount; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            UniformGrid? grid = child as UniformGrid;
            if (grid != null)
            {
                return grid;
            }
            UniformGrid? nested = FindUniformGrid(child);
            if (nested != null)
            {
                return nested;
            }
        }
        return null;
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

    private void OnColumnsButtonClick(object sender, RoutedEventArgs eventArguments)
    {
        int requestedColumns = ProfileListColumns >= AppSettings.MaximumProfileListColumns
            ? AppSettings.MinimumProfileListColumns
            : AppSettings.MaximumProfileListColumns;
        controller.UpdateProfileListColumns(requestedColumns);
        ProfileListColumns = requestedColumns;
        FocusProfileList();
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
