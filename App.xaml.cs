using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Resources;
using System.Windows.Threading;
using ApoProfileSwitcher.Models;
using ApoProfileSwitcher.Services;

namespace ApoProfileSwitcher;

public partial class App : Application
{
    public const string ShowEventName = @"Local\ApoProfileSwitcher.Show";
    public const string MutexName = @"Local\ApoProfileSwitcher.SingleInstance";

    private Mutex? singleInstanceMutex;
    private TrayService? trayService;
    private GlobalHotkeyService? hotkeyService;
    private ProfileWindow? profileWindow;
    private SettingsWindow? settingsWindow;
    private Thread? showRequestListener;
    private DispatcherTimer? memoryTrimTimer;
    private string lastMenuSignature = string.Empty;
    private bool ownsMutex;
    private bool isExiting;
    private bool autostartEnabled;

    public AppController Controller { get; private set; } = null!;

    public bool IsExiting
    {
        get { return isExiting; }
    }

    protected override void OnStartup(StartupEventArgs eventArguments)
    {
        base.OnStartup(eventArguments);
        InstallGlobalExceptionHandlers();
        LogService.Info("=== Equalizer APO Profile Switcher starting ===");

        if (!TryTakeSingleInstanceLock())
        {
            LogService.Info("another instance owns the lock: asking it to show and exiting this one");
            SignalRunningInstance();
            Shutdown();
            return;
        }

        AppSettings settings = SettingsService.Load(out string? notice);
        if (notice != null)
        {
            LogService.Info("settings notice: " + notice);
        }
        SettingsService.EnsureFolders(settings);
        if (!SettingsService.Save(settings, out string saveError))
        {
            LogService.Error("startup settings could not be written: " + saveError, null);
        }

        Controller = new AppController(settings);
        Controller.StateChanged += OnControllerStateChanged;

        trayService = new TrayService(LoadIconBytes());
        WireTrayEvents();
        bool trayRunning = trayService.Start(settings.KeepTrayIcon);
        if (!trayRunning)
        {
            LogService.Error("tray icon is not available, the window will be shown instead", null);
        }

        hotkeyService = new GlobalHotkeyService();
        hotkeyService.Pressed += OnHotkeyPressed;
        ApplyHotkey();

        autostartEnabled = AutostartService.IsEnabled();
        Controller.Start();
        StartShowRequestListener();

        // "--tray" comes from the logon entry (scheduled task or Run key) and means "stay in the tray".
        // It used to mean the opposite here, so every logon opened the window while the option said
        // otherwise. An explicit "--show" wins, for a shortcut that wants the list up front.
        bool startHidden = settings.StartHiddenToTray || HasArgument(eventArguments.Args, "--tray");
        if (HasArgument(eventArguments.Args, "--show"))
        {
            startHidden = false;
        }

        bool showWindow = !startHidden;
        if (!settings.IsConfigured)
        {
            ShowFirstRunWizard(settings);
            settings = Controller.Settings;
            showWindow = true;
        }
        if (!trayRunning || !settings.KeepTrayIcon)
        {
            // without a tray icon a hidden window would be unreachable
            showWindow = true;
        }

        RefreshUserInterface();

        if (showWindow)
        {
            ShowProfileWindow();
        }
        else
        {
            // nothing on screen: give the startup allocations back once the shell has settled
            ScheduleMemoryTrim();
            if (!string.IsNullOrEmpty(notice) && trayService != null)
            {
                trayService.ShowBalloon("Equalizer APO Profile Switcher", notice);
            }
        }

        LogService.Info("startup memory: " + MemoryService.DescribeBytes(MemoryService.WorkingSetBytes)
            + " working set, " + MemoryService.DescribeBytes(MemoryService.ManagedHeapBytes) + " managed heap");
    }

    protected override void OnExit(ExitEventArgs eventArguments)
    {
        isExiting = true;
        LogService.Info("=== exiting ===");

        if (hotkeyService != null)
        {
            hotkeyService.Dispose();
            hotkeyService = null;
        }
        if (trayService != null)
        {
            trayService.Dispose();
            trayService = null;
        }
        if (Controller != null)
        {
            Controller.Dispose();
        }
        ReleaseMutex();
        base.OnExit(eventArguments);
    }

    // ── Public entry points used by the windows ──

    public void ShowProfileWindow()
    {
        ProfileWindow window = EnsureProfileWindow();
        RefreshUserInterface();
        window.ShowFromTray();
    }

    /// <summary>
    /// Builds the profile window on first use instead of at startup. A hidden WPF window still owns
    /// its whole visual tree (templates, brushes, effects, one element per profile), which is the
    /// single largest block of memory this app can avoid paying for while it just sits in the tray.
    /// </summary>
    private ProfileWindow EnsureProfileWindow()
    {
        if (profileWindow == null)
        {
            profileWindow = new ProfileWindow(Controller);
            profileWindow.IsVisibleChanged += OnProfileWindowVisibilityChanged;
            LogService.Info("profile window created on demand");
        }
        return profileWindow;
    }

    public void ShowSettingsWindow()
    {
        if (settingsWindow != null)
        {
            settingsWindow.Activate();
            return;
        }

        try
        {
            LogService.Info("opening the settings window");
            settingsWindow = new SettingsWindow(Controller);
            if (profileWindow != null && profileWindow.IsVisible)
            {
                profileWindow.SuspendAutoHide(true);
                settingsWindow.Owner = profileWindow;
            }
            settingsWindow.SettingsApplied += OnSettingsApplied;
            settingsWindow.Closed += OnSettingsWindowClosed;
            settingsWindow.Show();
            settingsWindow.Activate();
        }
        catch (Exception exception)
        {
            LogService.Error("the settings window could not be opened", exception);
            settingsWindow = null;
            if (profileWindow != null)
            {
                profileWindow.SuspendAutoHide(false);
            }
            MessageBox.Show(
                "The settings window could not be opened:" + Environment.NewLine + Environment.NewLine
                + exception.GetType().Name + ": " + exception.Message + Environment.NewLine + Environment.NewLine
                + "Details were written to:" + Environment.NewLine + LogService.LogFilePath,
                "Equalizer APO Profile Switcher",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    public void SwitchToProfileFromMenu(string profileName)
    {
        if (Controller == null)
        {
            return;
        }
        Controller.SwitchToProfile(profileName, out string message);
        RefreshUserInterface();
    }

    public void OpenEqualizerApoEditor()
    {
        OpenEqualizerApoTool(true);
    }

    public void OpenEqualizerApoConfigurator()
    {
        OpenEqualizerApoTool(false);
    }

    public void OpenLogFile()
    {
        EqualizerApoLauncher.OpenInExplorer(LogService.LogFilePath, out string error);
        if (!string.IsNullOrEmpty(error) && trayService != null)
        {
            trayService.ShowBalloon("Log file", error);
        }
    }

    public void ToggleAutostart()
    {
        bool currentlyEnabled = AutostartService.IsEnabled();
        bool applied = AutostartService.SetEnabled(!currentlyEnabled, out string message);
        autostartEnabled = AutostartService.IsEnabled();
        LogService.Info("autostart toggle -> " + applied + ": " + message);

        Controller.Settings.StartWithWindows = autostartEnabled;
        SettingsService.Save(Controller.Settings, out string saveError);
        if (!string.IsNullOrEmpty(saveError))
        {
            LogService.Error("settings not saved after the autostart toggle: " + saveError, null);
        }

        lastMenuSignature = string.Empty;
        RefreshUserInterface();
        if (settingsWindow != null)
        {
            settingsWindow.ApplyExternalSettings(Controller.Settings);
        }
        if (trayService != null)
        {
            trayService.ShowBalloon(applied ? "Run on Windows login" : "Autostart failed", message);
        }
    }

    // ── First run ──

    private void ShowFirstRunWizard(AppSettings settings)
    {
        try
        {
            FirstRunWindow wizard = new FirstRunWindow(settings);
            bool? accepted = wizard.ShowDialog();
            AppSettings result = wizard.ResultSettings ?? settings;
            result.IsConfigured = true;

            if (!SettingsService.Save(result, out string saveError))
            {
                LogService.Error("first run settings could not be saved: " + saveError, null);
            }
            Controller.ApplySettings(result);
            ApplyHotkey();
            if (trayService != null)
            {
                trayService.SetVisible(result.KeepTrayIcon);
            }
            LogService.Info("first run wizard finished, accepted=" + (accepted == true)
                + ", config=" + result.EqualizerApoConfigPath + ", presets=" + result.PresetFolderPath);
        }
        catch (Exception exception)
        {
            LogService.Error("first run wizard failed", exception);
            settings.IsConfigured = true;
            SettingsService.Save(settings, out string saveError);
        }
    }

    // ── Tray wiring (events arrive on the tray thread, so every handler marshals) ──

    private void WireTrayEvents()
    {
        if (trayService == null)
        {
            return;
        }
        trayService.ShowRequested += OnTrayShowRequested;
        trayService.SettingsRequested += OnTraySettingsRequested;
        trayService.ReloadRequested += OnTrayReloadRequested;
        trayService.ExitRequested += OnTrayExitRequested;
        trayService.OpenEditorRequested += OnTrayOpenEditorRequested;
        trayService.OpenConfiguratorRequested += OnTrayOpenConfiguratorRequested;
        trayService.AutostartToggleRequested += OnTrayAutostartToggleRequested;
        trayService.MemoryTrimRequested += OnTrayMemoryTrimRequested;
        trayService.ProfileRequested += OnTrayProfileRequested;
    }

    private void OnTrayShowRequested(object? sender, EventArgs eventArguments)
    {
        RunOnUserInterface(ShowProfileWindow);
    }

    private void OnTraySettingsRequested(object? sender, EventArgs eventArguments)
    {
        RunOnUserInterface(ShowSettingsWindow);
    }

    private void OnTrayReloadRequested(object? sender, EventArgs eventArguments)
    {
        RunOnUserInterface(delegate
        {
            Controller.ReloadProfiles();
            RefreshUserInterface();
        });
    }

    private void OnTrayExitRequested(object? sender, EventArgs eventArguments)
    {
        RunOnUserInterface(ExitApplication);
    }

    private void OnTrayOpenEditorRequested(object? sender, EventArgs eventArguments)
    {
        RunOnUserInterface(OpenEqualizerApoEditor);
    }

    private void OnTrayOpenConfiguratorRequested(object? sender, EventArgs eventArguments)
    {
        RunOnUserInterface(OpenEqualizerApoConfigurator);
    }

    private void OnTrayAutostartToggleRequested(object? sender, EventArgs eventArguments)
    {
        RunOnUserInterface(ToggleAutostart);
    }

    private void OnTrayMemoryTrimRequested(object? sender, EventArgs eventArguments)
    {
        RunOnUserInterface(TrimMemoryFromMenu);
    }

    private void TrimMemoryFromMenu()
    {
        long before = MemoryService.WorkingSetBytes;
        MemoryService.TrimNow("the tray menu asked for it", true);
        long after = MemoryService.WorkingSetBytes;
        if (trayService != null)
        {
            trayService.ShowBalloon("Memory",
                "Working set " + MemoryService.DescribeBytes(before) + " -> "
                + MemoryService.DescribeBytes(after) + ". Managed heap "
                + MemoryService.DescribeBytes(MemoryService.ManagedHeapBytes) + ".");
        }
    }

    private void OnTrayProfileRequested(object? sender, string profileName)
    {
        RunOnUserInterface(delegate { SwitchToProfileFromMenu(profileName); });
    }

    // ── Settings window callbacks ──

    private void OnSettingsApplied(object? sender, AppSettings updatedSettings)
    {
        SettingsService.Save(updatedSettings, out string saveError);
        if (!string.IsNullOrEmpty(saveError))
        {
            LogService.Error("settings not saved: " + saveError, null);
        }
        Controller.ApplySettings(updatedSettings);
        ApplyHotkey();
        autostartEnabled = AutostartService.IsEnabled();
        if (trayService != null)
        {
            trayService.SetVisible(updatedSettings.KeepTrayIcon);
        }
        lastMenuSignature = string.Empty;
        RefreshUserInterface();
    }

    private void OnSettingsWindowClosed(object? sender, EventArgs eventArguments)
    {
        settingsWindow = null;
        if (profileWindow != null)
        {
            profileWindow.SuspendAutoHide(false);
        }
        ScheduleMemoryTrim();
    }

    private void OnHotkeyPressed(object? sender, EventArgs eventArguments)
    {
        if (profileWindow != null && profileWindow.IsVisible && profileWindow.IsActive)
        {
            profileWindow.HideToTray();
            return;
        }
        ShowProfileWindow();
    }

    private void OnProfileWindowVisibilityChanged(object? sender, DependencyPropertyChangedEventArgs eventArguments)
    {
        bool visible = eventArguments.NewValue is bool isVisible && isVisible;
        if (!visible)
        {
            ProfileWindow? window = sender as ProfileWindow;
            if (window != null)
            {
                window.ReleaseRowsWhileHidden();
            }
            ScheduleMemoryTrim();
        }
    }

    /// <summary>Trims a few seconds later, so the trim does not compete with the hide animation.</summary>
    private void ScheduleMemoryTrim()
    {
        if (memoryTrimTimer == null)
        {
            memoryTrimTimer = new DispatcherTimer();
            memoryTrimTimer.Interval = TimeSpan.FromSeconds(4);
            memoryTrimTimer.Tick += OnMemoryTrimTimerTick;
        }
        memoryTrimTimer.Stop();
        memoryTrimTimer.Start();
    }

    private void OnMemoryTrimTimerTick(object? sender, EventArgs eventArguments)
    {
        if (memoryTrimTimer != null)
        {
            memoryTrimTimer.Stop();
        }
        if (profileWindow != null && profileWindow.IsVisible)
        {
            return;
        }
        if (settingsWindow != null && settingsWindow.IsVisible)
        {
            return;
        }
        MemoryService.TrimNow("both windows are hidden");
    }

    private void OnControllerStateChanged(object? sender, EventArgs eventArguments)
    {
        RefreshUserInterface();
    }

    private void RefreshUserInterface()
    {
        if (Controller == null)
        {
            return;
        }

        if (trayService != null)
        {
            trayService.UpdateTooltip(Controller.ActiveProfileName,
                Controller.Observed == null ? string.Empty : Controller.Observed.DeviceDisplayName);

            string menuSignature = BuildMenuSignature();
            if (!string.Equals(menuSignature, lastMenuSignature, StringComparison.Ordinal))
            {
                lastMenuSignature = menuSignature;
                trayService.RebuildMenu(Controller.Profiles, Controller.ActiveProfileName, autostartEnabled);
            }
        }

        if (profileWindow != null)
        {
            profileWindow.RefreshFromController();
        }
    }

    private string BuildMenuSignature()
    {
        List<string> parts = new List<string>();
        parts.Add("autostart=" + autostartEnabled);
        parts.Add("active=" + Controller.ActiveProfileName);
        foreach (ProfileDefinition profile in Controller.Profiles)
        {
            parts.Add(profile.Name + ":" + profile.HotkeyLabel);
        }
        return string.Join("|", parts);
    }

    private void ApplyHotkey()
    {
        if (hotkeyService == null || Controller == null)
        {
            return;
        }

        bool registered = hotkeyService.Register(Controller.Settings.ShowWindowHotkey, out string error);
        if (registered)
        {
            LogService.Info("hotkey registered: " + Controller.Settings.ShowWindowHotkey.Describe());
        }
        else
        {
            LogService.Error("hotkey not registered: " + error, null);
            if (trayService != null)
            {
                trayService.ShowBalloon("Hotkey not registered", error);
            }
        }
    }

    private void OpenEqualizerApoTool(bool editor)
    {
        string configPath = Controller.Settings.EqualizerApoConfigPath;
        string error;
        bool opened = editor
            ? EqualizerApoLauncher.OpenEditor(configPath, out error)
            : EqualizerApoLauncher.OpenConfigurator(configPath, out error);
        if (!opened && trayService != null)
        {
            trayService.ShowBalloon("Equalizer APO", error);
        }
    }

    private void ExitApplication()
    {
        if (isExiting)
        {
            return;
        }
        isExiting = true;
        Shutdown();
    }

    private void RunOnUserInterface(Action action)
    {
        try
        {
            if (Dispatcher.CheckAccess())
            {
                action();
                return;
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(action));
        }
        catch (Exception exception)
        {
            LogService.Error("could not marshal a tray action to the user interface", exception);
        }
    }

    // ── Single instance ──

    private bool TryTakeSingleInstanceLock()
    {
        try
        {
            singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
            ownsMutex = createdNew;
            LogService.Info("single instance lock: createdNew=" + createdNew);
            return createdNew;
        }
        catch (Exception exception)
        {
            LogService.Error("the single instance lock could not be created, continuing anyway", exception);
            return true;
        }
    }

    private void ReleaseMutex()
    {
        if (singleInstanceMutex == null || !ownsMutex)
        {
            return;
        }
        try
        {
            singleInstanceMutex.ReleaseMutex();
        }
        catch (Exception)
        {
            // released from a thread that does not own it: the process is going away anyway
        }
        ownsMutex = false;
    }

    private void StartShowRequestListener()
    {
        showRequestListener = new Thread(ShowRequestLoop);
        showRequestListener.IsBackground = true;
        showRequestListener.Name = "ShowRequestListener";
        showRequestListener.Start();
    }

    private void ShowRequestLoop()
    {
        EventWaitHandle showEvent;
        try
        {
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        }
        catch (Exception exception)
        {
            LogService.Error("the show-request listener could not start", exception);
            return;
        }

        using (showEvent)
        {
            while (!isExiting)
            {
                try
                {
                    if (!showEvent.WaitOne(500))
                    {
                        continue;
                    }
                    RunOnUserInterface(ShowProfileWindow);
                }
                catch (Exception exception)
                {
                    LogService.Error("the show-request listener stopped", exception);
                    return;
                }
            }
        }
    }

    private static void SignalRunningInstance()
    {
        try
        {
            using (EventWaitHandle showEvent = EventWaitHandle.OpenExisting(ShowEventName))
            {
                showEvent.Set();
            }
        }
        catch (Exception)
        {
            // no listener: the other copy is shutting down
        }
    }

    // ── Diagnostics ──

    private void InstallGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs eventArguments)
    {
        LogService.Error("unhandled exception on the user interface thread", eventArguments.Exception);
        eventArguments.Handled = true;
        MessageBox.Show(
            "Something went wrong:" + Environment.NewLine + Environment.NewLine
            + eventArguments.Exception.GetType().Name + ": " + eventArguments.Exception.Message
            + Environment.NewLine + Environment.NewLine + "Details were written to:"
            + Environment.NewLine + LogService.LogFilePath,
            "Equalizer APO Profile Switcher",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs eventArguments)
    {
        LogService.Error("unhandled exception on a background thread", eventArguments.ExceptionObject as Exception);
    }

    private static byte[]? LoadIconBytes()
    {
        try
        {
            StreamResourceInfo? resourceInfo = GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (resourceInfo == null)
            {
                return null;
            }
            using (Stream stream = resourceInfo.Stream)
            {
                using (MemoryStream memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return memory.ToArray();
                }
            }
        }
        catch (Exception exception)
        {
            LogService.Error("the embedded icon could not be loaded", exception);
            return null;
        }
    }

    private static bool HasArgument(string[] arguments, string expected)
    {
        foreach (string argument in arguments)
        {
            if (string.Equals(argument, expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
