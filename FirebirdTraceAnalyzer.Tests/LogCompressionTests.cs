using System.IO.Compression;
using System.Text;
using FirebirdTraceAnalyzer.Services;
using Xunit;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Сжатие откачанных архивов логов (NLog 6 не сжимает на ротации): активный файл не трогается,
/// откачанные архивы gzip-уются и удаляются, существующие .gz пропускаются.
/// </summary>
public sealed class LogCompressionTests
{
    private static string NewLogDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fta-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Write(string dir, string name, string content)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content, Encoding.UTF8);
        return path;
    }

    private static string ReadGz(string path)
    {
        using var gz = File.OpenRead(path);
        using var gzip = new GZipStream(gz, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [Fact]
    public void Compresses_RolledArchives_KeepsActiveFile()
    {
        var dir = NewLogDir();
        try
        {
            var active = Write(dir, "application.log", "ACTIVE");
            var rolled = Write(dir, "application.2026-12-06.log", "ROLLED ARCHIVE");

            var compressed = LogConfiguration.CompressRolledArchives(active);

            Assert.Equal(1, compressed);
            Assert.True(File.Exists(rolled + ".gz"));
            Assert.Equal("ROLLED ARCHIVE", ReadGz(rolled + ".gz")); // содержимое пережило сжатие
            Assert.False(File.Exists(rolled));                       // исходник удалён
            Assert.Equal("ACTIVE", File.ReadAllText(active));        // активный файл не тронут
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ExistingGzFiles_AreNotTouched()
    {
        var dir = NewLogDir();
        try
        {
            var active = Write(dir, "application.log", "ACTIVE");
            var gz = Write(dir, "application.2026-12-05.log.gz", "GZ-PLACEHOLDER");

            LogConfiguration.CompressRolledArchives(active);

            Assert.Equal("GZ-PLACEHOLDER", File.ReadAllText(gz)); // не переписан
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void MissingDirectory_ReturnsZero_WithoutThrowing()
    {
        Assert.Equal(0, LogConfiguration.CompressRolledArchives(
            Path.Combine(Path.GetTempPath(), "fta-missing-" + Guid.NewGuid().ToString("N"), "application.log")));
    }
}
