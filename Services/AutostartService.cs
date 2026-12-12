using System;
using System.Diagnostics;
using Microsoft.Win32;

namespace ApoProfileSwitcher.Services;

/// <summary>
/// Launching at logon has to happen WITHOUT a UAC prompt, and the app needs admin rights to write
/// into Program Files. A scheduled task with /RL HIGHEST does exactly that; the Run key is only the
/// fallback when task creation fails (it then prompts once per logon).
/// </summary>
public static class AutostartService
{
    private const string TaskName = "ApoProfileSwitcher";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ApoProfileSwitcher";

    public static bool IsEnabled()
    {
        if (IsScheduledTaskPresent())
        {
            return true;
        }
        return IsRunValuePresent();
    }

    public static bool SetEnabled(bool enabled, out string message)
    {
        message = string.Empty;

        string executablePath = Environment.ProcessPath ?? string.Empty;
        if (string.IsNullOrEmpty(executablePath))
        {
            message = "The executable path could not be resolved.";
            return false;
        }

        if (!enabled)
        {
            DeleteScheduledTask(out string taskError);
            DeleteRunValue();
            if (IsEnabled())
            {
                message = "Could not remove the autostart entry. " + taskError;
                return false;
            }
            message = "Autostart removed.";
            return true;
        }

        if (CreateScheduledTask(executablePath, out string createError))
        {
            DeleteRunValue();
            message = "Autostart added as a scheduled task (runs elevated at logon, no UAC prompt).";
            return true;
        }

        if (CreateRunValue(executablePath))
        {
            message = "Scheduled task creation failed (" + createError + "), so the Run key was used instead. Windows will show a UAC prompt at logon.";
            return true;
        }

        message = "Autostart could not be configured: " + createError;
        return false;
    }

    private static bool IsScheduledTaskPresent()
    {
        string queryOutput;
        return RunSchtasks(new string[] { "/Query", "/TN", TaskName }, out queryOutput);
    }

    private static bool CreateScheduledTask(string executablePath, out string error)
    {
        // No switch: the app decides at logon from its own "start hidden in the tray" setting. The
        // "--tray" flag is still understood for entries written by an older version.
        string command = "\"" + executablePath + "\"";
        bool created = RunSchtasks(
            new string[] { "/Create", "/TN", TaskName, "/TR", command, "/SC", "ONLOGON", "/RL", "HIGHEST", "/F" },
            out string output);
        error = created ? string.Empty : output.Trim();
        return created;
    }

    private static void DeleteScheduledTask(out string error)
    {
        error = string.Empty;
        if (!RunSchtasks(new string[] { "/Delete", "/TN", TaskName, "/F" }, out string output))
        {
            error = output.Trim();
        }
    }

    private static bool RunSchtasks(string[] arguments, out string output)
    {
        output = string.Empty;
        try
        {
            ProcessStartInfo startInfo = new ProcessStartInfo("schtasks.exe");
            startInfo.UseShellExecute = false;
            startInfo.CreateNoWindow = true;
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardError = true;
            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using (Process? process = Process.Start(startInfo))
            {
                if (process == null)
                {
                    output = "schtasks.exe could not be started.";
                    return false;
                }
                string standardOutput = process.StandardOutput.ReadToEnd();
                string standardError = process.StandardError.ReadToEnd();
                process.WaitForExit(15000);
                output = standardOutput + standardError;
                return process.HasExited && process.ExitCode == 0;
            }
        }
        catch (Exception exception)
        {
            output = exception.Message;
            return false;
        }
    }

    private static bool IsRunValuePresent()
    {
        try
        {
            using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
            {
                if (key == null)
                {
                    return false;
                }
                object? value = key.GetValue(RunValueName);
                return value != null;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool CreateRunValue(string executablePath)
    {
        try
        {
            using (RegistryKey? key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true))
            {
                if (key == null)
                {
                    return false;
                }
                key.SetValue(RunValueName, "\"" + executablePath + "\"");
                return true;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void DeleteRunValue()
    {
        try
        {
            using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (key == null)
                {
                    return;
                }
                if (key.GetValue(RunValueName) != null)
                {
                    key.DeleteValue(RunValueName, false);
                }
            }
        }
        catch (Exception)
        {
            // nothing to clean up
        }
    }

    public static string DescribeStartupMode()
    {
        if (IsScheduledTaskPresent())
        {
            return "scheduled task (elevated, no prompt)";
        }
        if (IsRunValuePresent())
        {
            return "Run key (UAC prompt at logon)";
        }
        return "not configured";
    }
}
