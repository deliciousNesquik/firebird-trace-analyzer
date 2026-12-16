using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace FirebirdTraceAnalyzer.Services;

/// <summary>Распарсенная шапка crash-отчёта — всё, что нужно диалогу уведомления при старте.</summary>
public sealed record CrashReportInfo(
    string FileName,
    string Version,
    DateTimeOffset Time,
    string ExceptionType,
    string Message,
    string LogPath);

/// <summary>
/// Crash-отчёты: маленькие текстовые файлы, которые фатальные обработчики Program.cs пишут
/// в момент гибели процесса. При следующем успешном запуске <see cref="TryGetLatest"/> находит
/// последний отчёт, и приложение показывает уведомление с кнопками «открыть лог / папку логов».
/// Потолок <see cref="MaxReports"/> — старейшие вытесняются при записи, в духе ротации nlog.
/// Все методы переживают любые IO-сбои: они вызываются из умирающего процесса или стартового
/// пути, и исключение в любом из них недопустимо.
/// </summary>
public sealed class CrashReportStore
{
    private const int MaxReports = 5;
    private const string FilePrefix = "crash-";
    private const string FileSuffix = ".txt";

    private readonly string _directory;

    /// <param name="directory">Папка отчётов; по умолчанию — подпапка «crash-reports» каталога логов.</param>
    public CrashReportStore(string? directory = null)
        => _directory = directory ?? Path.Combine(LogConfiguration.DefaultLogDirectory, "crash-reports");

    /// <summary>Пишет отчёт о фатальном завершении. При любой IO-ошибке возвращает false (не бросает).</summary>
    public bool Write(Exception exception, string? logFilePath = null)
    {
        try
        {
            Directory.CreateDirectory(_directory);

            var now = DateTimeOffset.Now;
            var finalPath = NextFreePath(now);

            // tmp → move: гибель посреди записи не оставит недописанный файл под итоговым
            // именем (читатель распарсит только целые отчёты).
            var tmpPath = finalPath + ".tmp";
            File.WriteAllText(tmpPath, Format(exception, now, logFilePath), new UTF8Encoding(false));
            File.Move(tmpPath, finalPath);

            PruneOldReports();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Последний валидный отчёт (имена сортируемы по времени) или null. Битый файл пропускается,
    /// чтобы один повреждённый отчёт не заблокировал уведомление о валидном.
    /// </summary>
    public CrashReportInfo? TryGetLatest()
    {
        try
        {
            if (!Directory.Exists(_directory))
                return null;

            foreach (var path in Directory.GetFiles(_directory, $"{FilePrefix}*{FileSuffix}").OrderDescending())
            {
                var report = TryParse(path);
                if (report is not null)
                    return report;
            }
        }
        catch
        {
            // Стартовый путь: сбой чтения просто отменяет уведомление.
        }

        return null;
    }

    /// <summary>Удаляет конкретный отчёт (после того как диалог его показал).</summary>
    public void Delete(string fileName)
    {
        try
        {
            File.Delete(Path.Combine(_directory, fileName));
        }
        catch
        {
            // Гасим: файл умрёт при чистке логов или вытеснении потолком.
        }
    }

    /// <summary>Удаляет все отчёты (вызывается из «Очистить логи»). Возвращает число удалённых файлов.</summary>
    public int DeleteAll()
    {
        try
        {
            if (!Directory.Exists(_directory))
                return 0;

            var deleted = 0;
            foreach (var path in Directory.GetFiles(_directory, $"{FilePrefix}*{FileSuffix}"))
            {
                try
                {
                    File.Delete(path);
                    deleted++;
                }
                catch
                {
                    // Занят или уже исчез — оставим следующей чистке.
                }
            }

            return deleted;
        }
        catch
        {
            return 0;
        }
    }

    private string Format(Exception exception, DateTimeOffset now, string? logFilePath)
    {
        // Формат шапки — парсится TryParse: «Ключ: значение», значения в одну строку.
        var version = Assembly.GetEntryAssembly()?
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        var os = $"{RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture})";

        var sb = new StringBuilder();
        sb.AppendLine("Firebird Trace Analyzer — fatal error report");
        sb.AppendLine($"Version: {version}");
        sb.AppendLine($"Time: {now:O}");
        sb.AppendLine($"OS: {os}");
        sb.AppendLine($"Exception: {exception.GetType().FullName}");
        sb.AppendLine($"Message: {SingleLine(exception.Message)}");
        sb.AppendLine($"Log: {logFilePath ?? LogConfiguration.CurrentAppLogFile}");
        sb.AppendLine();
        sb.AppendLine("--- Stack trace ---");
        sb.AppendLine(exception.StackTrace ?? "(no stack trace)");
        return sb.ToString();
    }

    private string NextFreePath(DateTimeOffset now)
    {
        // Миллисекунды + случайный хвост: две записи за одну миллисекунду почти не
        // коллидируют, а имена одной длины сортируются в хронологическом порядке —
        // «новейший по имени» в TryGetLatest и «старейший» в PruneOldReports корректны.
        var stem = $"{FilePrefix}{now:yyyyMMdd-HHmmssfff}-{Random.Shared.Next(0x10000):x4}";
        var candidate = Path.Combine(_directory, $"{stem}{FileSuffix}");
        for (var i = 1; File.Exists(candidate); i++)
            candidate = Path.Combine(_directory, $"{stem}-{i}{FileSuffix}");

        return candidate;
    }

    private void PruneOldReports()
    {
        var files = Directory.GetFiles(_directory, $"{FilePrefix}*{FileSuffix}")
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToArray();

        for (var i = 0; i < files.Length - MaxReports; i++)
        {
            try
            {
                File.Delete(files[i]);
            }
            catch
            {
                // Не критично: потолок проверится при следующей записи.
            }
        }
    }

    private static CrashReportInfo? TryParse(string path)
    {
        try
        {
            string? version = null, time = null, type = null, message = null, log = null;
            foreach (var line in File.ReadLines(path).Take(16))
            {
                if (TryAfter(line, "Version:", ref version)) continue;
                if (TryAfter(line, "Time:", ref time)) continue;
                if (TryAfter(line, "Exception:", ref type)) continue;
                if (TryAfter(line, "Message:", ref message)) continue;
                TryAfter(line, "Log:", ref log);
            }

            if (type is null || time is null ||
                !DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            {
                return null;
            }

            return new CrashReportInfo(
                Path.GetFileName(path),
                version ?? "?",
                parsed,
                type,
                message ?? string.Empty,
                log ?? string.Empty);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryAfter(string line, string prefix, ref string? target)
    {
        if (!line.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        target = line[prefix.Length..].Trim();
        return true;
    }

    private static string SingleLine(string text)
        => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
}
