namespace FirebirdTraceAnalyzer.Core;

/// <summary>
/// Троттлинг автопроверки обновлений: не чаще одного раза за <see cref="Interval"/>. Вынесен
/// из MainWindowViewModel в чистую функцию — здесь он тестируется, в VM нет. Штамп из будущего
/// (перевод часов) трактуется как «пора»: иначе пользователь застревал бы в блокировке до
/// момента, пока реальное время не догонит ошибочный штамп.
/// </summary>
public static class UpdateCheckThrottle
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>true, если автопроверку пора выполнять: штампа нет, прошло >= Interval или штамп из будущего.</summary>
    public static bool IsDue(DateTime? lastUtc, DateTime nowUtc) =>
        lastUtc is not { } last || nowUtc - last >= Interval || last > nowUtc;
}
