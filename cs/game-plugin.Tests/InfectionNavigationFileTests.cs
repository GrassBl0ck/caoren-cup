using System.Text;
using CaotaiCup.Gamemodes.Infection;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class InfectionNavigationFileTests
{
    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    public void Read_combines_preload_and_inline_bytes_of_the_requested_map(uint version)
    {
        using var vpk = Package(version);
        Assert.Equal(new byte[] { 7, 8, 9 }, InfectionNavigationFile.ReadMapPackage(vpk, "de_cache"));
        vpk.Position = 0;
        Assert.Null(InfectionNavigationFile.ReadMapPackage(vpk, "de_dust2"));
    }

    [Fact]
    public void Rejects_duplicate_entries_truncated_data_and_non_inline_entries()
    {
        using var duplicate = Package(entries: 2);
        Assert.Throws<InvalidDataException>(() => InfectionNavigationFile.ReadMapPackage(duplicate, "de_cache"));
        using var truncated = Package();
        truncated.SetLength(truncated.Length - 1);
        Assert.Throws<InvalidDataException>(() => InfectionNavigationFile.ReadMapPackage(truncated, "de_cache"));
        using var external = Package(archive: 0);
        Assert.Throws<InvalidDataException>(() => InfectionNavigationFile.ReadMapPackage(external, "de_cache"));
    }

    [Fact]
    public void Loose_override_must_match_packed_mesh_exactly()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var maps = root.CreateSubdirectory("csgo/maps").FullName;
            var loose = Path.Combine(maps, "de_cache.nav");
            byte[] expected = [7, 8, 9];
            using var vpk = Package();
            File.WriteAllBytes(Path.Combine(maps, "de_cache.vpk"), vpk.ToArray());
            Assert.Equal(expected, InfectionNavigationFile.Read(root.FullName, "de_cache"));
            File.WriteAllBytes(loose, expected);
            Assert.Equal(expected, InfectionNavigationFile.Read(root.FullName, "de_cache"));
            File.WriteAllBytes(loose, [7, 9, 8]);
            Assert.Null(InfectionNavigationFile.Read(root.FullName, "de_cache"));
            Assert.Null(InfectionNavigationFile.Read(root.FullName, "../de_cache"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static MemoryStream Package(uint version = 2, ushort archive = 0x7fff, int entries = 1)
    {
        using var tree = new MemoryStream();
        using var names = new BinaryWriter(tree, Encoding.UTF8, leaveOpen: true);
        names.Write("nav\0maps\0"u8);
        for (int i = 0; i < entries; i++)
        {
            names.Write("de_cache\0"u8);
            names.Write(0u); // CRC
            names.Write((ushort)1);
            names.Write(archive);
            names.Write(1u); // data offset
            names.Write(2u);
            names.Write(ushort.MaxValue);
            names.Write((byte)7);
        }
        names.Write("\0\0\0"u8);

        var file = new MemoryStream();
        using var data = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
        data.Write(0x55aa1234u);
        data.Write(version);
        data.Write((uint)tree.Length);
        if (version == 2)
        {
            data.Write(3u);
            data.Write(new byte[12]);
        }
        data.Write(tree.ToArray());
        data.Write(new byte[] { 0, 8, 9 });
        file.Position = 0;
        return file;
    }
}
