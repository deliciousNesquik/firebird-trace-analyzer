using FirebirdTraceAnalyzer.Models;
using FirebirdTraceAnalyzer.Services;
using NLog;
using NLog.Config;
using NLog.Targets;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Применение лимитов логов из настроек к конфигурации NLog. Тесты работают на ЛОКАЛЬНОЙ
/// LoggingConfiguration (не глобальной LogManager.Configuration) — мутация глобала из тестов
/// сломала бы параллельные прогоны и логирующую инфраструктуру.
/// Клампы: 0/отрицательные значения («ключ отсутствует в старом settings.json») сводятся к
/// дефолтам 10 МБ / 30 архивов, диапазоны 1..1024 МБ и 1..1000 архивов.
/// </summary>
public sealed class LogLimitsTests
{
    private static LoggingConfiguration NewConfig()
    {
        var cfg = new LoggingConfiguration();
        var app = new FileTarget("logfile") { ArchiveAboveSize = 10 * 1024 * 1024, MaxArchiveFiles = 30 };
        var parser = new FileTarget("parserfile") { ArchiveAboveSize = 10 * 1024 * 1024, MaxArchiveFiles = 30 };
        cfg.AddTarget(app);
        cfg.AddTarget(parser);
        // Правила собираю вручную: оверлоады AddRule NLog 6 не принимают (min, max, имя-таргета, имя-логгера).
        var parserRule = new LoggingRule("FirebirdTraceParser", LogLevel.Debug, LogLevel.Off, parser) { Final = true };
        var appRule = new LoggingRule("*", LogLevel.Debug, LogLevel.Off, app);
        cfg.LoggingRules.Add(parserRule);
        cfg.LoggingRules.Add(appRule);
        return cfg;
    }

    [Fact]
    public void ApplyLimitsTo_SetsSizeAndArchivesOnBothTargets()
    {
        var cfg = NewConfig();

        LogConfiguration.ApplyLimitsTo(cfg, 5 * 1024L * 1024L, 7);

        var app = (FileTarget)cfg.FindTargetByName("logfile")!;
        var parser = (FileTarget)cfg.FindTargetByName("parserfile")!;
        Assert.Equal(5 * 1024L * 1024L, app.ArchiveAboveSize);
        Assert.Equal(7, app.MaxArchiveFiles);
        Assert.Equal(5 * 1024L * 1024L, parser.ArchiveAboveSize);
        Assert.Equal(7, parser.MaxArchiveFiles);
    }

    [Fact]
    public void ApplyLogLevelTo_ChangesOnlyAppLogRule()
    {
        var cfg = NewConfig();

        LogConfiguration.ApplyLogLevelTo(cfg, AppLogLevel.Info);

        var appRule = cfg.LoggingRules.Single(r => r.LoggerNamePattern == "*");
        var parserRules = cfg.LoggingRules.Where(r => r.LoggerNamePattern.StartsWith("FirebirdTraceParser"));
        Assert.Equal(LogLevel.Info, appRule.Levels.First());           // app-лог поднят до Info
        Assert.All(parserRules, r => Assert.Equal(LogLevel.Debug, r.Levels.First())); // парсерный не тронут
    }

    [Fact]
    public void ApplyLogLevelTo_WarnLevel()
    {
        var cfg = NewConfig();

        LogConfiguration.ApplyLogLevelTo(cfg, AppLogLevel.Warn);

        var appRule = cfg.LoggingRules.Single(r => r.LoggerNamePattern == "*");
        Assert.Equal(LogLevel.Warn, appRule.Levels.First());
    }

    [Fact]
    public void CoerceMaxSizeBytes_ZeroMeansDefault_ClampsRange()
    {
        // 0 = ключ отсутствовал в settings.json → дефолт 10 МБ, а не минимум 1 МБ
        Assert.Equal(10L * 1024 * 1024, LogConfiguration.CoerceMaxSizeBytes(0));
        Assert.Equal(10L * 1024 * 1024, LogConfiguration.CoerceMaxSizeBytes(-5));
        Assert.Equal(1L * 1024 * 1024, LogConfiguration.CoerceMaxSizeBytes(1));
        Assert.Equal(1024L * 1024 * 1024, LogConfiguration.CoerceMaxSizeBytes(2048)); // кламп сверху
        Assert.Equal(48L * 1024 * 1024, LogConfiguration.CoerceMaxSizeBytes(48));
    }

    [Fact]
    public void CoerceMaxArchives_ZeroMeansDefault_ClampsRange()
    {
        Assert.Equal(30, LogConfiguration.CoerceMaxArchives(0));
        Assert.Equal(30, LogConfiguration.CoerceMaxArchives(-1));
        Assert.Equal(1, LogConfiguration.CoerceMaxArchives(1));
        Assert.Equal(1000, LogConfiguration.CoerceMaxArchives(5000)); // кламп сверху
        Assert.Equal(50, LogConfiguration.CoerceMaxArchives(50));
    }

    [Fact]
    public void ToNLogLevel_MapsAllLevels()
    {
        Assert.Equal(LogLevel.Trace, LogConfiguration.ToNLogLevel(AppLogLevel.Trace));
        Assert.Equal(LogLevel.Debug, LogConfiguration.ToNLogLevel(AppLogLevel.Debug));
        Assert.Equal(LogLevel.Info, LogConfiguration.ToNLogLevel(AppLogLevel.Info));
        Assert.Equal(LogLevel.Warn, LogConfiguration.ToNLogLevel(AppLogLevel.Warn));
    }
}
