using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using ApoProfileSwitcher.Models;
using ApoProfileSwitcher.Services;

namespace ApoProfileSwitcher;

public partial class App : Application
{
    public const string ShowEventName = @"Local\ApoProfileSwitcher.Show";

    private Mutex? singleInstanceMutex;
    private TrayService? trayService;
    private GlobalHotkeyService? hotkeyService;
    private ProfileWindow? profileWindow;
    private SettingsWindow? settingsWindow;
    private Thread? showRequestListener;
    private string lastMenuSignature = string.Empty;
    private bool ownsMutex;
    private bool isExiting;

    public AppController Controller { get; private set; } = null!;

    public bool IsExiting
    {
        get { return isExiting; }
    }

    protected override void OnStartup(StartupEventArgs eventArguments)
    {
        base.OnStartup(eventArguments);

        singleInstanceMutex = new Mutex(true, @"Local\ApoProfileSwitcher.SingleInstance", out bool createdNew);
        ownsMutex = createdNew;
        if (!createdNew)
        {
            SignalRunningInstance();
            Shutdown();
            return;
        }

        AppSettings settings = SettingsService.Load(out string? notice);
        SettingsService.EnsureFolders(settings);
        SettingsService.Save(settings, out string saveError);

        Controller = new AppController(settings);
        Controller.StateChanged += OnControllerStateChanged;

        profileWindow = new ProfileWindow(Controller);
        profileWindow.PrepareHandle();

        trayService = new TrayService();
        WireTrayEvents();
        trayService.SetVisible(settings.KeepTrayIcon);

        hotkeyService = new GlobalHotkeyService();
        hotkeyService.Pressed += OnHotkeyPressed;
        ApplyHotkey();

        Controller.Start();
        StartShowRequestListener();

        bool startHidden = settings.StartHiddenToTray || HasArgument(eventArguments.Args, "--tray");
        if (startHidden && !settings.KeepTrayIcon)
        {
            startHidden = false;
        }

        if (!startHidden)
        {
            ShowProfileWindow();
        }
        else if (!string.IsNullOrEmpty(notice))
        {
            trayService?.ShowBalloon("Equalizer APO Profile Switcher", notice);
        }

        if (!string.IsNullOrEmpty(saveError))
        {
            trayService?.ShowBalloon("Settings not saved", saveError);
        }
    }

    protected override void OnExit(ExitEventArgs eventArguments)
    {
        isExiting = true;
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

    public void ShowProfileWindow()
    {
        if (profileWindow == null)
        {
            return;
        }
        RefreshUserInterface();
        profileWindow.ShowFromTray();
    }

    public void ShowSettingsWindow()
    {
        if (settingsWindow != null)
        {
            settingsWindow.Activate();
            return;
        }

        settingsWindow = new SettingsWindow(Controller);
        if (profileWindow != null && profileWindow.IsVisible)
        {
            settingsWindow.Owner = profileWindow;
            profileWindow.SuspendAutoHide(true);
        }
        settingsWindow.SettingsApplied += OnSettingsApplied;
        settingsWindow.Closed += OnSettingsWindowClosed;
        settingsWindow.Show();
        settingsWindow.Activate();
    }

    public void SwitchToProfileFromMenu(string profileName)
    {
        if (Controller == null)
        {
            return;
        }
        Controller.SwitchToProfile(profileName, out string message);
        RefreshUserInterface();
        if (profileWindow != null && profileWindow.IsVisible)
        {
            profileWindow.RefreshFromController();
        }
    }

    private void OnSettingsApplied(object? sender, AppSettings updatedSettings)
    {
        SettingsService.Save(updatedSettings, out string saveError);
        Controller.ApplySettings(updatedSettings);
        ApplyHotkey();
        if (trayService != null)
        {
            trayService.SetVisible(updatedSettings.KeepTrayIcon);
        }
        RefreshUserInterface();
    }

    private void OnSettingsWindowClosed(object? sender, EventArgs eventArguments)
    {
        settingsWindow = null;
        if (profileWindow != null)
        {
            profileWindow.SuspendAutoHide(false);
        }
    }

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
        trayService.ProfileRequested += OnTrayProfileRequested;
    }

    private void OnTrayShowRequested(object? sender, EventArgs eventArguments)
    {
        ShowProfileWindow();
    }

    private void OnTraySettingsRequested(object? sender, EventArgs eventArguments)
    {
        ShowSettingsWindow();
    }

    private void OnTrayReloadRequested(object? sender, EventArgs eventArguments)
    {
        Controller.ReloadProfiles();
        RefreshUserInterface();
    }

    private void OnTrayExitRequested(object? sender, EventArgs eventArguments)
    {
        ExitApplication();
    }

    private void OnTrayProfileRequested(object? sender, string profileName)
    {
        SwitchToProfileFromMenu(profileName);
    }

    private void OnHotkeyPressed(object? sender, EventArgs eventArguments)
    {
        if (profileWindow == null)
        {
            return;
        }
        if (profileWindow.IsVisible && profileWindow.IsActive)
        {
            profileWindow.HideToTray();
            return;
        }
        ShowProfileWindow();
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
            trayService.UpdateTooltip(Controller.ActiveProfileName, Controller.Observed == null ? string.Empty : Controller.Observed.DeviceDisplayName);
            string menuSignature = BuildMenuSignature();
            if (!string.Equals(menuSignature, lastMenuSignature, StringComparison.Ordinal))
            {
                lastMenuSignature = menuSignature;
                trayService.RebuildMenu(Controller.Profiles, Controller.ActiveProfileName);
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
        parts.Add(Controller.ActiveProfileName);
        foreach (ProfileDefinition profile in Controller.Profiles)
        {
            parts.Add(profile.Name + ":" + profile.HotkeyLabel);
        }
        return string.Join("|", parts);
    }

    private void ApplyHotkey()
    {
        if (hotkeyService == null || profileWindow == null || Controller == null)
        {
            return;
        }

        bool registered = hotkeyService.Register(profileWindow, Controller.Settings.ShowWindowHotkey, out string error);
        if (!registered && trayService != null)
        {
            trayService.ShowBalloon("Hotkey not registered", error);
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
            // released from a different thread than the owner: the process is going away anyway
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
        catch (Exception)
        {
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
                    Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ShowProfileWindow));
                }
                catch (Exception)
                {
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
