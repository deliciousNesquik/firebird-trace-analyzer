using FirebirdTraceAnalyzer.Core;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Троттлинг автопроверки обновлений: раз в сутки; штамп из будущего (перевод часов) — «пора»,
/// иначе пользователь застревает в блокировке до истечения ошибочного штампа.
/// </summary>
public sealed class UpdateCheckThrottleTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void IsDue_NoStamp_Due()
    {
        Assert.True(UpdateCheckThrottle.IsDue(null, Now));
    }

    [Fact]
    public void IsDue_OneHourAgo_NotDue()
    {
        Assert.False(UpdateCheckThrottle.IsDue(Now.AddHours(-1), Now));
    }

    [Fact]
    public void IsDue_JustBeforeInterval_NotDue()
    {
        Assert.False(UpdateCheckThrottle.IsDue(Now.AddMinutes(-23).AddHours(-23), Now));
    }

    [Fact]
    public void IsDue_ExactlyInterval_Due()
    {
        Assert.True(UpdateCheckThrottle.IsDue(Now.AddHours(-24), Now));
    }

    [Fact]
    public void IsDue_MoreThanInterval_Due()
    {
        Assert.True(UpdateCheckThrottle.IsDue(Now.AddDays(-7), Now));
    }

    [Fact]
    public void IsDue_StampInFuture_Due()
    {
        // Перевод часов назад оставил штамп «из будущего» — проверка не должна блокироваться.
        Assert.True(UpdateCheckThrottle.IsDue(Now.AddDays(30), Now));
    }
}
