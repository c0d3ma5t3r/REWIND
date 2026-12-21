using Rewind.Core.Keys;

namespace Rewind.Core.Tests;

public class KeyFilesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rewind-keys-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Counts_keydb_disc_entries()
    {
        var path = Path.Combine(_dir, "KEYDB.cfg");
        File.WriteAllLines(path,
        [
            "; KEYDB.cfg comment",
            "0x0123456789ABCDEF0123456789ABCDEF01234567 = Movie One | D | 2010-01-01 | V | 0x00",
            "0xFEDCBA9876543210FEDCBA9876543210FEDCBA98 = Movie Two | D | 2011-01-01 | V | 0x00",
            "| DK | DEVICE_KEY 0x00",
        ]);

        var status = KeyFiles.ReadKeyDb(path);

        Assert.True(status.Exists);
        Assert.Equal(2, status.Entries);
    }

    [Fact]
    public void Reads_makemkv_key_presence()
    {
        var conf = Path.Combine(_dir, "settings.conf");
        File.WriteAllLines(conf, ["#", "# MakeMKV settings file", "#", "", "app_Key = \"T-abc\"", "app_DestinationType = \"2\""]);

        Assert.True(KeyFiles.ReadMakeMkvKey(conf).HasKey);
        Assert.False(KeyFiles.ReadMakeMkvKey(Path.Combine(_dir, "missing.conf")).HasKey);
    }
}
