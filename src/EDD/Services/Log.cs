namespace EDD.Services;

/// <summary>
/// 极简日志：写到 %APPDATA%\EDD\edd.log，超过 512 KB 时自动截断保留尾部 256 KB。
/// 托盘/任务栏这类功能出问题时用户看不到异常，必须落盘才能排查。
/// </summary>
public static class Log
{
    private const long MaxBytes = 512 * 1024;
    private const int KeepBytes = 256 * 1024;

    private static readonly object Gate = new();
    private static readonly string LogPath = Path.Combine(Model.AppConfig.ConfigDirectory, "edd.log");
    private static int _writesSinceCheck;

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Model.AppConfig.ConfigDirectory);
                if (_writesSinceCheck == 0 || ++_writesSinceCheck >= 100)
                {
                    _writesSinceCheck = 1;
                    TrimIfOversized();
                }

                File.AppendAllText(LogPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // 日志失败不能影响主流程
        }
    }

    public static void Error(string where, Exception ex) =>
        Write($"[ERROR] {where}: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}");

    private static void TrimIfOversized()
    {
        var info = new FileInfo(LogPath);
        if (!info.Exists || info.Length <= MaxBytes) return;

        using var fs = new FileStream(LogPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        if (fs.Length <= MaxBytes) return;

        fs.Seek(-KeepBytes, SeekOrigin.End);
        var tail = new byte[KeepBytes];
        var read = fs.Read(tail, 0, tail.Length);
        var start = Array.IndexOf(tail, (byte)'\n', 0, read);
        var offset = start >= 0 && start + 1 < read ? start + 1 : 0;

        fs.SetLength(0);
        fs.Seek(0, SeekOrigin.Begin);
        fs.Write(tail, offset, read - offset);
    }
}
