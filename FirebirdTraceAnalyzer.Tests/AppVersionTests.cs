using FirebirdTraceAnalyzer.Core;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Извлечение короткого коммита из build-metadata MinVer: на теге vX.Y.Z metadata нет
/// (окно «О программе» скрывает строку Commit), на локальных сборках — «+&lt;sha&gt;».
/// </summary>
public sealed class AppVersionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ParseCommit_NoInput_ReturnsNull(string? informationalVersion)
    {
        Assert.Null(AppVersion.ParseCommit(informationalVersion));
        Assert.Null(AppVersion.ParseFullCommit(informationalVersion));
    }

    [Theory]
    [InlineData("1.18.0")]                       // релизная сборка: metadata нет
    [InlineData("1.18.1-alpha.0.3")]             // pre-release без '+'
    public void ParseCommit_NoMetadata_ReturnsNull(string informationalVersion)
    {
        Assert.Null(AppVersion.ParseCommit(informationalVersion));
        Assert.Null(AppVersion.ParseFullCommit(informationalVersion));
    }

    [Fact]
    public void ParseCommit_ShaMetadata_ReturnsShortHash()
    {
        Assert.Equal("64ed1cb", AppVersion.ParseCommit(
            "1.18.1-alpha.0.3+64ed1cb65d855286d04409030ca2c7f8a3757d80"));
    }

    [Fact]
    public void ParseFullCommit_ShaMetadata_ReturnsFullHash()
    {
        Assert.Equal("64ed1cb65d855286d04409030ca2c7f8a3757d80", AppVersion.ParseFullCommit(
            "1.18.1-alpha.0.3+64ed1cb65d855286d04409030ca2c7f8a3757d80"));
    }

    [Fact]
    public void ParseCommit_ShortMetadata_ReturnsAsIs()
    {
        Assert.Equal("abc123", AppVersion.ParseCommit("1.2.3+abc123"));
        Assert.Equal("abc123", AppVersion.ParseFullCommit("1.2.3+abc123"));
    }
}
