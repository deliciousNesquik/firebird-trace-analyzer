using System.ComponentModel;

namespace FirebirdTraceParser.Models.Enums;

/// <summary>
/// Происхождение SQL-высказывания: рабочее SQL приложения либо служебные высказывания,
/// которые выдают драйверы и инструменты. Вычисляется из текста SQL
/// (см. <see cref="FirebirdTraceParser.Classification.StatementClassifier"/>) и в хранилище
/// не пишется — это чистая функция текста, после переоткрытия файла вычисляется заново.
/// <para>
/// ВНИМАНИЕ: значения попадают по ИМЕНИ в шаблоны отчётов (ReportFilterConfig). Новые значения
/// добавлять только в конец; существующие не переименовывать и не менять их смысл.
/// </para>
/// </summary>
public enum StatementKind
{
    /// <summary>Рабочее SQL приложения: SELECT, DML, EXECUTE PROCEDURE / EXECUTE BLOCK, DDL.</summary>
    [Description("USER")] User = 0,

    /// <summary>Чтение системного каталога (RDB$, SEC$, PLG$) — обычно кэш метаданных инструмента или драйвера.</summary>
    [Description("CATALOG")] Catalog = 1,

    /// <summary>Обращение к таблицам мониторинга (MON$) — опрос активности инструментами.</summary>
    [Description("MONITORING")] Monitoring = 2,

    /// <summary>Управление сессией и транзакцией: SET …, COMMIT, ROLLBACK, SAVEPOINT …</summary>
    [Description("SESSION")] Session = 3,
}
