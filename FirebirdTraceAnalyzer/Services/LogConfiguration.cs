using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using FirebirdTraceAnalyzer.Models;
using NLog;
using NLog.Common;
using NLog.Config;
using NLog.Targets;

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
    /// Текущий фактический путь app-лога. NLog 6 при дневной ротации переносит записи
    /// в номерные файлы (application_NN.log), и сконфигурированный путь со временем устаревает —
    /// поэтому возвращается самый свежий по времени записи файл application*.log в папке лога.
    /// Файлов ещё нет (первый запуск) — возвращается сконфигурированный путь.
    /// </summary>
    public static string CurrentAppLogFile => ResolveActiveLogFile(GdcAppLogFile());

    /// <summary>Текущий фактический путь к логу парсера — симметрично <see cref="CurrentAppLogFile"/>.</summary>
    public static string CurrentParserLogFile => ResolveActiveLogFile(GdcParserLogFile());

    private static string GdcAppLogFile()
    {
        var fromGdc = GlobalDiagnosticsContext.Get(AppLogGdcKey);
        return string.IsNullOrWhiteSpace(fromGdc) ? DefaultAppLogFile : fromGdc;
    }

    private static string GdcParserLogFile()
    {
        var fromGdc = GlobalDiagnosticsContext.Get(ParserLogGdcKey);
        return string.IsNullOrWhiteSpace(fromGdc) ? DefaultParserLogFile : fromGdc;
    }

    /// <summary>
    /// Активный файл лога: самый свежий по времени записи из base*.log в той же папке.
    /// Кандидаты строго ограничены: сам базовый файл или файлы с номерным суффиксом
    /// base_NN.log — их создаёт ротация NLog 6. Соседи с другими суффиксами (например,
    /// application.sanitized.log из гайда по багрепортам) и .gz-архивы кандидатами не являются.
    /// Равные времена записи — детерминированный tiebreak: старший номер (живой файл).
    /// Сбой любой файловой операции — отдаём сконфигурированный путь как есть: хуже не станет.
    /// </summary>
    public static string ResolveActiveLogFile(string configuredPath)
    {
        try
        {
            var directory = Path.GetDirectoryName(configuredPath);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return configuredPath;

            var baseName = Path.GetFileNameWithoutExtension(configuredPath);
            var extension = Path.GetExtension(configuredPath);
            string? newest = null;
            var newestWriteUtc = DateTime.MinValue;

            foreach (var file in Directory.EnumerateFiles(directory, baseName + "*" + extension))
            {
                if (!IsBaseOrSequenceFile(Path.GetFileName(file), baseName, extension))
                    continue;

                var writeUtc = File.GetLastWriteTimeUtc(file);
                if (writeUtc > newestWriteUtc
                    || (writeUtc == newestWriteUtc && newest != null && string.CompareOrdinal(file, newest) > 0))
                {
                    newestWriteUtc = writeUtc;
                    newest = file;
                }
            }

            return newest ?? configuredPath;
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to resolve active log file for {Path}", configuredPath);
            return configuredPath;
        }
    }

    /// <summary>
    /// Кандидат ли это на активный файл: строго базовое имя или base_NN.ext с цифровым
    /// суффиксом (схема ротации NLog 6). Отсекает application.sanitized.log, my_parser.log
    /// и прочих одноимённых соседей, которые не являются логами данного таргета.
    /// </summary>
    private static bool IsBaseOrSequenceFile(string fileName, string baseName, string extension)
    {
        if (fileName.Equals(baseName + extension, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = baseName + "_";
        if (!fileName.StartsWith(prefix, StringComparison.Ordinal)
            || !fileName.EndsWith(extension, StringComparison.Ordinal))
            return false;

        var suffix = fileName.AsSpan(prefix.Length, fileName.Length - prefix.Length - extension.Length);
        if (suffix.IsEmpty)
            return false;

        foreach (var c in suffix)
            if (!char.IsAsciiDigit(c) && c != '_')
                return false;

        return true;
    }

    /// <summary>
    /// Файл таргета или его сжатый архив: base.ext / base_NN.ext / те же + .gz. Широкая маска
    /// baseName* нужна, чтобы видеть .gz (маска baseName*.log их не матчит — имя кончается
    /// «.log.gz», из-за чего подрезка архивов их не увидела бы); чужие суффиксы отсекает
    /// <see cref="IsBaseOrSequenceFile"/> по имени без хвоста .gz.
    /// </summary>
    private static bool IsTargetFileOrGzArchive(string fileName, string baseName, string extension)
    {
        var isGz = fileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
        var core = isGz ? fileName[..^3] : fileName;
        return IsBaseOrSequenceFile(core, baseName, extension);
    }

    /// <summary>
    /// Прописывает пути логов в NLog. Вызывать до начала логирования (со значениями по умолчанию),
    /// и повторно после загрузки настроек (с пользовательскими путями) — File-таргеты подхватят
    /// новый путь на следующей записи. Попутно применяет лимиты логов, отложенные
    /// <see cref="ApplyFromSettingsFile"/> (см. <see cref="ApplyPendingStartupLimits"/>).
    /// </summary>
    public static void Apply(string? appLogPath, string? parserLogPath)
    {
        GlobalDiagnosticsContext.Set(AppLogGdcKey, ResolveAppLogFile(appLogPath));
        GlobalDiagnosticsContext.Set(ParserLogGdcKey, ResolveParserLogFile(parserLogPath));

        ApplyPendingStartupLimits();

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
    /// Лимиты логов (размер/архивы/сжатие/уровень) применить ЗДЕСЬ нельзя: nlog.config ещё
    /// не загружен (это делает ConfigureServices), поэтому они откладываются в статики и
    /// применяются при первом <see cref="Apply"/> — уже после загрузки конфига.
    /// </summary>
    public static void ApplyFromSettingsFile()
    {
        string? appLogPath = null;
        string? parserLogPath = null;
        int? maxFileSizeMb = null, maxArchives = null;
        bool? compress = null;
        AppLogLevel? level = null;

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
                maxFileSizeMb = settings?.App?.LogMaxFileSizeMb;
                maxArchives = settings?.App?.LogMaxArchives;
                compress = settings?.App?.LogCompressArchives;
                level = settings?.App?.LogAppLevel;
            }
        }
        catch
        {
            // Не удалось прочитать настройки — применим пути по умолчанию.
        }

        Apply(appLogPath, parserLogPath);

        // Дефолт (10/30) здесь не подставляем: отсутствующий в settings.json ключ десериализуется
        // нулём, и Coerce-функции ApplyLogLimits сами сведут 0/отрицательное к дефолту. null
        // (нет файла настроек) — лимиты и так стоят в nlog.config.
        if (maxFileSizeMb.HasValue || maxArchives.HasValue || compress.HasValue || level.HasValue)
            _pendingLimits = (maxFileSizeMb ?? 0, maxArchives ?? 0, compress ?? true, level ?? AppLogLevel.Debug);
    }

    // Лимиты, прочитанные ApplyFromSettingsFile до загрузки nlog.config; применяются первым Apply().
    private static (int MaxFileSizeMb, int MaxArchives, bool Compress, AppLogLevel Level)? _pendingLimits;

    /// <summary>
    /// Применяет отложенные стартовые лимиты к уже загруженной конфигурации NLog и сбрасывает их.
    /// Вызывается из <see cref="Apply"/> (после ConfigureServices, когда nlog.config загружен).
    /// </summary>
    private static void ApplyPendingStartupLimits()
    {
        if (_pendingLimits is not { } limits)
            return;

        _pendingLimits = null;
        ApplyLogLimits(limits.MaxFileSizeMb, limits.MaxArchives, limits.Compress, limits.Level);
    }

    /// <summary>
    /// Применяет лимиты логов к живой конфигурации NLog: размер ротации и потолок архивов
    /// на оба File-таргета (logfile/parserfile), уровень — на правило app-лога (правила
    /// парсерного лога final=true и не трогаются: его Debug — канал диагностики парсинга).
    /// Вызывается из окна настроек сразу после сохранения — без перезапуска приложения
    /// (keepFileOpen=false: таргеты подхватывают свойства на следующей записи).
    /// Не бросает исключений: сбой применения логируется и не мешает сохранению настроек.
    /// </summary>
    public static void ApplyLogLimits(int maxFileSizeMb, int maxArchives, bool compress, AppLogLevel level)
    {
        try
        {
            var configuration = LogManager.Configuration;
            if (configuration == null)
            {
                Logger.Warn("Cannot apply log limits: NLog configuration is not loaded yet");
                return;
            }

            ApplyLimitsTo(configuration, CoerceMaxSizeBytes(maxFileSizeMb), CoerceMaxArchives(maxArchives));
            ApplyLogLevelTo(configuration, level);
            LogManager.ReconfigExistingLoggers();
            Logger.Info("Log limits applied: max file {SizeMb} MB, max archives {MaxArchives}, compress {Compress}, app level {Level}",
                maxFileSizeMb, maxArchives, compress, level);
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to apply log limits");
        }
    }

    /// <summary>Размер ротации в байтах: ≤0 (ключ отсутствует в settings.json) → дефолт 10 МБ,
    /// сверх — кламп в 1..1024 МБ.</summary>
    internal static long CoerceMaxSizeBytes(int maxFileSizeMb) =>
        (maxFileSizeMb <= 0 ? 10 : Math.Clamp(maxFileSizeMb, 1, 1024)) * 1024L * 1024L;

    /// <summary>Число архивов: ≤0 → дефолт 30, сверх — кламп в 1..1000.</summary>
    internal static int CoerceMaxArchives(int maxArchives) =>
        maxArchives <= 0 ? 30 : Math.Clamp(maxArchives, 1, 1000);

    /// <summary>Мутирует таргеты логов в КОНКРЕТНОЙ конфигурации (публичная для тестов —
    /// чистая относительно глобального LogManager).</summary>
    internal static void ApplyLimitsTo(LoggingConfiguration configuration, long sizeBytes, int maxArchives)
    {
        foreach (var name in new[] { "logfile", "parserfile" })
        {
            if (configuration.FindTargetByName<FileTarget>(name) is not { } target)
                continue;

            target.ArchiveAboveSize = sizeBytes;
            target.MaxArchiveFiles = maxArchives;
        }
    }

    /// <summary>Правило app-лога: единственное имя "*" (парсерные правила перехватывают свои
    /// логгеры раньше и помечены final — их уровень не меняется).</summary>
    internal static LoggingRule? FindAppLogRule(LoggingConfiguration configuration) =>
        configuration.LoggingRules.FirstOrDefault(r => r.LoggerNamePattern == "*" && !r.Final);

    /// <summary>Ставит минимальный уровень правила app-лога в КОНКРЕТНОЙ конфигурации.
    /// NLog 6: API — SetLoggingLevels(min, max) (свойства LevelMinLevel из NLog 5 удалены),
    /// верхняя граница — Off (выше Fatal в порядковой шкале, «все уровни»).</summary>
    internal static void ApplyLogLevelTo(LoggingConfiguration configuration, AppLogLevel level)
    {
        if (FindAppLogRule(configuration) is not { } rule)
            return;

        rule.SetLoggingLevels(ToNLogLevel(level), LogLevel.Off);
    }

    internal static LogLevel ToNLogLevel(AppLogLevel level) => level switch
    {
        AppLogLevel.Trace => LogLevel.Trace,
        AppLogLevel.Info => LogLevel.Info,
        AppLogLevel.Warn => LogLevel.Warn,
        _ => LogLevel.Debug
    };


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
    /// в nlog.config). Активный файл резолвится через <see cref="ResolveActiveLogFile"/> — после
    /// дневной ротации это номерной файл, а не база, и именно его трогать нельзя. Кандидаты
    /// строго ограничены именами base/base_NN (файлы-соседи с другими суффиксами, например
    /// application.sanitized.log из гайда по багрепортам, не сжимаются и не удаляются).
    /// Уже сжатые .gz пропускаются; сбой на одном файле не останавливает обход. Вызывается
    /// при старте и раз в час — архивы, откачанные посреди долгой сессии, сожмутся при
    /// следующем проходе.
    /// </summary>
    /// <param name="logFile">Сконфигурированный путь лога (базовое имя задаёт маску архивов).</param>
    /// <param name="maxArchives">Потолок СУММАРНОГО числа архивов (.log + .gz) из настроек;
    /// после сжатия старейшие архивы подрезаются, пока счёт не уложится. Активный файл
    /// в счёт не входит и не удаляется никогда.</param>
    /// <param name="compress">Настройка «сжимать архивы»: false — проход полностью выключен,
    /// NLog сам держит .log-архивы в пределах своего maxArchiveFiles.</param>
    /// <returns>Число сжатых файлов.</returns>
    public static int CompressRolledArchives(string logFile, int maxArchives = 30, bool compress = true)
    {
        if (!compress)
            return 0;

        var path = Expand(logFile);
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return 0;

        var baseName = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        var active = Path.GetFileName(ResolveActiveLogFile(path));
        var compressed = 0;

        // Широкая маска baseName*: узкая «base*.log» не матчит .gz («.log.gz») — сжатые
        // архивы стали бы невидимы для подрезки. Чужие суффиксы отсекает предикат.
        foreach (var file in Directory.EnumerateFiles(directory, baseName + "*"))
        {
            if (!IsTargetFileOrGzArchive(Path.GetFileName(file), baseName, extension))
                continue;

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

        PruneArchives(directory, baseName, extension, active, maxArchives);
        return compressed;
    }

    /// <summary>
    /// Подрезка архивов до суммарного потолка из настроек (.log-архивы + .gz): удаляет
    /// старейшие по времени записи, пока счёт не уложится в <paramref name="maxArchives"/>.
    /// Активный файл исключён из списка и защищён от удаления. Сбой на одном файле не
    /// останавливает обход — недоступный сейчас файл просто переживёт до следующего прохода.
    /// </summary>
    private static void PruneArchives(string directory, string baseName, string extension,
        string active, int maxArchives)
    {
        List<(string Path, DateTime WriteUtc)> archives;
        try
        {
            // Та же широкая маска, что у сжатия: иначе .gz-архивы не попали бы в счёт потолка.
            archives = Directory
                .EnumerateFiles(directory, baseName + "*")
                .Where(f => IsTargetFileOrGzArchive(Path.GetFileName(f), baseName, extension))
                .Where(f => Path.GetFileName(f) != active)
                .Select(f => (f, File.GetLastWriteTimeUtc(f)))
                .OrderBy(a => a.Item2)
                .ToList();
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to enumerate log archives for pruning in {Directory}", directory);
            return;
        }

        var pruned = 0;
        // Список отсортирован по возрастанию mtime — старейшие в начале; держим cap новейших.
        var excess = Math.Max(0, archives.Count - Math.Max(0, maxArchives));
        foreach (var (file, _) in archives.Take(excess))
        {
            try
            {
                File.Delete(file);
                pruned++;
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Failed to prune log archive {File}", file);
            }
        }

        if (pruned > 0)
            Logger.Info("Pruned {Count} log archive(s) beyond the {Cap} archive cap in {Directory}",
                pruned, maxArchives, directory);
    }

    /// <summary>Сжимает и подрезает архивы обоих логов (приложение + парсер) по настройкам.
    /// Не бросает исключений.</summary>
    public static void CompressArchives(string? appLogPath, string? parserLogPath,
        int maxArchives = 30, bool compress = true)
    {
        try { CompressRolledArchives(ResolveAppLogFile(appLogPath), maxArchives, compress); }
        catch (Exception ex) { Logger.Warn(ex, "Log archive compression failed for application log"); }

        try { CompressRolledArchives(ResolveParserLogFile(parserLogPath), maxArchives, compress); }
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
