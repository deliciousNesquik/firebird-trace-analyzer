using System.Net;
using System.Net.Http;
using System.Text.Json;
using FirebirdTraceAnalyzer.Core;
using FirebirdTraceAnalyzer.Interfaces;
using NLog;

namespace FirebirdTraceAnalyzer.Services;

/// <summary>
/// Проверка обновлений и коммитов через GitHub API (без своего сервера). Неаутентифицированный
/// лимит API — 60 запросов/час/IP, плюс secondary-лимиты на серию подряд идущих запросов:
/// поэтому результаты кэшируются в памяти на <see cref="CacheTtl"/> — повторные открытия «О
/// программе» в пределах TTL ходят в сеть только один раз. Клиент HTTP один на сервис:
/// keep-alive переиспользует TCP/TLS-соединение между вызовами и открытиями диалога (первая
/// проверка за сессию платит полный рукопожатие+RTT сети, последующие — копейки). Кэш живёт
/// в singleton-сервисе и доступен только с UI-потока (старт, тосты, меню) — блокировки не
/// нужны. Оба метода никогда не бросают: любая неудача (сеть, таймаут, 403/404) — это
/// «не удалось проверить».
/// </summary>
public sealed class UpdateCheckService : IUpdateCheckService
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LatestTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CommitTimeout = TimeSpan.FromSeconds(3);

    private readonly HttpMessageHandler? _handler;

    // Общий клиент (Timeout = Infinite — таймаут задаётся per-request через linked CTS):
    // пересоздание клиента на каждый вызов рвало keep-alive-соединение и добавляло новый
    // TCP/TLS-рукопожатие каждому открытию диалога.
    private HttpClient? _client;

    // Неудачи кэшируются наравне с успехами — иначе исчерпанная квота прожигалась бы
    // повторными открытиями диалога.
    private (UpdateCheckResult Result, DateTime At)? _latestCache;
    private (string Sha, bool Exists, DateTime At)? _commitCache;

    /// <param name="handler">Шов для тестов: подменяет HTTP-транспорт. null → реальный HttpClient.</param>
    public UpdateCheckService(HttpMessageHandler? handler = null)
    {
        _handler = handler;
    }

    private HttpClient Client => _client ??= _handler is null
        ? new HttpClient { Timeout = Timeout.InfiniteTimeSpan }
        : new HttpClient(_handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<UpdateCheckResult> CheckLatestAsync(CancellationToken cancellationToken = default)
    {
        if (_latestCache is { } hit && DateTime.UtcNow - hit.At < CacheTtl)
            return hit.Result;

        var result = await CheckLatestCoreAsync(cancellationToken);
        _latestCache = (result, DateTime.UtcNow);
        return result;
    }

    public async Task<bool> CommitExistsAsync(string fullSha, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fullSha))
            return false;

        if (_commitCache is { } hit && hit.Sha == fullSha && DateTime.UtcNow - hit.At < CacheTtl)
            return hit.Exists;

        var exists = await CommitExistsCoreAsync(fullSha, cancellationToken);
        _commitCache = (fullSha, exists, DateTime.UtcNow);
        return exists;
    }

    private async Task<UpdateCheckResult> CheckLatestCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Таймаут per-request через linked CTS: клиент общий (Infinite), а лимиты у методов
            // разные; токен живёт до конца чтения тела.
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(LatestTimeout);
            var client = Client;

            using var request = CreateRequest(AppLinks.ApiLatestRelease);
            using var response = await client.SendAsync(request, cts.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                await LogNonOkAsync(response, "Update check");
                return new UpdateCheckResult(false, null, null);
            }

            var json = await response.Content.ReadAsStringAsync(cts.Token);
            return ParseLatest(json);
        }
        catch (Exception ex)
        {
            // Контракт интерфейса: метод не бросает. Вызывающие уходят в async void путь старта
            // и fire-and-forget, поэтому ловим всё — любая ошибка означает «не удалось проверить».
            Logger.Debug(ex, "Update check failed (offline, timeout or cancelled)");
            return new UpdateCheckResult(false, null, null);
        }
    }

    private async Task<bool> CommitExistsCoreAsync(string fullSha, CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(CommitTimeout);
            var client = Client;

            using var request = CreateRequest($"{AppLinks.ApiCommitsBase}/{fullSha}");
            using var response = await client.SendAsync(request, cts.Token);

            if (response.StatusCode == HttpStatusCode.OK)
                return true;

            await LogNonOkAsync(response, "Commit check");
            return false;
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Commit check failed (offline, timeout or cancelled)");
            return false;
        }
    }

    // GitHub API отклоняет запросы без User-Agent с 403. UA ставится на сам запрос, а не на
    // DefaultRequestHeaders: в .NET 10 дефолтные заголовки HttpClient вливаются на реальном
    // транспорте — подменный HttpMessageHandler в тестах их не увидит.
    private static HttpRequestMessage CreateRequest(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"FirebirdTraceAnalyzer/{AppVersion.Current}");
        return request;
    }

    /// <summary>
    /// Диагностика неочевидных не-200 (исчерпанная квота IP, secondary-лимит, прокси): в лог
    /// идут заголовки лимита и тело ответа — по нему GitHub пишет точную причину отказа.
    /// </summary>
    private static async Task LogNonOkAsync(HttpResponseMessage response, string operation)
    {
        var headers = new[]
            {
                "X-RateLimit-Limit", "X-RateLimit-Remaining", "X-RateLimit-Reset", "Retry-After"
            }
            .Select(h => response.Headers.Contains(h)
                ? $"{h}={string.Join(",", response.Headers.GetValues(h))}"
                : null)
            .Where(s => s is not null);

        var body = response.Content is null
            ? string.Empty
            : await response.Content.ReadAsStringAsync();

        Logger.Info("{Operation}: GitHub returned HTTP {StatusCode} ({Headers}) body: {Body}",
            operation, (int)response.StatusCode,
            string.Join(", ", headers),
            body.Length > 300 ? body[..300] : body);
    }

    /// <summary>Разбор ответа /releases/latest: нужны только tag_name и html_url.</summary>
    public static UpdateCheckResult ParseLatest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var t) &&
                      t.ValueKind == JsonValueKind.String
                ? t.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(tag))
                return new UpdateCheckResult(false, null, null);

            var version = tag.TrimStart('v', 'V');
            var url = root.TryGetProperty("html_url", out var u) &&
                      u.ValueKind == JsonValueKind.String
                ? u.GetString()
                : null;
            return new UpdateCheckResult(true, version,
                string.IsNullOrWhiteSpace(url) ? null : url);
        }
        catch (JsonException)
        {
            return new UpdateCheckResult(false, null, null);
        }
    }
}
