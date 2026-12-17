using FirebirdTraceAnalyzer.Services;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Crash-отчёты: парсинг шапки, санитизация многострочных сообщений, потолок на количество,
/// устойчивость к битым файлам и недоступной папке. Ни один метод не должен бросать.
/// </summary>
public sealed class CrashReportStoreTests
{
    private static string FakeLog => Path.Combine(Path.GetTempPath(), "fta-crash-tests", "app.log");

    private static Exception SampleException(string message) => new InvalidOperationException(message);

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fta-crash-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Write_CreatesParseableReport()
    {
        var store = new CrashReportStore(TempDir());
        var logPath = Path.Combine(Path.GetTempPath(), "app.log");

        Assert.True(store.Write(SampleException("Something went wrong"), logPath));

        var report = store.TryGetLatest();
        Assert.NotNull(report);
        Assert.Equal("System.InvalidOperationException", report.ExceptionType);
        Assert.Equal("Something went wrong", report.Message);
        Assert.Equal(logPath, report.LogPath);
        Assert.NotEqual("?", report.Version);
        Assert.True(Math.Abs((DateTimeOffset.Now - report.Time).TotalMinutes) < 1);
    }

    [Fact]
    public void Write_SanitizesMultilineMessage()
    {
        var store = new CrashReportStore(TempDir());

        Assert.True(store.Write(SampleException("line1\r\nline2\nline3"), FakeLog));

        var report = store.TryGetLatest();
        Assert.NotNull(report);
        Assert.Equal("line1 line2 line3", report.Message);
    }

    [Fact]
    public void Write_PrunesBeyondFive()
    {
        var dir = TempDir();
        var store = new CrashReportStore(dir);

        for (var i = 1; i <= 7; i++)
        {
            Assert.True(store.Write(SampleException($"crash-{i}"), FakeLog));
            Thread.Sleep(2); // разные имена: тест проверяет выживание новейшего
        }

        Assert.Equal(5, Directory.GetFiles(dir).Length);
        Assert.Equal("crash-7", store.TryGetLatest()!.Message);
    }

    [Fact]
    public void TryGetLatest_NoReports_ReturnsNull()
    {
        Assert.Null(new CrashReportStore(TempDir()).TryGetLatest());
        Assert.Null(new CrashReportStore(Path.Combine(Path.GetTempPath(), "fta-missing-" + Guid.NewGuid().ToString("N"))).TryGetLatest());
    }

    [Fact]
    public void TryGetLatest_SkipsCorruptFile()
    {
        var dir = TempDir();
        var store = new CrashReportStore(dir);

        Assert.True(store.Write(SampleException("valid report"), FakeLog));
        File.WriteAllText(Path.Combine(dir, "crash-20991231-235959999-zzzz.txt"), "garbage, not a report");

        var report = store.TryGetLatest();
        Assert.NotNull(report);
        Assert.Equal("valid report", report.Message);
    }

    [Fact]
    public void Write_UnwritableLocation_ReturnsFalseWithoutThrow()
    {
        var blocker = Path.Combine(TempDir(), "blocker");
        File.WriteAllText(blocker, "a file, not a directory");
        var store = new CrashReportStore(Path.Combine(blocker, "sub"));

        Assert.False(store.Write(SampleException("never lands"), FakeLog));
        Assert.Null(store.TryGetLatest());
    }

    [Fact]
    public void DeleteAll_RemovesAllReports()
    {
        var store = new CrashReportStore(TempDir());
        for (var i = 0; i < 3; i++)
            Assert.True(store.Write(SampleException($"crash-{i}"), FakeLog));

        Assert.Equal(3, store.DeleteAll());
        Assert.Null(store.TryGetLatest());
    }
}
