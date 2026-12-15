using System.Net;
using System.Net.Http;
using FirebirdTraceAnalyzer.Core;
using FirebirdTraceAnalyzer.Services;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Проверка обновлений через GitHub Releases API: разбор ответа (/releases/latest) и HTTP-путь
/// целиком через подменный HttpMessageHandler (статусы 200/403/404, сетевые ошибки, таймаут).
/// </summary>
public sealed class UpdateCheckServiceTests
{
    /// <summary>Подменный транспорт: отдаёт готовый ответ (или бросает) и запоминает запрос.</summary>
    private sealed class FakeHandler(Func<HttpResponseMessage> response) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            return Task.FromResult(response());
        }
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json) => new(statusCode)
    {
        Content = new StringContent(json)
    };

    private const string ValidReleaseJson =
        """{"tag_name": "v1.19.0", "html_url": "https://github.com/deliciousNesquik/firebird-trace-analyzer/releases/tag/v1.19.0"}""";

    // --- ParseLatest (чистый разбор) -------------------------------------------------------

    [Fact]
    public void ParseLatest_ValidResponse_ReturnsVersionAndUrl()
    {
        var result = UpdateCheckService.ParseLatest(ValidReleaseJson);

        Assert.True(result.Success);
        Assert.Equal("1.19.0", result.LatestVersion);
        Assert.Equal("https://github.com/deliciousNesquik/firebird-trace-analyzer/releases/tag/v1.19.0",
            result.ReleaseUrl);
    }

    [Fact]
    public void ParseLatest_MissingTagName_ReturnsFailure()
    {
        var result = UpdateCheckService.ParseLatest("""{"html_url": "https://example.com"}""");

        Assert.False(result.Success);
        Assert.Null(result.LatestVersion);
        Assert.Null(result.ReleaseUrl);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("""{"tag_name": 42}""")]   // tag_name не строка: GetString() бросил бы InvalidOperationException
    public void ParseLatest_Garbage_ReturnsFailure(string json)
    {
        var result = UpdateCheckService.ParseLatest(json);

        Assert.False(result.Success);
        Assert.Null(result.LatestVersion);
    }

    [Fact]
    public void ParseLatest_EmptyTagName_ReturnsFailure()
    {
        var result = UpdateCheckService.ParseLatest("""{"tag_name": ""}""");

        Assert.False(result.Success);
    }

    // --- CheckLatestAsync (HTTP-путь через FakeHandler) ------------------------------------

    [Fact]
    public async Task CheckLatestAsync_OK_ReturnsParsedResult()
    {
        var handler = new FakeHandler(() => JsonResponse(HttpStatusCode.OK, ValidReleaseJson));

        var result = await new UpdateCheckService(handler).CheckLatestAsync();

        Assert.True(result.Success);
        Assert.Equal("1.19.0", result.LatestVersion);
        // Целевой URL и обязательный для GitHub API User-Agent (без него — HTTP 403).
        Assert.Equal(AppLinks.ApiLatestRelease, handler.LastRequest!.RequestUri!.ToString());
        Assert.StartsWith("FirebirdTraceAnalyzer/",
            handler.LastRequest.Headers.UserAgent.ToString());
    }

    [Fact]
    public async Task CheckLatestAsync_RepeatedCallsWithinTtl_HitNetworkOnce()
    {
        // Повторные открытия «О программе» не должны прожигать квоту GitHub API.
        var handler = new FakeHandler(() => JsonResponse(HttpStatusCode.OK, ValidReleaseJson));
        var service = new UpdateCheckService(handler);

        var first = await service.CheckLatestAsync();
        var second = await service.CheckLatestAsync();

        Assert.Equal(1, handler.Calls);
        Assert.Equal(first.LatestVersion, second.LatestVersion);
    }

    [Fact]
    public async Task CheckLatestAsync_FailuresAreCachedToo_SecondCallSkipsNetwork()
    {
        // Исчерпанная квота (403) не должна молотиться повторными открытиями диалога.
        var handler = new FakeHandler(() => new HttpResponseMessage(HttpStatusCode.Forbidden));
        var service = new UpdateCheckService(handler);

        var first = await service.CheckLatestAsync();
        var second = await service.CheckLatestAsync();

        Assert.Equal(1, handler.Calls);
        Assert.False(first.Success);
        Assert.False(second.Success);
    }

    [Fact]
    public async Task CheckLatestAsync_RateLimited403_ReturnsFailure()
    {
        var handler = new FakeHandler(() => new HttpResponseMessage(HttpStatusCode.Forbidden));

        var result = await new UpdateCheckService(handler).CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Null(result.LatestVersion);
    }

    [Fact]
    public async Task CheckLatestAsync_ServerError_ReturnsFailure()
    {
        var handler = new FakeHandler(() => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var result = await new UpdateCheckService(handler).CheckLatestAsync();

        Assert.False(result.Success);
    }

    [Fact]
    public async Task CheckLatestAsync_NetworkError_ReturnsFailure()
    {
        var handler = new FakeHandler(() => throw new HttpRequestException("offline"));

        var result = await new UpdateCheckService(handler).CheckLatestAsync();

        Assert.False(result.Success);
    }

    [Fact]
    public async Task CheckLatestAsync_Timeout_ReturnsFailure()
    {
        // Таймаут HttpClient приходит как TaskCanceledException — контракт «не бросает» должен
        // держать и его (вызов уходит в async void путь старта).
        var handler = new FakeHandler(() => throw new TaskCanceledException());

        var result = await new UpdateCheckService(handler).CheckLatestAsync();

        Assert.False(result.Success);
    }

    // --- CommitExistsAsync -----------------------------------------------------------------

    [Fact]
    public async Task CommitExistsAsync_OK_ReturnsTrue()
    {
        var handler = new FakeHandler(() => new HttpResponseMessage(HttpStatusCode.OK));

        var result = await new UpdateCheckService(handler).CommitExistsAsync("64ed1cb65d855286d04409030ca2c7f8a3757d80");

        Assert.True(result);
        Assert.Equal($"{AppLinks.ApiCommitsBase}/64ed1cb65d855286d04409030ca2c7f8a3757d80",
            handler.LastRequest!.RequestUri!.ToString());
    }

    [Fact]
    public async Task CommitExistsAsync_RepeatedCallsWithinTtl_HitNetworkOnce()
    {
        var handler = new FakeHandler(() => new HttpResponseMessage(HttpStatusCode.OK));
        var service = new UpdateCheckService(handler);
        var sha = "64ed1cb65d855286d04409030ca2c7f8a3757d80";

        var first = await service.CommitExistsAsync(sha);
        var second = await service.CommitExistsAsync(sha);

        Assert.Equal(1, handler.Calls);
        Assert.True(first);
        Assert.True(second);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]     // короткий sha, которого нет в репозитории
    [InlineData(HttpStatusCode.UnprocessableEntity)] // GitHub отвечает 422 на неизвестный sha
    public async Task CommitExistsAsync_CommitMissing_ReturnsFalse(HttpStatusCode status)
    {
        var handler = new FakeHandler(() => new HttpResponseMessage(status));

        var result = await new UpdateCheckService(handler).CommitExistsAsync("0000000deadbeef");

        Assert.False(result);
    }

    [Fact]
    public async Task CommitExistsAsync_NetworkError_ReturnsFalse()
    {
        var handler = new FakeHandler(() => throw new HttpRequestException("offline"));

        var result = await new UpdateCheckService(handler).CommitExistsAsync("64ed1cb65d855286d04409030ca2c7f8a3757d80");

        Assert.False(result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CommitExistsAsync_BlankSha_ReturnsFalseWithoutRequest(string? sha)
    {
        var handler = new FakeHandler(() => throw new InvalidOperationException("request must not be sent"));

        var result = await new UpdateCheckService(handler).CommitExistsAsync(sha!);

        Assert.False(result);
        Assert.Null(handler.LastRequest);
    }
}
