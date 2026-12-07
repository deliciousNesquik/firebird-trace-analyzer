using FirebirdTraceParser.Models.Enums;

namespace FirebirdTraceParser.Classification;

/// <summary>
/// Классифицирует текст SQL-высказывания по происхождению (<see cref="StatementKind"/>).
/// Чистая функция текста: без состояния, без аллокаций, потокобезопасна. Правила — код, а не
/// rules.json: классификация меняется только с версией приложения, а засеянная в AppData
/// пользовательская копия rules.json при апгрейде не обновляется.
/// <para>
/// Порядок правил, побеждает первое сработавшее:
/// 1. <b>Session</b> — первое ключевое слово управляет сессией/транзакцией (SET, COMMIT,
///    ROLLBACK, SAVEPOINT, RELEASE, UNDO, ALTER SESSION).
/// 2. <b>User (DDL-override)</b> — первое ключевое слово CREATE/DROP/RECREATE/COMMENT/GRANT/
///    REVOKE/DECLARE: тело DDL может ссылаться на каталог, но само высказывание — рабочее.
/// 3. <b>Monitoring</b> — в тексте есть идентификатор с префиксом MON$ (приоритетнее Catalog).
/// 4. <b>Catalog</b> — идентификатор с префиксом RDB$/SEC$/PLG$, кроме исключений
///    (RDB$DATABASE, RDB$DB_KEY, RDB$RECORD_VERSION, RDB$GET_CONTEXT, RDB$SET_CONTEXT —
///    доступны и в рабочем SQL, к каталогу не относятся).
/// 5. <b>User</b> — всё остальное (EXECUTE BLOCK, DML любой формы, пустой текст).
/// </para>
/// Перед поиском строится «код-вью»: строковые литералы ('…' с удвоением '', «…» — литерал
/// в диалекте 1), однострочные (--) и вложенные блочные (/* */) комментарии исключаются.
/// Известное ограничение: незакрытый литерал/комментарий (сервер обрезает текст по
/// max_sql_length) поглощает остаток текста.
/// </summary>
public static class StatementClassifier
{
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;

    /// <summary>Возвращает происхождение высказывания; пустой текст — <see cref="StatementKind.User"/>.</summary>
    public static StatementKind Classify(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return StatementKind.User;

        var text = sql.AsSpan();
        var head = SkipLeadingTrivia(text);

        if (IsSessionHead(head))
            return StatementKind.Session;

        if (IsDdlHead(head))
            return StatementKind.User;

        return ScanCodeView(head);
    }

    /// <summary>
    /// Сканирует код-вью на идентификаторы с зарезервированными префиксами. MON$ — сразу
    /// Monitoring; SEC$/PLG$/RDB$ — Catalog, кроме исключений. Литералы и комментарии
    /// пропускаются, вложенность блочных комментариев учитывается.
    /// </summary>
    private static StatementKind ScanCodeView(ReadOnlySpan<char> text)
    {
        var catalog = false;
        var i = 0;

        while (i < text.Length)
        {
            var c = text[i];

            // Строковый литерал: '…' с '' как экранированной кавычкой.
            if (c == '\'')
            {
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '\'')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '\'') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }

            // «…»: в диалекте 3 это идентификатор (ссылка на таблицу — участвует в классификации),
            // в диалекте 1 — литерал; различить без знания диалекта нельзя, считаем идентификатором.
            // Пропускаем только саму кавычку.

            // Однострочный комментарий.
            if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                var lineEnd = text[i..].IndexOf('\n');
                if (lineEnd < 0) break;
                i += lineEnd;
                continue;
            }

            // Блочный комментарий с вложенностью.
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var depth = 1;
                i += 2;
                while (i < text.Length && depth > 0)
                {
                    if (text[i] == '*' && i + 1 < text.Length && text[i + 1] == '/') { depth--; i += 2; }
                    else if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*') { depth++; i += 2; }
                    else i++;
                }
                continue;
            }

            if (c == '$')
            {
                // Префикс — три буквы слева от '$'; перед префиксом должна быть граница
                // идентификатора (SUMMON$TOTAL не Monitoring). После '$' — буква:
                // RDB$17 — legacy-генератор, не идентификатор каталога.
                var start = i - 3;
                var hasLetterAfter = i + 1 < text.Length && char.IsAsciiLetter(text[i + 1]);

                if (start >= 0 && (start == 0 || !IsIdentifierChar(text[start - 1])) && hasLetterAfter)
                {
                    var prefix = text.Slice(start, 3);

                    if (prefix.Equals("MON", IgnoreCase))
                        return StatementKind.Monitoring;

                    if ((prefix.Equals("SEC", IgnoreCase) || prefix.Equals("PLG", IgnoreCase)
                        || (prefix.Equals("RDB", IgnoreCase) && !IsNonCatalogRdb(text, i + 1)))
                        && !catalog)
                    {
                        catalog = true;
                    }
                }

                i++;
                continue;
            }

            i++;
        }

        return catalog ? StatementKind.Catalog : StatementKind.User;
    }

    /// <summary>RDB$DB_KEY, RDB$RECORD_VERSION, RDB$GET_CONTEXT, RDB$SET_CONTEXT — доступны
    /// и в рабочем SQL (WHERE RDB$DB_KEY = ?, RDB$SET_CONTEXT(…)), к каталогу не относятся.
    /// RDB$DATABASE в список НЕ входит: «select current_role from rdb$database» и keepalive-пробы
    /// «select … from rdb$database» — драйверный шум, а не рабочее SQL (проверено на реальном
    /// трейсе).</summary>
    private static bool IsNonCatalogRdb(ReadOnlySpan<char> text, int nameStart)
    {
        var end = nameStart;
        while (end < text.Length && IsIdentifierChar(text[end]))
            end++;

        var name = text[nameStart..end];

        return name.Equals("DB_KEY", IgnoreCase)
            || name.Equals("RECORD_VERSION", IgnoreCase)
            || name.Equals("GET_CONTEXT", IgnoreCase)
            || name.Equals("SET_CONTEXT", IgnoreCase);
    }

    /// <summary>Пропускает начальные пробелы и комментарии: высказывание может начинаться
    /// после комментария инструмента.</summary>
    private static ReadOnlySpan<char> SkipLeadingTrivia(ReadOnlySpan<char> sql)
    {
        var rest = sql.TrimStart();

        while (rest.Length >= 2)
        {
            if (rest[0] == '-' && rest[1] == '-')
            {
                var lineEnd = rest.IndexOf('\n');
                if (lineEnd < 0)
                    return ReadOnlySpan<char>.Empty;

                rest = rest[(lineEnd + 1)..].TrimStart();
                continue;
            }

            if (rest[0] == '/' && rest[1] == '*')
            {
                var depth = 1;
                var i = 2;
                while (i < rest.Length && depth > 0)
                {
                    if (rest[i] == '*' && i + 1 < rest.Length && rest[i + 1] == '/') { depth--; i += 2; }
                    else if (rest[i] == '/' && i + 1 < rest.Length && rest[i + 1] == '*') { depth++; i += 2; }
                    else i++;
                }

                rest = rest[i..].TrimStart();
                continue;
            }

            return rest;
        }

        return rest;
    }

    /// <summary>Первое ключевое слово управляет сессией/транзакцией?</summary>
    private static bool IsSessionHead(ReadOnlySpan<char> sql)
    {
        var word = FirstWord(sql);

        if (word.Equals("SET", IgnoreCase) || word.Equals("COMMIT", IgnoreCase)
            || word.Equals("ROLLBACK", IgnoreCase) || word.Equals("SAVEPOINT", IgnoreCase)
            || word.Equals("RELEASE", IgnoreCase) || word.Equals("UNDO", IgnoreCase))
            return true;

        // ALTER SESSION {RESET | CLOSE} — сброс сессии в пулах подключений;
        // прочий ALTER — DDL (правило 2).
        return word.Equals("ALTER", IgnoreCase)
            && FirstWord(sql[word.Length..].TrimStart()).Equals("SESSION", IgnoreCase);
    }

    /// <summary>Первое ключевое слово — DDL? Тело DDL не сканируется: ссылки на каталог внутри
    /// CREATE PROCEDURE — часть рабочего определения.</summary>
    private static bool IsDdlHead(ReadOnlySpan<char> sql)
    {
        var word = FirstWord(sql);

        return word.Equals("CREATE", IgnoreCase) || word.Equals("DROP", IgnoreCase)
            || word.Equals("RECREATE", IgnoreCase) || word.Equals("COMMENT", IgnoreCase)
            || word.Equals("GRANT", IgnoreCase) || word.Equals("REVOKE", IgnoreCase)
            || word.Equals("DECLARE", IgnoreCase);
    }

    private static ReadOnlySpan<char> FirstWord(ReadOnlySpan<char> text)
    {
        var length = 0;
        while (length < text.Length && char.IsAsciiLetter(text[length]))
            length++;

        return text[..length];
    }

    private static bool IsIdentifierChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || c == '_' || c == '$';
}
