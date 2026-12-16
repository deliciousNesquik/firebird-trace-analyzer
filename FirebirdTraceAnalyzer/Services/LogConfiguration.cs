using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using FirebirdTraceAnalyzer.Models;
using NLog;
using NLog.Common;

namespace FirebirdTraceAnalyzer.Services;

/// <summary>
/// Управляет путями к файлам логов: подставляет их в NLog через GlobalDiagnosticsContext
/// (в nlog.config используются ${gdc:item=appLogFile} и ${gdc:item=parserLogFile}),
/// а также умеет очищать логи и резолвить эффективные пути.
/// </summary>
public static class LogConfiguration
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public const string AppLogGdcKey = "appLogFile";
    public const string ParserLogGdcKey = "parserLogFile";

    /// <summary>Папка логов по умолчанию: %AppData%/FirebirdTraceAnalyzer/logs (Win) или
    /// ~/Library/Application Support/FirebirdTraceAnalyzer/logs (macOS) — там же, где settings.json.
    /// Публичная с одной целью: CrashReportStore кладёт отчёты в подпапку «crash-reports» рядом.</summary>
    public static string DefaultLogDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "FirebirdTraceAnalyzer", "logs");

    /// <summary>Путь к логу приложения по умолчанию.</summary>
    public static string DefaultAppLogFile => Path.Combine(DefaultLogDirectory, "application.log");

    /// <summary>Путь к логу парсера по умолчанию.</summary>
    public static string DefaultParserLogFile => Path.Combine(DefaultLogDirectory, "parser.log");

    /// <summary>
    /// Внутренний лог NLog (не настраивается пользователем). Зачищается вместе с логом
    /// приложения — см. ClearAppLogs.
    /// </summary>
    public static string DefaultInternalLogFile => Path.Combine(DefaultLogDirectory, "internal.log");

    /// <summary>Эффективный путь к логу приложения (настройка или значение по умолчанию).</summary>
    public static string ResolveAppLogFile(string? configured) =>
        Expand(string.IsNullOrWhiteSpace(configured) ? DefaultAppLogFile : configured);

    /// <summary>Эффективный путь к логу парсера (настройка или значение по умолчанию).</summary>
    public static string ResolveParserLogFile(string? configured) =>
        Expand(string.IsNullOrWhiteSpace(configured) ? DefaultParserLogFile : configured);

    /// <summary>
    /// Текущий эффективный путь app-лога: значение из GDC (прописано <see cref="Apply"/>),
    /// а до первого Apply — значение по умолчанию. Для «открыть лог» из UI.
    /// </summary>
    public static string CurrentAppLogFile
    {
        get
        {
            var fromGdc = GlobalDiagnosticsContext.Get(AppLogGdcKey);
            return string.IsNullOrWhiteSpace(fromGdc) ? DefaultAppLogFile : fromGdc;
        }
    }

    /// <summary>
    /// Прописывает пути логов в NLog. Вызывать до начала логирования (со значениями по умолчанию),
    /// и повторно после загрузки настроек (с пользовательскими путями) — File-таргеты подхватят
    /// новый путь на следующей записи.
    /// </summary>
    public static void Apply(string? appLogPath, string? parserLogPath)
    {
        GlobalDiagnosticsContext.Set(AppLogGdcKey, ResolveAppLogFile(appLogPath));
        GlobalDiagnosticsContext.Set(ParserLogGdcKey, ResolveParserLogFile(parserLogPath));

        // Путь внутреннего лога NLog резолвим здесь, а не в nlog.config: его упрощённый парсер
        // не понимает ${specialfolder:folder=...} и создаёт папку с буквальным именем плейсхолдера.
        try
        {
            Directory.CreateDirectory(DefaultLogDirectory);
            InternalLogger.LogFile = DefaultInternalLogFile;
        }
        catch (Exception ex)
        {
            // Папки может не быть, но Warn нужен: при недоступной кастомной папке
            // файловые таргеты молча перестанут писать, и без этой записи причина
            // «пустого лога» нигде не видна.
            Logger.Warn(ex, "Failed to create log directory {Dir}", DefaultLogDirectory);
        }
    }

    /// <summary>
    /// Применяет пути логов, прочитав их напрямую из settings.json (без DI). Вызывается из
    /// Program.Main ДО первой записи — чтобы стартовые логи (в т.ч. парсера) сразу шли в
    /// настроенную папку, а не в каталог по умолчанию. При ошибке — пути по умолчанию.
    /// </summary>
    public static void ApplyFromSettingsFile()
    {
        string? appLogPath = null;
        string? parserLogPath = null;

        try
        {
            var settingsFile = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "FirebirdTraceAnalyzer", "settings.json");

            if (File.Exists(settingsFile))
            {
                var json = File.ReadAllText(settingsFile);
                var settings = JsonSerializer.Deserialize<UserSettings>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    Converters = { new JsonStringEnumConverter() }
                });

                appLogPath = settings?.App?.AppLogPath;
                parserLogPath = settings?.App?.ParserLogPath;
            }
        }
        catch
        {
            // Не удалось прочитать настройки — применим пути по умолчанию.
        }

        Apply(appLogPath, parserLogPath);
    }

    /// <summary>
    /// Удаляет файл лога и его архивы (файлы в той же папке с тем же базовым именем).
    /// Возвращает количество удалённых файлов.
    /// </summary>
    public static int ClearLogs(string logFile)
    {
        var path = Expand(logFile);
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return 0;

        var baseName = Path.GetFileNameWithoutExtension(path);
        var deleted = 0;

        // ВАЖНО: держим в списке и internal.log (InternalLogger.LogFile задаётся рядом с GDC-путями,
        // см. Apply) — иначе кнопка «очистить логи» его никогда не удаляла.

        // Сам файл + архивы вида application*.log в той же папке.
        foreach (var file in Directory.EnumerateFiles(directory, baseName + "*"))
        {
            try
            {
                File.Delete(file);
                deleted++;
            }
            catch (Exception ex)
            {
                // файл может быть временно занят — пропускаем, но фиксируем:
                // StatusMessage покажет только число удалённых
                Logger.Warn(ex, "Failed to delete log file {File}", file);
            }
        }

        return deleted;
    }

    /// <summary>
    /// Сжимает откачанные архивы логов в .gz (NLog 6 не сжимает на ротации — см. инвариант 4
    /// в nlog.config). Активный файл и уже сжатые архивы не трогаются; сбой на одном файле не
    /// останавливает обход. Вызывается при старте и раз в час — архивы, откачанные посреди
    /// долгой сессии, сожмутся при следующем проходе.
    /// </summary>
    /// <returns>Число сжатых файлов.</returns>
    public static int CompressRolledArchives(string logFile)
    {
        var path = Expand(logFile);
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return 0;

        var baseName = Path.GetFileNameWithoutExtension(path);
        var active = Path.GetFileName(path);
        var compressed = 0;

        foreach (var file in Directory.EnumerateFiles(directory, baseName + "*.log"))
        {
            if (Path.GetFileName(file) == active || file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
                continue;

            var gzPath = file + ".gz";
            try
            {
                using var source = File.OpenRead(file);
                using var target = File.Create(gzPath);
                using var gzip = new GZipStream(target, CompressionLevel.Fastest);
                source.CopyTo(gzip);
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Failed to compress log archive {File}", file);
                try { File.Delete(gzPath); } catch { /* оставляем исходник */ }
                continue;
            }

            try
            {
                File.Delete(file);
                compressed++;
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Compressed but failed to delete archive {File}", file);
            }
        }

        if (compressed > 0)
            Logger.Info("Compressed {Count} log archive(s) in {Directory}", compressed, directory);

        return compressed;
    }

    /// <summary>Сжимает архивы обоих логов (приложение + парсер). Не бросает исключений.</summary>
    public static void CompressArchives(string? appLogPath, string? parserLogPath)
    {
        try { CompressRolledArchives(ResolveAppLogFile(appLogPath)); }
        catch (Exception ex) { Logger.Warn(ex, "Log archive compression failed for application log"); }

        try { CompressRolledArchives(ResolveParserLogFile(parserLogPath)); }
        catch (Exception ex) { Logger.Warn(ex, "Log archive compression failed for parser log"); }
    }

    /// <summary>Раскрывает "~" и переменные окружения, возвращает абсолютный путь.</summary>
    private static string Expand(string path)
    {
        var trimmed = path.Trim();

        if (trimmed == "~" || trimmed.StartsWith("~/") || trimmed.StartsWith("~\\"))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            trimmed = trimmed.Length <= 1 ? home : Path.Combine(home, trimmed[2..]);
        }

        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(trimmed));
    }
}
