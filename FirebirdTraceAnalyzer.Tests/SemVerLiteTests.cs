using FirebirdTraceAnalyzer.Core;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Сравнение версий для проверки обновлений: SemVer-формат MinVer (тег GitHub приходит с
/// префиксом 'v', dev-сборки — с pre-release «alpha.0.3» и build-metadata после '+').
/// </summary>
public sealed class SemVerLiteTests
{
    [Theory]
    [InlineData("1.19.0", "1.18.0", 1)]
    [InlineData("1.18.0", "1.19.0", -1)]
    [InlineData("1.18.0", "1.18.0", 0)]
    [InlineData("1.18.1", "1.18.0", 1)]
    [InlineData("2.0.0", "1.99.99", 1)]
    [InlineData("v1.19.0", "1.18.0", 1)]                // префикс 'v' из тега GitHub
    [InlineData("V1.19.0", "1.18.0", 1)]
    [InlineData("1.19.0+build.42", "1.19.0", 0)]        // build-metadata не влияет
    [InlineData("1.18.1-alpha.0.3", "1.18.0", 1)]       // pre-release новее предыдущего релиза
    [InlineData("1.18.1-alpha.0.3", "1.18.1", -1)]      // но старее своего релиза
    [InlineData("1.18.0-alpha", "1.18.0", -1)]          // без pre-release — новее
    [InlineData("1.18.1-beta", "1.18.1-alpha", 1)]      // beta лексически позже alpha
    [InlineData("1.18.1-alpha.0.10", "1.18.1-alpha.0.9", 1)]  // числовое сравнение, не строковое
    [InlineData("1.18.1-alpha.1", "1.18.1-alpha.0.9", 1)]     // меньше полей vs число
    public void Compare_MixedVersions_RankCorrectly(string left, string right, int expected)
    {
        Assert.Equal(expected, Math.Sign(SemVerLite.Compare(left, right)));
    }

    [Fact]
    public void IsNewer_DevBuildAgainstOlderRelease_IsTrue()
    {
        Assert.True(SemVerLite.IsNewer("1.18.1-alpha.0.3", "1.18.0"));
    }

    [Fact]
    public void IsNewer_DevBuildAgainstSameRelease_IsFalse()
    {
        Assert.False(SemVerLite.IsNewer("1.18.1-alpha.0.3", "1.18.1"));
    }

    [Theory]
    [InlineData(null, "1.0.0")]   // мусор/пустота = 0.0.0 — никогда не «новее»
    [InlineData("", "1.0.0")]
    [InlineData("   ", "1.0.0")]
    [InlineData("garbage", "0.0.1")]
    public void IsNewer_InvalidInput_NeverNewer(string? candidate, string current)
    {
        Assert.False(SemVerLite.IsNewer(candidate, current));
    }
}
