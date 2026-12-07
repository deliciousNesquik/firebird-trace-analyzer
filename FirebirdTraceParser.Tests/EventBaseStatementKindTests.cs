using FirebirdTraceParser.Models.Enums;
using FirebirdTraceParser.Models.Events;
using FirebirdTraceParser.Models.ValueObjects;
using Xunit;

namespace FirebirdTraceParser.Tests;

/// <summary>
/// Свойство <see cref="StatementEventBase.StatementKind"/> (фильтр «Statement Kind»):
/// классификация ленивая, мемоизированная и детерминированная по тексту SQL.
/// Объявлено на StatementEventBase, а не на EventBase: фильтры — пересечение полей видимых
/// типов событий, поэтому фильтр появляется только на statement-вью (решение владельца UX).
/// </summary>
public sealed class StatementEventKindTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 9, 0, 0);

    private static StatementFinishEvent Stmt(string sql) => new()
    {
        Timestamp = T0, TraceId = 1, HexTraceId = "0x1", EventType = EventType.ExecuteStatementFinish,
        Attachment = new AttachmentInfo
        {
            DatabasePath = "/db.fdb", AttachmentId = 1, User = "U", Role = "R",
            Charset = "UTF8", Protocol = "TCPv4", Address = "127.0.0.1", Port = 3050
        },
        Transaction = null,
        Sql = sql,
        Parameters = [],
        Performance = new PerformanceInfo { ExecuteMs = 1, FetchCount = 0, ReadCount = 0, WriteCount = 0, MarkCount = 0 }
    };

    [Fact]
    public void StatementEvent_Classifies_ItsSql()
    {
        Assert.Equal(StatementKind.Catalog, Stmt("SELECT 1 FROM RDB$RELATIONS").StatementKind);
        Assert.Equal(StatementKind.Monitoring, Stmt("SELECT 1 FROM MON$ATTACHMENTS").StatementKind);
        Assert.Equal(StatementKind.Session, Stmt("SET TIMEOUT 60").StatementKind);
        Assert.Equal(StatementKind.User, Stmt("SELECT 1 FROM CLIENTS").StatementKind);
    }

    [Fact]
    public void Classification_IsMemoized_AndStable()
    {
        // Два обращения к свойству дают одно значение (мемоизация), текст иммутабелен.
        var evt = Stmt("SELECT 1 FROM RDB$RELATIONS");
        var first = evt.StatementKind;
        Assert.Equal(first, evt.StatementKind);
        Assert.Equal(StatementKind.Catalog, first);
    }
}
