using FirebirdTraceParser.Models.Enums;
using FirebirdTraceParser.Models.Events;
using FirebirdTraceParser.Models.ValueObjects;
using Xunit;

namespace FirebirdTraceParser.Tests;

/// <summary>
/// Проекция <see cref="EventBase.StatementKind"/>: null у не-statement событий (фильтр исключает
/// их как «без значения»), классифицированное значение у statement-событий.
/// </summary>
public sealed class EventBaseStatementKindTests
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
        Assert.Equal(StatementKind.User, Stmt("SELECT 1 FROM CLIENTS").StatementKind);
    }

    [Fact]
    public void NonStatementEvents_HaveNullKind()
    {
        var init = new TraceInitEvent
        {
            Timestamp = T0, TraceId = 1, HexTraceId = "0x1", EventType = EventType.TraceInit,
            Session = new TraceSessionInfo { SessionId = 1 }
        };
        Assert.Null(init.StatementKind);

        var attach = new AttachDatabaseEvent
        {
            Timestamp = T0, TraceId = 1, HexTraceId = "0x1", EventType = EventType.AttachDatabase,
            Attachment = new AttachmentInfo
            {
                DatabasePath = "/db.fdb", AttachmentId = 1, User = "U", Role = "R",
                Charset = "UTF8", Protocol = "TCPv4", Address = "127.0.0.1", Port = 3050
            }
        };
        Assert.Null(attach.StatementKind);
    }
}
