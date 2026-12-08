using System;
using System.IO;
using System.Text;

namespace FrogHub.Services;

public static class Logger
{
    private static readonly object Sync = new();
    private const long MaxLogBytes = 1024 * 1024;

    public static string LogFilePath =>
        Path.Combine(ConfigService.AppDataDirectory, "frog.log");

    public static void Info(string message) => Write("INFO", message, null);

    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Sync)
            {
                var dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > MaxLogBytes)
                {
                    var archive = LogFilePath + ".old";
                    File.Move(LogFilePath, archive, overwrite: true);
                }

                var sb = new StringBuilder();
                sb.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                  .Append(" [").Append(level).Append("] ")
                  .Append(message);
                if (ex is not null)
                {
                    sb.Append(" :: ").Append(ex);
                }
                sb.AppendLine();
                File.AppendAllText(LogFilePath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Never crash on logging.
        }
    }
}
