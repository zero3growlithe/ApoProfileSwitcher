using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using ApoProfileSwitcher.Models;

namespace ApoProfileSwitcher.Services;

/// <summary>
/// Finds the Equalizer APO installation behind the configured config path and starts its own tools
/// (the Configuration Editor and the Configurator), instead of reimplementing them.
/// </summary>
public static class EqualizerApoLauncher
{
    public const string EditorFileName = "Editor.exe";
    public const string ConfiguratorFileName = "Configurator.exe";

    public static List<string> GetCandidateConfigPaths()
    {
        List<string> candidates = new List<string>();
        AddCandidate(candidates, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        AddCandidate(candidates, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        AddCandidate(candidates, Environment.GetEnvironmentVariable("ProgramW6432") ?? string.Empty);
        AddCandidate(candidates, Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? string.Empty);
        return candidates;
    }

    /// <summary>The first config.txt that exists on this machine, otherwise the default install path.</summary>
    public static string DetectConfigPath()
    {
        List<string> candidates = GetCandidateConfigPaths();
        foreach (string candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate))
                {
                    LogService.Info("detected Equalizer APO config: " + candidate);
                    return candidate;
                }
            }
            catch (Exception)
            {
                // try the next candidate
            }
        }
        return AppSettings.DefaultConfigPath;
    }

    public static string? ResolveInstallFolder(string configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath))
        {
            return null;
        }

        try
        {
            // config.txt lives in <install>\config
            string? configFolder = Path.GetDirectoryName(configPath);
            if (string.IsNullOrEmpty(configFolder))
            {
                return null;
            }

            string? installFolder = Path.GetDirectoryName(configFolder);
            if (!string.IsNullOrEmpty(installFolder) && HasAnyTool(installFolder))
            {
                return installFolder;
            }
            if (HasAnyTool(configFolder))
            {
                return configFolder;
            }
            return installFolder;
        }
        catch (Exception exception)
        {
            LogService.Error("could not resolve the Equalizer APO install folder", exception);
            return null;
        }
    }

    public static bool OpenEditor(string configPath, out string error)
    {
        return OpenTool(configPath, EditorFileName, out error);
    }

    public static bool OpenConfigurator(string configPath, out string error)
    {
        return OpenTool(configPath, ConfiguratorFileName, out error);
    }

    public static bool OpenInExplorer(string path, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Nothing to open.";
            return false;
        }
        try
        {
            ProcessStartInfo startInfo = new ProcessStartInfo("explorer.exe");
            startInfo.Arguments = "\"" + path + "\"";
            startInfo.UseShellExecute = true;
            Process.Start(startInfo);
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            LogService.Error("could not open Explorer on " + path, exception);
            return false;
        }
    }

    private static bool OpenTool(string configPath, string fileName, out string error)
    {
        error = string.Empty;

        string? installFolder = ResolveInstallFolder(configPath);
        if (string.IsNullOrEmpty(installFolder))
        {
            error = "The Equalizer APO folder could not be derived from the config path (" + configPath + ").";
            return false;
        }

        string toolPath = Path.Combine(installFolder, fileName);
        if (!File.Exists(toolPath))
        {
            error = "Not found: " + toolPath;
            return false;
        }

        try
        {
            ProcessStartInfo startInfo = new ProcessStartInfo(toolPath);
            startInfo.UseShellExecute = true;
            startInfo.WorkingDirectory = installFolder;
            Process.Start(startInfo);
            LogService.Info("started " + toolPath);
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            LogService.Error("could not start " + toolPath, exception);
            return false;
        }
    }

    private static bool HasAnyTool(string folderPath)
    {
        try
        {
            return File.Exists(Path.Combine(folderPath, EditorFileName))
                || File.Exists(Path.Combine(folderPath, ConfiguratorFileName));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void AddCandidate(List<string> candidates, string programFilesRoot)
    {
        if (string.IsNullOrWhiteSpace(programFilesRoot))
        {
            return;
        }
        string candidate = Path.Combine(programFilesRoot, "EqualizerAPO", "config", "config.txt");
        if (!candidates.Contains(candidate))
        {
            candidates.Add(candidate);
        }
    }
}
