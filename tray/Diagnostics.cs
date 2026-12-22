namespace BloodBarTray;

/// <summary>崩溃日志：全局异常兜底与后台任务异常统一写到 %APPDATA%\BloodBarTray\crash.log</summary>
internal static class CrashLog
{
    public static string LogPath => Path.Combine(Storage.DataDir, "crash.log");

    public static void Write(string source, Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Storage.DataDir);
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}: {ex}\n";
            File.AppendAllText(LogPath, line);
            // 防止日志无限增长：超过 512KB 时轮换一份
            var info = new FileInfo(LogPath);
            if (info.Length > 512 * 1024)
            {
                FileCompat.MoveReplace(LogPath, LogPath + ".old");
            }
        }
        catch
        {
            // 日志写入失败不能再抛异常
        }
    }
}
