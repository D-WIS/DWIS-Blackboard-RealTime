using DWIS.RealTime.Core.Security;
using Microsoft.Extensions.Logging;

namespace DWIS.RealTime.Core.Tests;

/// <summary>Decision D-88: a settings file is reloaded while the process runs; a bad or missing new file keeps the one in force.</summary>
public sealed class FileReloaderTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dwis-realtime-tests", "reload-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public FileReloaderTests()
    {
        Directory.CreateDirectory(_folder);
        _path = Path.Combine(_folder, "users.json");
        File.WriteAllText(_path, "one");
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void A_changed_file_is_applied_once_and_an_unchanged_one_not_at_all()
    {
        var applied = new List<string>();
        using var reloader = new FileReloader(_path, p => applied.Add(File.ReadAllText(p)), period: TimeSpan.Zero);

        reloader.Check();
        applied.Should().BeEmpty("the file as it was at the start is in force already");

        Rewrite("two");
        reloader.Check();
        reloader.Check();
        applied.Should().Equal("two");
        reloader.Reloads.Should().Be(1);
    }

    [Fact]
    public void A_file_that_cannot_be_applied_keeps_the_one_in_force_and_is_reported_once()
    {
        var applied = new List<string>();
        var warnings = new List<string>();
        using var reloader = new FileReloader(_path, p => { var text = File.ReadAllText(p); if (text.Contains("bad", StringComparison.Ordinal)) { throw new InvalidOperationException("not a users file"); } applied.Add(text); }, period: TimeSpan.Zero, logger: new ListLogger(warnings));

        Rewrite("bad");
        reloader.Check();
        reloader.Check();
        applied.Should().BeEmpty();
        reloader.Reloads.Should().Be(0);
        warnings.Should().ContainSingle().Which.Should().Contain("could not be applied").And.Contain("not a users file");

        Rewrite("good");
        reloader.Check();
        applied.Should().Equal("good");
    }

    [Fact]
    public void A_file_that_goes_missing_keeps_the_one_in_force_and_its_return_is_applied()
    {
        var applied = new List<string>();
        using var reloader = new FileReloader(_path, p => applied.Add(File.ReadAllText(p)), period: TimeSpan.Zero);

        File.Delete(_path);
        reloader.Check();
        applied.Should().BeEmpty();

        Rewrite("back");
        reloader.Check();
        applied.Should().Equal("back");
    }

    [Fact]
    public async Task The_loop_looks_at_the_file_every_period()
    {
        var applied = 0;
        using var reloader = new FileReloader(_path, _ => Interlocked.Increment(ref applied), period: TimeSpan.FromMilliseconds(50));

        Rewrite("two");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref applied) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        applied.Should().Be(1);
    }

    /// <summary>A write that the stamp (last write time and size) sees as a change even on a coarse clock: a different length.</summary>
    private void Rewrite(string text)
    {
        File.WriteAllText(_path, text);
        File.SetLastWriteTimeUtc(_path, File.GetLastWriteTimeUtc(_path).AddSeconds(1));
    }

    private sealed class ListLogger(List<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) { lock (lines) { lines.Add(formatter(state, exception)); } }
        }
    }
}
