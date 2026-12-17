using System.IO.Compression;
using System.Text;
using FirebirdTraceAnalyzer.Services;
using Xunit;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Сжатие откачанных архивов логов (NLog 6 не сжимает на ротации): АКТИВНЫЙ файл не трогается
/// (резолв через ResolveActiveLogFile — после дневной ротации активен номерной файл, а не база),
/// откачанные архивы gzip-уются и удаляются, существующие .gz пропускаются.
/// Имена файлов — как их реально создаёт NLog 6 (base_NN.log), не датированные.
/// </summary>
public sealed class LogCompressionTests
{
    private static string NewLogDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fta-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Write(string dir, string name, string content, DateTime? utcWrite = null)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content, Encoding.UTF8);
        if (utcWrite.HasValue)
            File.SetLastWriteTimeUtc(path, utcWrite.Value);
        return path;
    }

    private static string ReadGz(string path)
    {
        using var gz = File.OpenRead(path);
        using var gzip = new GZipStream(gz, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static readonly DateTime T0 = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Compresses_RolledArchives_KeepsActiveNumberedFile()
    {
        // Главный пин-тест: активный файл — номерной (после дневной ротации база мертва).
        // Сжатие обязано пережить его, а не базу.
        var dir = NewLogDir();
        try
        {
            var configured = Write(dir, "application.log", "DEAD BASE", T0);
            var rolled = Write(dir, "application_01.log", "ROLLED ARCHIVE", T0.AddHours(1));
            var active = Write(dir, "application_02.log", "LIVE", T0.AddHours(2));

            var compressed = LogConfiguration.CompressRolledArchives(configured);

            Assert.Equal(2, compressed);
            Assert.True(File.Exists(rolled + ".gz"));
            Assert.Equal("ROLLED ARCHIVE", ReadGz(rolled + ".gz")); // содержимое пережило сжатие
            Assert.False(File.Exists(rolled));                       // исходник удалён
            Assert.True(File.Exists(configured + ".gz"));
            Assert.Equal("LIVE", File.ReadAllText(active));          // активный файл не тронут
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
            var configured = Write(dir, "application.log", "DEAD BASE", T0);
            var gz = Write(dir, "application_01.log.gz", "GZ-PLACEHOLDER");
            var active = Write(dir, "application_02.log", "LIVE", T0.AddHours(1));

            LogConfiguration.CompressRolledArchives(configured);

            Assert.Equal("GZ-PLACEHOLDER", File.ReadAllText(gz)); // не переписан
            Assert.Equal("LIVE", File.ReadAllText(active));       // активный не тронут
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void BaseMissing_CompressesNothingLive()
    {
        // Базовый файл удалён вручную — активен номерной, и сжатие не имеет права его трогать
        // (иначе потеряны записи живой сессии).
        var dir = NewLogDir();
        try
        {
            var configured = Path.Combine(dir, "application.log");
            var live = Write(dir, "application_01.log", "LIVE", T0.AddHours(1));

            var compressed = LogConfiguration.CompressRolledArchives(configured);

            Assert.Equal(0, compressed);
            Assert.Equal("LIVE", File.ReadAllText(live));
            Assert.False(File.Exists(live + ".gz"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PrefixedSiblingFiles_AreNotCompressed()
    {
        // application.sanitized.log из гайда по багрепортам лежит в той же папке —
        // сжатие не имеет права трогать пользовательские файлы с чужими суффиксами.
        var dir = NewLogDir();
        try
        {
            var configured = Write(dir, "application.log", "DEAD BASE", T0);
            var rolled = Write(dir, "application_01.log", "ROLLED", T0.AddHours(1));
            var sanitized = Write(dir, "application.sanitized.log", "USER FILE", T0.AddHours(2));
            var active = Write(dir, "application_02.log", "LIVE", T0.AddHours(3));

            LogConfiguration.CompressRolledArchives(configured);

            Assert.Equal("USER FILE", File.ReadAllText(sanitized)); // не сжат и не удалён
            Assert.False(File.Exists(sanitized + ".gz"));
            Assert.True(File.Exists(rolled + ".gz"));               // свой архив сжат
            Assert.Equal("LIVE", File.ReadAllText(active));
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
