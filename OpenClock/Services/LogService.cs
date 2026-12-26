namespace OpenClock.Services;

public sealed class LogService
{
    private readonly object _sync = new();
    private readonly string _logDir;

    public LogService(string? logDir = null)
    {
        _logDir = string.IsNullOrWhiteSpace(logDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenClock", "logs")
            : logDir;
    }

    public string LogDirectory => _logDir;

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message, Exception? ex = null)
    {
        var full = ex is null ? message : $"{message}{Environment.NewLine}{ex}";
        Write("ERROR", full);
    }

    private void Write(string level, string message)
    {
        try
        {
            lock (_sync)
            {
                Directory.CreateDirectory(_logDir);
                var path = Path.Combine(_logDir, $"openclock-{DateTime.Now:yyyyMMdd}.log");
                var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(path, line, System.Text.Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never crash the app.
        }
    }
}
