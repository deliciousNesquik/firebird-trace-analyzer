using FirebirdTraceAnalyzer.Models.Reports;
using FirebirdTraceAnalyzer.Services.Reports.BuiltInTemplates;
using FirebirdTraceParser.Models.Enums;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Каталог встроенных отчётов: SQL-топы расщеплены на пользовательские и системные варианты
/// (активный фильтр StatementKind), процедурные и ошибочные — без kind-фильтра (у процедурных
/// событий нет SQL-текста, классификация к ним неприменима).
/// </summary>
public sealed class BuiltInReportTemplatesTests
{
    private static readonly IReadOnlyList<ReportTemplate> All = BuiltInReportTemplates.GetAll();

    private static ReportFilterConfig KindFilter(string id) =>
        All.Single(t => t.Id == id).Filters!.Single(f => f.PropertyPath == "StatementKind");

    [Fact]
    public void GetAll_ContainsElevenUniqueTemplates()
    {
        Assert.Equal(11, All.Count);
        Assert.Equal(11, All.Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    public void SqlUserTemplates_FilterByUserKindOnly()
    {
        foreach (var id in new[] { "builtin_top5_statements", "builtin_sql_sum_execute_time", "builtin_sql_call_count" })
        {
            var kind = KindFilter(id);
            Assert.True(kind.IsActive);
            Assert.Equal(new object[] { StatementKind.User }, kind.SelectedValues);

            // Рядом всегда EventType-фильтр: до kind-фильтра доезжают только statement-события,
            // поэтому «не-statement» строки не теряются при включении kind-фильтра.
            var template = All.Single(t => t.Id == id);
            Assert.Contains(template.Filters!, f => f.PropertyPath == "EventType");
        }
    }

    [Fact]
    public void SqlSystemTemplates_FilterByCatalogMonitoringSession()
    {
        foreach (var id in new[] { "builtin_top5_statements_system", "builtin_sql_sum_execute_time_system", "builtin_sql_call_count_system" })
        {
            var kind = KindFilter(id);
            Assert.True(kind.IsActive);
            Assert.Equal(
                new object[] { StatementKind.Catalog, StatementKind.Monitoring, StatementKind.Session },
                kind.SelectedValues);
        }
    }

    [Fact]
    public void ProcedureAndErrorTemplates_HaveNoStatementKindFilter()
    {
        var sqlIds = new HashSet<string>
        {
            "builtin_top5_statements", "builtin_top5_statements_system",
            "builtin_sql_sum_execute_time", "builtin_sql_sum_execute_time_system",
            "builtin_sql_call_count", "builtin_sql_call_count_system"
        };

        foreach (var template in All.Where(t => !sqlIds.Contains(t.Id)))
            Assert.DoesNotContain(template.Filters!, f => f.PropertyPath == "StatementKind");
    }
}
