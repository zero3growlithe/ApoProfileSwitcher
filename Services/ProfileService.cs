using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ApoProfileSwitcher.Models;

namespace ApoProfileSwitcher.Services;

public static class ProfileService
{
    public const string PresetFilePattern = "*.txt";
    private const int MaximumPresetsWithHotkey = 36;

    /// <summary>
    /// Reads every .txt file from the preset folder and gives the first 36 of them a hotkey
    /// (1-9, 0, then A-Z) in natural name order.
    /// </summary>
    public static List<ProfileDefinition> LoadProfiles(string folderPath, out string? error)
    {
        error = null;
        List<ProfileDefinition> profiles = new List<ProfileDefinition>();

        if (string.IsNullOrWhiteSpace(folderPath))
        {
            error = "No preset folder is configured.";
            return profiles;
        }

        try
        {
            if (!Directory.Exists(folderPath))
            {
                error = "Preset folder does not exist: " + folderPath;
                return profiles;
            }

            List<string> filePaths = new List<string>(Directory.GetFiles(folderPath, PresetFilePattern, SearchOption.TopDirectoryOnly));
            filePaths.Sort(NaturalNameComparer.Instance);

            for (int index = 0; index < filePaths.Count; index++)
            {
                string filePath = filePaths[index];
                ProfileDefinition profile = new ProfileDefinition();
                profile.Name = Path.GetFileNameWithoutExtension(filePath);
                profile.FilePath = filePath;
                profile.HotkeyLabel = index < MaximumPresetsWithHotkey ? GetHotkeyLabel(index) : string.Empty;
                profile.NormalizedContent = NormalizeContent(ReadTextSafely(filePath));
                profiles.Add(profile);
            }
        }
        catch (Exception exception)
        {
            error = "Could not read the preset folder: " + exception.Message;
        }

        return profiles;
    }

    public static string GetHotkeyLabel(int index)
    {
        if (index < 0 || index >= MaximumPresetsWithHotkey)
        {
            return string.Empty;
        }
        if (index < 9)
        {
            return ((char)('1' + index)).ToString();
        }
        if (index == 9)
        {
            return "0";
        }
        return ((char)('A' + (index - 10))).ToString();
    }

    /// <summary>
    /// Works out which preset the Equalizer APO config currently holds by comparing contents.
    /// Returns null when nothing matches (the file was edited by hand, or by another tool).
    /// </summary>
    public static string? DetermineActiveProfile(string configPath, IReadOnlyList<ProfileDefinition> profiles)
    {
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            return null;
        }

        string normalizedConfig;
        try
        {
            normalizedConfig = NormalizeContent(File.ReadAllText(configPath));
        }
        catch (Exception)
        {
            return null;
        }

        foreach (ProfileDefinition profile in profiles)
        {
            if (string.Equals(profile.NormalizedContent, normalizedConfig, StringComparison.Ordinal))
            {
                return profile.Name;
            }
        }
        return null;
    }

    /// <summary>
    /// Replaces the Equalizer APO config with the preset contents. The previous config is copied
    /// into the backups folder first, and the write is retried because Equalizer APO reloads the
    /// file on change and the editor may hold it open for a moment.
    /// </summary>
    public static bool ApplyProfile(ProfileDefinition profile, string configPath, string backupsFolder, out string error)
    {
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(configPath))
        {
            error = "The Equalizer APO config path is empty.";
            return false;
        }

        byte[] content;
        try
        {
            content = File.ReadAllBytes(profile.FilePath);
        }
        catch (Exception exception)
        {
            error = "Could not read the preset '" + profile.Name + "': " + exception.Message;
            return false;
        }

        try
        {
            string? directoryPath = Path.GetDirectoryName(configPath);
            if (!string.IsNullOrEmpty(directoryPath) && !Directory.Exists(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }
        }
        catch (Exception exception)
        {
            error = "The Equalizer APO config folder is not reachable: " + exception.Message;
            return false;
        }

        CreateBackup(configPath, backupsFolder);
        ClearReadOnlyAttribute(configPath);

        Exception? lastError = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                File.WriteAllBytes(configPath, content);
                return true;
            }
            catch (UnauthorizedAccessException exception)
            {
                lastError = exception;
                break;
            }
            catch (IOException exception)
            {
                lastError = exception;
                Thread.Sleep(140);
            }
        }

        error = lastError == null ? "unknown write failure" : lastError.Message;
        if (lastError is UnauthorizedAccessException)
        {
            error = error + " (run the application as administrator)";
        }
        return false;
    }

    public static string NormalizeContent(string text)
    {
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        List<string> kept = new List<string>();
        foreach (string line in lines)
        {
            kept.Add(line.TrimEnd());
        }
        while (kept.Count > 0 && kept[kept.Count - 1].Length == 0)
        {
            kept.RemoveAt(kept.Count - 1);
        }
        return string.Join("\n", kept);
    }

    private static string ReadTextSafely(string filePath)
    {
        try
        {
            return File.ReadAllText(filePath);
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static void CreateBackup(string configPath, string backupsFolder)
    {
        try
        {
            if (!File.Exists(configPath) || string.IsNullOrWhiteSpace(backupsFolder))
            {
                return;
            }
            Directory.CreateDirectory(backupsFolder);
            string backupName = "config-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".txt";
            File.Copy(configPath, Path.Combine(backupsFolder, backupName), true);
            PruneBackups(backupsFolder, 20);
        }
        catch (Exception)
        {
            // a missing backup must never block the switch
        }
    }

    private static void PruneBackups(string backupsFolder, int keepCount)
    {
        try
        {
            List<string> files = new List<string>(Directory.GetFiles(backupsFolder, "config-*.txt", SearchOption.TopDirectoryOnly));
            files.Sort(StringComparer.Ordinal);
            while (files.Count > keepCount)
            {
                File.Delete(files[0]);
                files.RemoveAt(0);
            }
        }
        catch (Exception)
        {
            // pruning is best effort
        }
    }

    private static void ClearReadOnlyAttribute(string configPath)
    {
        try
        {
            if (!File.Exists(configPath))
            {
                return;
            }
            FileAttributes attributes = File.GetAttributes(configPath);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(configPath, attributes & ~FileAttributes.ReadOnly);
            }
        }
        catch (Exception)
        {
            // the write attempt below reports the real problem
        }
    }

    /// <summary>Sorts "02 ..." before "10 ..." instead of lexicographically after it.</summary>
    private sealed class NaturalNameComparer : IComparer<string>
    {
        public static readonly NaturalNameComparer Instance = new NaturalNameComparer();

        public int Compare(string? first, string? second)
        {
            if (first == null && second == null)
            {
                return 0;
            }
            if (first == null)
            {
                return -1;
            }
            if (second == null)
            {
                return 1;
            }

            int firstIndex = 0;
            int secondIndex = 0;
            while (firstIndex < first.Length && secondIndex < second.Length)
            {
                char firstCharacter = first[firstIndex];
                char secondCharacter = second[secondIndex];

                if (char.IsDigit(firstCharacter) && char.IsDigit(secondCharacter))
                {
                    int firstNumberStart = firstIndex;
                    int secondNumberStart = secondIndex;
                    while (firstIndex < first.Length && char.IsDigit(first[firstIndex]))
                    {
                        firstIndex++;
                    }
                    while (secondIndex < second.Length && char.IsDigit(second[secondIndex]))
                    {
                        secondIndex++;
                    }
                    string firstNumber = first.Substring(firstNumberStart, firstIndex - firstNumberStart);
                    string secondNumber = second.Substring(secondNumberStart, secondIndex - secondNumberStart);
                    if (firstNumber.Length != secondNumber.Length)
                    {
                        return firstNumber.Length - secondNumber.Length;
                    }
                    int numberComparison = string.CompareOrdinal(firstNumber, secondNumber);
                    if (numberComparison != 0)
                    {
                        return numberComparison;
                    }
                    continue;
                }

                int characterComparison = char.ToUpperInvariant(firstCharacter).CompareTo(char.ToUpperInvariant(secondCharacter));
                if (characterComparison != 0)
                {
                    return characterComparison;
                }
                firstIndex++;
                secondIndex++;
            }

            return (first.Length - firstIndex) - (second.Length - secondIndex);
        }
    }
}
