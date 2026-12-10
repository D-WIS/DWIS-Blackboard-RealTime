using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DWIS.RealTime.Core.Security;

/// <summary>
/// Reloads a settings file while the process runs (decision D-88): every period the file's last write time and size
/// are compared with what was last seen, a changed file is handed whole to the apply action, and a file that cannot be
/// applied (unreadable, not parsable) is logged as a warning and the one in force kept, as is a file that went missing.
/// A poll, not a file watcher: a watcher does not fire for a bind mount from a Windows host.
/// </summary>
public sealed partial class FileReloader : IDisposable
{
    /// <summary>How often the file is looked at unless the caller says otherwise.</summary>
    public static readonly TimeSpan DefaultPeriod = TimeSpan.FromSeconds(2);

    private readonly string _path;
    private readonly Action<string> _apply;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private (DateTime Written, long Length) _seen;
    private int _reloads;

    /// <summary>
    /// Starts watching <paramref name="path"/> as it is now; <paramref name="apply"/> gets the path every time the file
    /// changes and may throw, which keeps what is in force.
    /// </summary>
    public FileReloader(string path, Action<string> apply, TimeSpan? period = null, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(apply);
        _path = path;
        _apply = apply;
        _logger = logger ?? NullLogger<FileReloader>.Instance;
        _seen = Stamp(path);
        var every = period ?? DefaultPeriod;
        _loop = every > TimeSpan.Zero ? Task.Run(() => LoopAsync(every)) : Task.CompletedTask;
    }

    /// <summary>How many times the file was applied since the start.</summary>
    public int Reloads => Volatile.Read(ref _reloads);

    /// <summary>Looks at the file now: what the loop does every period.</summary>
    public void Check()
    {
        var stamp = Stamp(_path);
        if (stamp == _seen)
        {
            return;
        }
        _seen = stamp; // a file that fails is reported once, not every period
        if (stamp.Length < 0)
        {
            Log.Missing(_logger, _path);
            return;
        }
        try
        {
            _apply(_path);
            Interlocked.Increment(ref _reloads);
            Log.Reloaded(_logger, _path);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Kept(_logger, _path, e.Message);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
            // the loop ends on the cancellation
        }
        _stop.Dispose();
    }

    private static (DateTime Written, long Length) Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : (DateTime.MinValue, -1);
    }

    private async Task LoopAsync(TimeSpan period)
    {
        using var timer = new PeriodicTimer(period);
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                Check();
            }
        }
        catch (OperationCanceledException)
        {
            // stopped
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "The file {Path} changed and was reloaded")]
        public static partial void Reloaded(ILogger logger, string path);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The file {Path} changed but could not be applied, the one in force is kept: {Reason}")]
        public static partial void Kept(ILogger logger, string path, string reason);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The file {Path} is gone, the one in force is kept")]
        public static partial void Missing(ILogger logger, string path);
    }
}
