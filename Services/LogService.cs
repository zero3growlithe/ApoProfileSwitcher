using System;
using System.IO;
using System.Text;

namespace ApoProfileSwitcher.Services;

/// <summary>
/// Everything the application does that can fail writes a line here. The file lives next to
/// settings.json, so a user report of "it crashes" comes with a stack trace instead of a guess.
/// </summary>
public static class LogService
{
    private const long MaximumLogBytes = 262144;

    private static readonly object SyncRoot = new object();

    public static string LogFilePath
    {
        get { return Path.Combine(SettingsService.StorageFolderPath, "log.txt"); }
    }

    public static void Info(string message)
    {
        Write("INFO", message, null);
    }

    public static void Error(string message, Exception? exception)
    {
        Write("ERROR", message, exception);
    }

    private static void Write(string level, string message, Exception? exception)
    {
        lock (SyncRoot)
        {
            try
            {
                Directory.CreateDirectory(SettingsService.StorageFolderPath);
                RotateIfNeeded();

                StringBuilder line = new StringBuilder();
                line.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                line.Append(" [").Append(level).Append("] ");
                line.Append(message);
                if (exception != null)
                {
                    line.Append(" :: ").Append(exception.GetType().Name).Append(": ").Append(exception.Message);
                    line.Append(Environment.NewLine).Append(exception.ToString());
                }
                File.AppendAllText(LogFilePath, line.ToString() + Environment.NewLine);
            }
            catch (Exception)
            {
                // logging must never be the reason something fails
            }
        }
    }

    private static void RotateIfNeeded()
    {
        try
        {
            FileInfo info = new FileInfo(LogFilePath);
            if (info.Exists && info.Length > MaximumLogBytes)
            {
                File.WriteAllText(LogFilePath, string.Empty);
            }
        }
        catch (Exception)
        {
            // rotation is cosmetic
        }
    }
}
