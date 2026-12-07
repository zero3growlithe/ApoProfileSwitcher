using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using ApoProfileSwitcher.Models;
using ApoProfileSwitcher.Services;

namespace ApoProfileSwitcher;

/// <summary>
/// Shown once, the first time the application starts: the user has to say where the Equalizer APO
/// config and the preset folder live before the switcher can do anything useful.
/// </summary>
public partial class FirstRunWindow : Window
{
    private readonly AppSettings workingSettings;

    public FirstRunWindow(AppSettings source)
    {
        InitializeComponent();
        workingSettings = SettingsService.Clone(source);

        if (!string.IsNullOrWhiteSpace(workingSettings.EqualizerApoConfigPath))
        {
            ConfigPathBox.Text = workingSettings.EqualizerApoConfigPath;
        }
        else
        {
            ConfigPathBox.Text = EqualizerApoLauncher.DetectConfigPath();
        }

        if (!string.IsNullOrWhiteSpace(workingSettings.PresetFolderPath))
        {
            PresetFolderBox.Text = workingSettings.PresetFolderPath;
        }
        else
        {
            PresetFolderBox.Text = SettingsService.DefaultPresetFolder;
        }

        UpdateHints();
        LogService.Info("first run wizard opened");
    }

    /// <summary>Null until one of the buttons (or the close box) has been used.</summary>
    public AppSettings? ResultSettings { get; private set; }

    private void UpdateHints()
    {
        try
        {
            string configPath = ConfigPathBox.Text.Trim();
            bool configExists = configPath.Length > 0 && File.Exists(configPath);
            bool folderExists = PresetFolderBox.Text.Trim().Length > 0 && Directory.Exists(PresetFolderBox.Text.Trim());
            StatusText.Text = configExists
                ? "Config file found."
                : "That config file does not exist yet - check the path.";
            if (!folderExists)
            {
                StatusText.Text = StatusText.Text + " The preset folder will be created.";
            }
        }
        catch (Exception exception)
        {
            LogService.Error("first run hint update failed", exception);
        }
    }

    private void CollectPaths()
    {
        workingSettings.EqualizerApoConfigPath = ConfigPathBox.Text.Trim();
        workingSettings.PresetFolderPath = PresetFolderBox.Text.Trim();
    }

    private void OnDetectConfigClick(object sender, RoutedEventArgs eventArguments)
    {
        try
        {
            ConfigPathBox.Text = EqualizerApoLauncher.DetectConfigPath();
            UpdateHints();
        }
        catch (Exception exception)
        {
            LogService.Error("config detection failed", exception);
            StatusText.Text = "Detection failed: " + exception.Message;
        }
    }

    private void OnBrowseConfigClick(object sender, RoutedEventArgs eventArguments)
    {
        Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog();
        dialog.Title = "Select the Equalizer APO config file";
        dialog.Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*";
        dialog.CheckFileExists = false;
        if (dialog.ShowDialog(this) == true)
        {
            ConfigPathBox.Text = dialog.FileName;
            UpdateHints();
        }
    }

    private void OnCreateDefaultFolderClick(object sender, RoutedEventArgs eventArguments)
    {
        try
        {
            CollectPaths();
            workingSettings.PresetFolderPath = SettingsService.DefaultPresetFolder;
            SettingsService.EnsureFolders(workingSettings);
            PresetFolderBox.Text = workingSettings.PresetFolderPath;
            UpdateHints();
            StatusText.Text = "Default folder ready: " + workingSettings.PresetFolderPath;
            LogService.Info("first run: default preset folder created at " + workingSettings.PresetFolderPath);
        }
        catch (Exception exception)
        {
            LogService.Error("default preset folder could not be created", exception);
            StatusText.Text = "Could not create the folder: " + exception.Message;
        }
    }

    private void OnBrowsePresetFolderClick(object sender, RoutedEventArgs eventArguments)
    {
        using (System.Windows.Forms.FolderBrowserDialog dialog = new System.Windows.Forms.FolderBrowserDialog())
        {
            dialog.Description = "Select the folder that holds (or will hold) your Equalizer APO presets";
            dialog.UseDescriptionForTitle = true;
            if (Directory.Exists(PresetFolderBox.Text.Trim()))
            {
                dialog.SelectedPath = PresetFolderBox.Text.Trim();
            }
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                PresetFolderBox.Text = dialog.SelectedPath;
                UpdateHints();
            }
        }
    }

    private void OnStartClick(object sender, RoutedEventArgs eventArguments)
    {
        CollectPaths();

        if (string.IsNullOrWhiteSpace(workingSettings.EqualizerApoConfigPath))
        {
            StatusText.Text = "The Equalizer APO config path cannot be empty.";
            return;
        }
        if (string.IsNullOrWhiteSpace(workingSettings.PresetFolderPath))
        {
            StatusText.Text = "The presets folder cannot be empty.";
            return;
        }

        try
        {
            if (!Directory.Exists(workingSettings.PresetFolderPath))
            {
                Directory.CreateDirectory(workingSettings.PresetFolderPath);
            }
        }
        catch (Exception exception)
        {
            LogService.Error("preset folder could not be created", exception);
            StatusText.Text = "Could not create the presets folder: " + exception.Message;
            return;
        }

        ResultSettings = workingSettings;
        DialogResult = true;
        Close();
    }

    private void OnLaterClick(object sender, RoutedEventArgs eventArguments)
    {
        CollectPaths();
        ResultSettings = workingSettings;
        DialogResult = false;
        Close();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs eventArguments)
    {
        if (eventArguments.Key == Key.Escape)
        {
            eventArguments.Handled = true;
            OnLaterClick(sender, new RoutedEventArgs());
        }
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs eventArguments)
    {
        if (ResultSettings == null)
        {
            CollectPaths();
            ResultSettings = workingSettings;
        }
    }
}
