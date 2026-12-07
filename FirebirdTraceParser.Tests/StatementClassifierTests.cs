using FirebirdTraceParser.Classification;
using FirebirdTraceParser.Models.Enums;
using Xunit;

namespace FirebirdTraceParser.Tests;

/// <summary>
/// Таблица классификации SQL-высказываний: Session-глаголы, DDL-override, зарезервированные
/// префиксы RDB$/MON$/SEC$/PLG$ с exception-листом (RDB$DATABASE и т.п. — рабочее SQL),
/// код-вью (литералы, комментарии, вложенность). Матрица ложных срабатываний — по ревизии
/// советника; известное ограничение: литерал 'RDB$X' даёт Catalog (зафиксировано тестом).
/// </summary>
public sealed class StatementClassifierTests
{
    [Theory]
    [InlineData("SELECT R.RDB$FIELD_NAME FIELDNAME, R.RDB$NULL_FLAG FROM RDB$RELATION_FIELDS R", StatementKind.Catalog)]
    [InlineData("select r.rdb$field_name from rdb$relation_fields r", StatementKind.Catalog)]
    [InlineData("SELECT \"rdb$Types\" FROM T", StatementKind.Catalog)] // кавычки не мешают: префикс-подстрока
    [InlineData("SELECT SEC$USER_NAME FROM SEC$USERS", StatementKind.Catalog)]
    [InlineData("SELECT A.MON$SERVER_PID FROM MON$ATTACHMENTS A WHERE A.MON$ATTACHMENT_ID = CURRENT_CONNECTION", StatementKind.Monitoring)]
    [InlineData("EXECUTE BLOCK AS BEGIN SELECT 1 FROM MON$STATEMENTS; END", StatementKind.Monitoring)]
    [InlineData("SELECT 1 FROM RDB$RELATIONS R JOIN MON$ATTACHMENTS A ON 1=0", StatementKind.Monitoring)] // MON$ приоритетнее Catalog
    [InlineData("SET TRANSACTION READ COMMITTED", StatementKind.Session)]
    [InlineData("SET TIMEOUT 60", StatementKind.Session)]
    [InlineData("SET LOCK TIMEOUT 10", StatementKind.Session)]
    [InlineData("COMMIT RETAIN", StatementKind.Session)]
    [InlineData("ROLLBACK TO SAVEPOINT S1", StatementKind.Session)]
    [InlineData("RELEASE SAVEPOINT S1", StatementKind.Session)]
    [InlineData("UNDO SAVEPOINT S1", StatementKind.Session)]
    [InlineData("ALTER SESSION RESET", StatementKind.Session)]
    [InlineData("  /* комментарий инструмента */\n  COMMIT", StatementKind.Session)] // комментарий перед головой
    [InlineData("-- порт инструмента\nSET TIMEOUT 60", StatementKind.Session)]
    [InlineData("SELECT GEN_ID(G, 1) FROM RDB$DATABASE", StatementKind.Catalog)] // RDB$DATABASE — не whitelist: пробы/GEN_ID — шум
    [InlineData("select current_role from rdb$database", StatementKind.Catalog)] // реальный кейс владельца (lowercase)
    [InlineData("SELECT 1 FROM RDB$DATABASE", StatementKind.Catalog)] // keepalive-проба
    [InlineData("UPDATE T SET A = 1 WHERE RDB$DB_KEY = ?", StatementKind.User)] // whitelist: DB_KEY
    [InlineData("UPDATE T SET A = RDB$GET_CONTEXT('USER_SESSION', 'X')", StatementKind.User)] // whitelist: контекст
    [InlineData("UPDATE T SET A = RDB$SET_CONTEXT('USER_SESSION', 'X', 1)", StatementKind.User)] // whitelist: контекст
    [InlineData("SELECT R.RDB$RECORD_VERSION FROM T R", StatementKind.User)] // whitelist: RECORD_VERSION
    [InlineData("INSERT INTO LOG(TXT) VALUES ('FROM RDB$RELATIONS')", StatementKind.User)] // литерал вырезан
    [InlineData("SELECT 'it''s RDB$X' FROM T", StatementKind.User)] // '' внутри литерала
    [InlineData("SELECT \"RDB$X\" FROM T", StatementKind.Catalog)] // «…» в диалекте 3 — идентификатор
    [InlineData("/* MON$X */ SELECT 1", StatementKind.User)] // комментарий вырезан
    [InlineData("UPDATE T SET NOTE = 'SET TRANSACTION' WHERE ID = 1", StatementKind.User)] // SET внутри литерала
    [InlineData("EXECUTE BLOCK AS BEGIN EXECUTE STATEMENT 'SET TRANSACTION'; END", StatementKind.User)] // SET в литерале
    [InlineData("INSERT INTO G VALUES (GEN_ID(RDB$17, 1))", StatementKind.User)] // цифра после $
    [InlineData("SELECT SUMMON$TOTAL FROM T", StatementKind.User)] // префикс не на границе идентификатора
    [InlineData("EXECUTE BLOCK AS BEGIN EXIT; END", StatementKind.User)]
    [InlineData("CREATE PROCEDURE P AS BEGIN SELECT 1 FROM RDB$RELATIONS; END", StatementKind.User)] // DDL-override
    [InlineData("GRANT SELECT ON T TO USER_U", StatementKind.User)]
    [InlineData("CREATE TABLE MON$FAKE (ID INT)", StatementKind.User)] // DDL-override важнее префикса
    [InlineData("", StatementKind.User)]
    [InlineData("   ", StatementKind.User)]
    public void Classify_MatchesExpectedKind(string sql, StatementKind expected)
    {
        Assert.Equal(expected, StatementClassifier.Classify(sql));
    }

    [Fact]
    public void Classify_Null_ReturnsUser()
    {
        Assert.Equal(StatementKind.User, StatementClassifier.Classify(null));
    }

    [Fact]
    public void UnterminatedLiteral_DoesNotThrow()
    {
        // Сервер обрезает текст по max_sql_length: незакрытый литерал поглощает остаток — не падаем.
        Assert.Equal(StatementKind.User, StatementClassifier.Classify("SELECT 'RDB$UNFINISHED"));
    }

    [Fact]
    public void NestedBlockComments_AreHandled()
    {
        // RDB$X внутри открытого вложенного комментария — не код.
        Assert.Equal(StatementKind.User, StatementClassifier.Classify("SELECT 1 /* /* RDB$X */ */ FROM T"));
        // Комментарий закрыт — ссылка на каталог в коде.
        Assert.Equal(StatementKind.Catalog, StatementClassifier.Classify("SELECT 1 /* комментарий */ FROM RDB$RELATIONS"));
    }

    [Fact]
    public void AdversarialInput_CompletesFast()
    {
        var sql = string.Create(1_000_000, 'x', static (span, _) => span.Fill('x'));
        Assert.Equal(StatementKind.User, StatementClassifier.Classify(sql));
    }
}
