using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Campuchia;

internal sealed class JsonFileLogOptions
{
    public LogLevel MinimumLevel { get; set; } = LogLevel.Warning;
}

internal sealed class JsonFileLoggerProvider(string directory, IOptionsMonitor<JsonFileLogOptions> options,
    TimeProvider clock) : ILoggerProvider
{
    private readonly object writeLock = new();

    private bool reportedWriteFailure;


    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }


    private bool IsEnabled(LogLevel level) => level != LogLevel.None && level >= options.CurrentValue.MinimumLevel;

    private void Write(string category, LogLevel level, EventId eventId, string message, Exception? error)
    {
        var timestamp = clock.GetUtcNow();

        var path = Path.Combine(directory, FormattableString.Invariant($"campuchia-{timestamp:yyyy-MM-dd}.jsonl"));

        var line = JsonSerializer.Serialize(new
        {
            timestamp,
            level = level.ToString(),
            category,
            eventId = eventId.Id,
            message,
            exceptionType = error?.GetType().FullName
        });

        lock (writeLock)
        {
            try
            {
                Directory.CreateDirectory(directory);

                File.AppendAllText(path, line + "\n");

                reportedWriteFailure = false;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                if (!reportedWriteFailure)
                    Console.Error.WriteLine("Could not write the Campuchia JSON log file. Check data directory permissions and disk space.");

                reportedWriteFailure = true;
            }
        }
    }


    private sealed class FileLogger(JsonFileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                provider.Write(category, logLevel, eventId, formatter(state, exception), exception);
        }
    }
}
