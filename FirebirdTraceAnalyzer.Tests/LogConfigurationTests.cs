using FirebirdTraceAnalyzer.Services;
using NLog;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Резолв активного лог-файла: NLog 6 при дневной ротации переносит записи в номерные
/// файлы (application_NN.log), и сконфигурированный путь со временем устаревает.
/// Активным считается самый свежий по времени записи *.log с базовым именем или номерным
/// суффиксом (base_NN); сжатые архивы (.gz) и файлы-соседи с другими суффиксами
/// (application.sanitized.log из гайда по багрепортам) кандидатами не являются.
/// Равные времена записи — детерминированный tiebreak: старший номер (активный файл).
/// </summary>
public sealed class LogConfigurationTests
{
    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fta-logconfig-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Touch(string path, DateTime utcWrite)
    {
        File.WriteAllText(path, string.Empty);
        File.SetLastWriteTimeUtc(path, utcWrite);
    }

    private static readonly DateTime Base0 = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ResolveActiveLogFile_OnlyBase_ReturnsBase()
    {
        var dir = TempDir();
        try
        {
            var configured = Path.Combine(dir, "app.log");
            Touch(configured, Base0);

            Assert.Equal(configured, LogConfiguration.ResolveActiveLogFile(configured));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ResolveActiveLogFile_NumberedFileIsNewer_ReturnsNumbered()
    {
        var dir = TempDir();
        try
        {
            var configured = Path.Combine(dir, "app.log");
            Touch(configured, Base0);
            var rotated = Path.Combine(dir, "app_02.log");
            Touch(rotated, Base0.AddHours(1));

            Assert.Equal(rotated, LogConfiguration.ResolveActiveLogFile(configured));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ResolveActiveLogFile_BaseIsNewest_ReturnsBase()
    {
        // Свежее всех — базовый файл: активен он, какой бы номер ни носил сосед.
        var dir = TempDir();
        try
        {
            var configured = Path.Combine(dir, "app.log");
            Touch(configured, Base0.AddHours(2));
            Touch(Path.Combine(dir, "app_02.log"), Base0.AddHours(1));

            Assert.Equal(configured, LogConfiguration.ResolveActiveLogFile(configured));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ResolveActiveLogFile_NoFiles_ReturnsConfiguredPath()
    {
        // До первой записи файлов нет — возвращаем сконфигурированный путь как есть.
        var configured = Path.Combine(TempDir(), "app.log");

        Assert.Equal(configured, LogConfiguration.ResolveActiveLogFile(configured));
    }

    [Fact]
    public void ResolveActiveLogFile_MissingDirectory_ReturnsConfiguredPath()
    {
        var configured = Path.Combine(Path.GetTempPath(), "fta-missing-" + Guid.NewGuid().ToString("N"), "app.log");

        Assert.Equal(configured, LogConfiguration.ResolveActiveLogFile(configured));
    }

    [Fact]
    public void ResolveActiveLogFile_GzArchivesIgnored()
    {
        // Сжатый архив новее всех, но кандидатами являются только живые .log.
        var dir = TempDir();
        try
        {
            var configured = Path.Combine(dir, "app.log");
            Touch(configured, Base0);
            Touch(Path.Combine(dir, "app_01.log.gz"), Base0.AddHours(5));

            Assert.Equal(configured, LogConfiguration.ResolveActiveLogFile(configured));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ResolveActiveLogFile_BaseMissing_ReturnsNewestNumbered()
    {
        // Реальное состояние любой машины после первых суток: базового файла нет,
        // записи живут в номерном файле — резолв обязан его найти.
        var dir = TempDir();
        try
        {
            var rotated = Path.Combine(dir, "app_01.log");
            Touch(rotated, Base0.AddHours(1));

            Assert.Equal(rotated, LogConfiguration.ResolveActiveLogFile(Path.Combine(dir, "app.log")));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ResolveActiveLogFile_PrefixedSiblingIsNotCandidate()
    {
        // Гайд по багрепортам советует создавать application.sanitized.log в той же папке;
        // гайд по именованию парсерного лога — my_parser.log рядом с my.log. Соседи с другим
        // суффиксом не должны перехватывать «активность» у базового файла.
        var dir = TempDir();
        try
        {
            var configured = Path.Combine(dir, "app.log");
            Touch(configured, Base0);
            Touch(Path.Combine(dir, "app_parser.log"), Base0.AddHours(1));
            Touch(Path.Combine(dir, "app.sanitized.log"), Base0.AddHours(2));

            Assert.Equal(configured, LogConfiguration.ResolveActiveLogFile(configured));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ResolveActiveLogFile_TiePrefersHigherSequence()
    {
        // Равные времена записи (гранулярность файловой системы при ротации по размеру):
        // детерминированный tiebreak — старший номер, то есть живой файл.
        var dir = TempDir();
        try
        {
            var configured = Path.Combine(dir, "app.log");
            Touch(configured, Base0);
            var newest = Path.Combine(dir, "app_03.log");
            Touch(newest, Base0);
            Touch(Path.Combine(dir, "app_02.log"), Base0);

            Assert.Equal(newest, LogConfiguration.ResolveActiveLogFile(configured));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void CurrentAppLogFile_FollowsGdc()
    {
        // Все потребители зовут GDC-свойство: оно обязано резолвить активный файл так же.
        var dir = TempDir();
        var configured = Path.Combine(dir, "app.log");
        try
        {
            GlobalDiagnosticsContext.Set(LogConfiguration.AppLogGdcKey, configured);
            Touch(configured, Base0);
            var rotated = Path.Combine(dir, "app_02.log");
            Touch(rotated, Base0.AddHours(1));

            Assert.Equal(rotated, LogConfiguration.CurrentAppLogFile);
        }
        finally
        {
            GlobalDiagnosticsContext.Set(LogConfiguration.AppLogGdcKey, string.Empty);
            Directory.Delete(dir, recursive: true);
        }
    }
}
