using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ApoProfileSwitcher.Models;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ApoProfileSwitcher.Services;

/// <summary>
/// Owns a WinForms NotifyIcon on its OWN STA thread with a real WinForms message loop.
/// Creating the icon on the WPF dispatcher thread works on most machines but silently produces no
/// icon on some (no WinForms message pump, shell not ready yet); a dedicated loop removes that class
/// of failure and keeps the icon alive independently of window visibility. Every event fires on the
/// tray thread, so subscribers marshal to the dispatcher themselves.
/// </summary>
public sealed class TrayService : IDisposable
{
    private const int MaximumTooltipLength = 63;
    private const int ReadyTimeoutMilliseconds = 5000;

    private readonly ManualResetEventSlim readySignal = new ManualResetEventSlim(false);
    private readonly byte[]? iconBytes;

    private Thread? trayThread;
    private SynchronizationContext? trayContext;
    private Forms.NotifyIcon? notifyIcon;
    private List<ProfileDefinition> lastProfiles = new List<ProfileDefinition>();
    private string lastActiveProfileName = string.Empty;
    private bool lastAutostartEnabled;
    private bool disposed;

    public TrayService(byte[]? iconBytes)
    {
        this.iconBytes = iconBytes;
    }

    public event EventHandler? ShowRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? ReloadRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? OpenEditorRequested;
    public event EventHandler? OpenConfiguratorRequested;
    public event EventHandler? AutostartToggleRequested;
    public event EventHandler? MemoryTrimRequested;
    public event EventHandler<string>? ProfileRequested;

    public bool IsRunning { get; private set; }

    public bool Start(bool visible)
    {
        if (trayThread != null)
        {
            return IsRunning;
        }

        try
        {
            trayThread = new Thread(TrayThreadMain);
            trayThread.IsBackground = true;
            trayThread.Name = "ApoProfileSwitcherTray";
            trayThread.SetApartmentState(ApartmentState.STA);
            trayThread.Start();

            bool ready = readySignal.Wait(ReadyTimeoutMilliseconds);
            IsRunning = ready && trayContext != null;
            if (IsRunning)
            {
                LogService.Info("tray icon thread ready");
            }
            else
            {
                LogService.Error("tray icon thread did not become ready in time", null);
            }
            SetVisible(visible && IsRunning);
            return IsRunning;
        }
        catch (Exception exception)
        {
            LogService.Error("tray icon thread could not be started", exception);
            IsRunning = false;
            return false;
        }
    }

    public void SetVisible(bool visible)
    {
        Post(delegate
        {
            if (notifyIcon == null)
            {
                return;
            }
            notifyIcon.Visible = visible;
            LogService.Info("tray icon visible: " + visible);
        });
    }

    public void RebuildMenu(IReadOnlyList<ProfileDefinition> profiles, string activeProfileName, bool autostartEnabled)
    {
        lastProfiles = new List<ProfileDefinition>(profiles);
        lastActiveProfileName = activeProfileName;
        lastAutostartEnabled = autostartEnabled;
        Post(RebuildMenuOnTrayThread);
    }

    public void UpdateTooltip(string activeProfileName, string deviceName)
    {
        Post(delegate
        {
            if (notifyIcon == null)
            {
                return;
            }
            string tooltip = "APO Profile Switcher";
            if (!string.IsNullOrEmpty(activeProfileName))
            {
                tooltip = tooltip + " - " + activeProfileName;
            }
            if (!string.IsNullOrEmpty(deviceName))
            {
                tooltip = tooltip + " - " + deviceName;
            }
            notifyIcon.Text = Truncate(tooltip, MaximumTooltipLength);
        });
    }

    public void ShowBalloon(string title, string message)
    {
        Post(delegate
        {
            if (notifyIcon == null)
            {
                return;
            }
            try
            {
                notifyIcon.BalloonTipTitle = Truncate(title, MaximumTooltipLength);
                notifyIcon.BalloonTipText = message;
                notifyIcon.ShowBalloonTip(4000);
            }
            catch (Exception exception)
            {
                LogService.Error("balloon failed", exception);
            }
        });
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;

        SynchronizationContext? context = trayContext;
        if (context == null)
        {
            return;
        }

        try
        {
            context.Post(delegate
            {
                try
                {
                    if (notifyIcon != null)
                    {
                        notifyIcon.Visible = false;
                        notifyIcon.Dispose();
                        notifyIcon = null;
                    }
                }
                catch (Exception exception)
                {
                    LogService.Error("tray icon dispose failed", exception);
                }
                Forms.Application.ExitThread();
            }, null);
            Thread.Sleep(150);
        }
        catch (Exception exception)
        {
            LogService.Error("tray shutdown failed", exception);
        }
    }

    // ── Tray thread ──

    private void TrayThreadMain()
    {
        try
        {
            Forms.Application.EnableVisualStyles();
            Forms.Application.SetCompatibleTextRenderingDefault(false);
            Forms.Application.Idle += OnApplicationIdle;
            Forms.Application.Run(new Forms.ApplicationContext());
        }
        catch (Exception exception)
        {
            LogService.Error("tray message loop failed", exception);
        }
    }

    private void OnApplicationIdle(object? sender, EventArgs eventArguments)
    {
        if (trayContext != null)
        {
            return;
        }

        Forms.Application.Idle -= OnApplicationIdle;
        trayContext = SynchronizationContext.Current;
        CreateNotifyIcon();
        RebuildMenuOnTrayThread();
        readySignal.Set();
    }

    private void CreateNotifyIcon()
    {
        try
        {
            notifyIcon = new Forms.NotifyIcon();
            notifyIcon.Icon = LoadIcon();
            notifyIcon.Text = "Equalizer APO Profile Switcher";
            notifyIcon.DoubleClick += OnTrayIconDoubleClick;
            notifyIcon.Visible = false;
            LogService.Info("tray icon created");
        }
        catch (Exception exception)
        {
            LogService.Error("tray icon could not be created", exception);
            notifyIcon = null;
        }
    }

    private Drawing.Icon LoadIcon()
    {
        if (iconBytes != null && iconBytes.Length > 0)
        {
            try
            {
                using (MemoryStream stream = new MemoryStream(iconBytes))
                {
                    return new Drawing.Icon(stream);
                }
            }
            catch (Exception exception)
            {
                LogService.Error("embedded icon could not be read", exception);
            }
        }

        try
        {
            string? executablePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(executablePath))
            {
                Drawing.Icon? extractedIcon = Drawing.Icon.ExtractAssociatedIcon(executablePath);
                if (extractedIcon != null)
                {
                    return extractedIcon;
                }
            }
        }
        catch (Exception exception)
        {
            LogService.Error("icon could not be extracted from the executable", exception);
        }

        return Drawing.SystemIcons.Application;
    }

    private void OnMemoryTrimMenuClick(object? sender, EventArgs eventArguments)
    {
        EventHandler? handler = MemoryTrimRequested;
        if (handler != null)
        {
            handler(this, EventArgs.Empty);
        }
    }

    private void RebuildMenuOnTrayThread()
    {
        if (notifyIcon == null || disposed)
        {
            return;
        }

        try
        {
            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
            menu.ShowImageMargin = false;

            Forms.ToolStripMenuItem showItem = new Forms.ToolStripMenuItem("Show profiles");
            showItem.Click += OnShowMenuClick;
            menu.Items.Add(showItem);

            Forms.ToolStripMenuItem settingsItem = new Forms.ToolStripMenuItem("Settings...");
            settingsItem.Click += OnSettingsMenuClick;
            menu.Items.Add(settingsItem);

            menu.Items.Add(new Forms.ToolStripSeparator());

            if (lastProfiles.Count == 0)
            {
                Forms.ToolStripMenuItem emptyItem = new Forms.ToolStripMenuItem("No presets found");
                emptyItem.Enabled = false;
                menu.Items.Add(emptyItem);
            }
            else
            {
                foreach (ProfileDefinition profile in lastProfiles)
                {
                    string label = string.IsNullOrEmpty(profile.HotkeyLabel)
                        ? profile.Name
                        : profile.HotkeyLabel + "   " + profile.Name;
                    Forms.ToolStripMenuItem profileItem = new Forms.ToolStripMenuItem(label);
                    profileItem.Checked = string.Equals(profile.Name, lastActiveProfileName, StringComparison.OrdinalIgnoreCase);
                    string profileName = profile.Name;
                    profileItem.Click += delegate { RaiseProfileRequested(profileName); };
                    menu.Items.Add(profileItem);
                }
            }

            menu.Items.Add(new Forms.ToolStripSeparator());

            Forms.ToolStripMenuItem editorItem = new Forms.ToolStripMenuItem("Open Equalizer APO editor");
            editorItem.Click += OnOpenEditorMenuClick;
            menu.Items.Add(editorItem);

            Forms.ToolStripMenuItem configuratorItem = new Forms.ToolStripMenuItem("Open Equalizer APO configurator");
            configuratorItem.Click += OnOpenConfiguratorMenuClick;
            menu.Items.Add(configuratorItem);

            menu.Items.Add(new Forms.ToolStripSeparator());

            Forms.ToolStripMenuItem autostartItem = new Forms.ToolStripMenuItem("Run on Windows login");
            autostartItem.Checked = lastAutostartEnabled;
            autostartItem.Click += OnAutostartMenuClick;
            menu.Items.Add(autostartItem);

            Forms.ToolStripMenuItem memoryItem = new Forms.ToolStripMenuItem("Free memory now");
            memoryItem.Click += OnMemoryTrimMenuClick;
            menu.Items.Add(memoryItem);

            Forms.ToolStripMenuItem reloadItem = new Forms.ToolStripMenuItem("Reload presets");
            reloadItem.Click += OnReloadMenuClick;
            menu.Items.Add(reloadItem);

            menu.Items.Add(new Forms.ToolStripSeparator());

            Forms.ToolStripMenuItem exitItem = new Forms.ToolStripMenuItem("Exit");
            exitItem.Click += OnExitMenuClick;
            menu.Items.Add(exitItem);

            Forms.ContextMenuStrip? previousMenu = notifyIcon.ContextMenuStrip;
            notifyIcon.ContextMenuStrip = menu;
            if (previousMenu != null)
            {
                previousMenu.Dispose();
            }
        }
        catch (Exception exception)
        {
            LogService.Error("tray menu could not be rebuilt", exception);
        }
    }

    private void Post(Action action)
    {
        SynchronizationContext? context = trayContext;
        if (context == null)
        {
            return;
        }
        try
        {
            context.Post(delegate
            {
                try
                {
                    action();
                }
                catch (Exception exception)
                {
                    LogService.Error("tray update failed", exception);
                }
            }, null);
        }
        catch (Exception exception)
        {
            LogService.Error("tray update could not be queued", exception);
        }
    }

    // ── Menu handlers (tray thread) ──

    private void OnTrayIconDoubleClick(object? sender, EventArgs eventArguments)
    {
        Raise(ShowRequested);
    }

    private void OnShowMenuClick(object? sender, EventArgs eventArguments)
    {
        Raise(ShowRequested);
    }

    private void OnSettingsMenuClick(object? sender, EventArgs eventArguments)
    {
        Raise(SettingsRequested);
    }

    private void OnReloadMenuClick(object? sender, EventArgs eventArguments)
    {
        Raise(ReloadRequested);
    }

    private void OnOpenEditorMenuClick(object? sender, EventArgs eventArguments)
    {
        Raise(OpenEditorRequested);
    }

    private void OnOpenConfiguratorMenuClick(object? sender, EventArgs eventArguments)
    {
        Raise(OpenConfiguratorRequested);
    }

    private void OnAutostartMenuClick(object? sender, EventArgs eventArguments)
    {
        Raise(AutostartToggleRequested);
    }

    private void OnExitMenuClick(object? sender, EventArgs eventArguments)
    {
        Raise(ExitRequested);
    }

    private void RaiseProfileRequested(string profileName)
    {
        EventHandler<string>? handler = ProfileRequested;
        if (handler != null)
        {
            handler(this, profileName);
        }
    }

    private void Raise(EventHandler? handler)
    {
        if (handler != null)
        {
            handler(this, EventArgs.Empty);
        }
    }

    private static string Truncate(string text, int maximumLength)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maximumLength)
        {
            return text;
        }
        return text.Substring(0, maximumLength);
    }
}
