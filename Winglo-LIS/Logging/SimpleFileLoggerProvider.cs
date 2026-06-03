using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace WingloLIS.Logging;

public sealed class SimpleFileLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentDictionary<string, SimpleFileLogger> loggers = new(StringComparer.OrdinalIgnoreCase);
    private readonly string directoryPath;
    private readonly LogLevel minimumLevel;
    private bool disposed;

    public SimpleFileLoggerProvider(string directoryPath, LogLevel minimumLevel)
    {
        this.directoryPath = directoryPath;
        this.minimumLevel = minimumLevel;
    }

    public ILogger CreateLogger(string categoryName)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return loggers.GetOrAdd(categoryName, name => new SimpleFileLogger(name, directoryPath, minimumLevel));
    }

    public void Dispose()
    {
        disposed = true;
        loggers.Clear();
    }

    private sealed class SimpleFileLogger : ILogger
    {
        private static readonly object WriteLock = new();
        private readonly string category;
        private readonly string directoryPath;
        private readonly LogLevel minimumLevel;

        public SimpleFileLogger(string category, string directoryPath, LogLevel minimumLevel)
        {
            this.category = category;
            this.directoryPath = directoryPath;
            this.minimumLevel = minimumLevel;
        }

        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            return NullScope.Instance;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel != LogLevel.None && logLevel >= minimumLevel;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            string message = formatter(state, exception);
            if (string.IsNullOrWhiteSpace(message) && exception is null)
            {
                return;
            }

            string line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{logLevel}] {category}: {message}";
            if (exception is not null)
            {
                line += $"{Environment.NewLine}{exception}";
            }

            string fileName = $"winglo-lis-{DateTime.Now:yyyy-MM-dd}.log";
            string filePath = Path.Combine(directoryPath, fileName);

            lock (WriteLock)
            {
                Directory.CreateDirectory(directoryPath);
                File.AppendAllText(filePath, line + Environment.NewLine);
            }
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static NullScope Instance { get; } = new();
        public void Dispose()
        {
        }
    }
}
