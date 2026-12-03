using System.Text;
using Microsoft.Extensions.Logging;

namespace TeklaMcp.Server;

/// <summary>
/// Minimal daily log file (%LOCALAPPDATA%\TeklaMcp\logs\tekla-mcp-yyyyMMdd.log) so problems can be traced after the
/// MCP client has closed. Logging must never break the server: write errors are swallowed.
/// </summary>
public sealed class FileLoggerProvider(string folder) : ILoggerProvider
{
    private readonly object _sync = new();

    /// <summary>TEKLA_MCP_LOG_DIR, else %LOCALAPPDATA%\TeklaMcp\logs; "off" disables the file log (null).</summary>
    public static string? DefaultFolder() =>
        Environment.GetEnvironmentVariable("TEKLA_MCP_LOG_DIR") is { Length: > 0 } dir
            ? (string.Equals(dir.Trim(), "off", StringComparison.OrdinalIgnoreCase) ? null : dir)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeklaMcp", "logs");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    /// <summary>Log lines cannot be forged by CR/LF inside drawing names or messages.</summary>
    internal static string OneLine(string message) => message.Replace("\r", "\\r").Replace("\n", "\\n");

    private void Write(string category, LogLevel level, string message, Exception? exception)
    {
        try
        {
            lock (_sync)
            {
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "tekla-mcp-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
                var sb = new StringBuilder()
                    .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ')
                    .Append(level.ToString().ToUpperInvariant()[..4]).Append(' ')
                    .Append(category).Append(": ").Append(OneLine(message));
                if (exception != null)
                {
                    sb.AppendLine().Append(exception);
                }

                File.AppendAllText(path, sb.AppendLine().ToString(), Encoding.UTF8);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging is best effort.
        }
    }

    private sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                owner.Write(category, logLevel, formatter(state, exception), exception);
            }
        }
    }
}
