using System;
using System.Collections.Generic;
using ApoProfileSwitcher.Models;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ApoProfileSwitcher.Services;

public sealed class TrayService : IDisposable
{
    private const int MaximumTooltipLength = 63;

    private Forms.NotifyIcon? notifyIcon;
    private bool disposed;

    public event EventHandler? ShowRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? ReloadRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler<string>? ProfileRequested;

    public void EnsureCreated()
    {
        if (notifyIcon != null)
        {
            return;
        }

        notifyIcon = new Forms.NotifyIcon();
        notifyIcon.Icon = LoadApplicationIcon();
        notifyIcon.Text = "Equalizer APO Profile Switcher";
        notifyIcon.Visible = true;
        notifyIcon.DoubleClick += OnTrayIconDoubleClick;
    }

    public void SetVisible(bool visible)
    {
        if (visible)
        {
            EnsureCreated();
            return;
        }
        if (notifyIcon != null)
        {
            notifyIcon.Visible = false;
        }
    }

    public void RebuildMenu(IReadOnlyList<ProfileDefinition> profiles, string activeProfileName)
    {
        if (notifyIcon == null)
        {
            return;
        }

        Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
        menu.ShowImageMargin = false;

        Forms.ToolStripMenuItem showItem = new Forms.ToolStripMenuItem("Show profiles");
        showItem.Click += OnShowMenuClick;
        menu.Items.Add(showItem);

        Forms.ToolStripMenuItem settingsItem = new Forms.ToolStripMenuItem("Settings...");
        settingsItem.Click += OnSettingsMenuClick;
        menu.Items.Add(settingsItem);

        menu.Items.Add(new Forms.ToolStripSeparator());

        if (profiles.Count == 0)
        {
            Forms.ToolStripMenuItem emptyItem = new Forms.ToolStripMenuItem("No presets found");
            emptyItem.Enabled = false;
            menu.Items.Add(emptyItem);
        }
        else
        {
            foreach (ProfileDefinition profile in profiles)
            {
                string label = string.IsNullOrEmpty(profile.HotkeyLabel) ? profile.Name : profile.HotkeyLabel + "   " + profile.Name;
                Forms.ToolStripMenuItem profileItem = new Forms.ToolStripMenuItem(label);
                profileItem.Checked = string.Equals(profile.Name, activeProfileName, StringComparison.OrdinalIgnoreCase);
                string profileName = profile.Name;
                profileItem.Click += delegate { OnProfileMenuClick(profileName); };
                menu.Items.Add(profileItem);
            }
        }

        menu.Items.Add(new Forms.ToolStripSeparator());

        Forms.ToolStripMenuItem reloadItem = new Forms.ToolStripMenuItem("Reload presets");
        reloadItem.Click += OnReloadMenuClick;
        menu.Items.Add(reloadItem);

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

    public void UpdateTooltip(string activeProfileName, string deviceName)
    {
        if (notifyIcon == null)
        {
            return;
        }

        string tooltip = "APO Profile Switcher";
        if (!string.IsNullOrEmpty(activeProfileName))
        {
            tooltip = tooltip + " · " + activeProfileName;
        }
        if (!string.IsNullOrEmpty(deviceName))
        {
            tooltip = tooltip + " · " + deviceName;
        }
        notifyIcon.Text = Truncate(tooltip, MaximumTooltipLength);
    }

    public void ShowBalloon(string title, string message)
    {
        if (notifyIcon == null)
        {
            return;
        }
        try
        {
            notifyIcon.BalloonTipTitle = title;
            notifyIcon.BalloonTipText = message;
            notifyIcon.ShowBalloonTip(4000);
        }
        catch (Exception)
        {
            // a refused balloon is cosmetic
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;

        if (notifyIcon != null)
        {
            notifyIcon.Visible = false;
            notifyIcon.DoubleClick -= OnTrayIconDoubleClick;
            if (notifyIcon.ContextMenuStrip != null)
            {
                notifyIcon.ContextMenuStrip.Dispose();
                notifyIcon.ContextMenuStrip = null;
            }
            notifyIcon.Dispose();
            notifyIcon = null;
        }
    }

    private void OnTrayIconDoubleClick(object? sender, EventArgs e)
    {
        Raise(ShowRequested);
    }

    private void OnShowMenuClick(object? sender, EventArgs e)
    {
        Raise(ShowRequested);
    }

    private void OnSettingsMenuClick(object? sender, EventArgs e)
    {
        Raise(SettingsRequested);
    }

    private void OnReloadMenuClick(object? sender, EventArgs e)
    {
        Raise(ReloadRequested);
    }

    private void OnExitMenuClick(object? sender, EventArgs e)
    {
        Raise(ExitRequested);
    }

    private void OnProfileMenuClick(string profileName)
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

    private static Drawing.Icon LoadApplicationIcon()
    {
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
        catch (Exception)
        {
            // fall back to the stock icon below
        }
        return Drawing.SystemIcons.Application;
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
