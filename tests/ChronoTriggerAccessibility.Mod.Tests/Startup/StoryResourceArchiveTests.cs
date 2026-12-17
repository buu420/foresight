using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ChronoTriggerAccessibility.Mod.AudioDescriptions;
using Xunit;

namespace ChronoTriggerAccessibility.Mod.Tests.Startup;

public sealed class StoryResourceArchiveTests
{
    private static readonly (string Name, string Text)[] Files =
    [
        ("Game/actor.png", "sprite"),
        ("Game/field/atel/Atel_0324.dat", "curtains"),
        ("Localize/en/msg/menu.txt", "Configurações de Tela\nResolução"),
        ("empty", ""),
    ];

    [Fact]
    public void VerifiedContentSurvivesDifferentPackingAndEmptyFiles()
    {
        using var expected = new MemoryStream();
        var size = new byte[4];
        foreach (var (name, text) in Files)
        {
            var data = Encoding.UTF8.GetBytes(text);
            expected.Write(Encoding.ASCII.GetBytes(name + "\0"));
            BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
            expected.Write(size);
            expected.Write(data);
        }
        var hash = Convert.ToHexString(SHA256.HashData(expected.ToArray()));
        foreach (var level in new[] { CompressionLevel.NoCompression, CompressionLevel.SmallestSize })
        {
            using var archive = Build(Files, level);
            Assert.Equal(hash, StoryResourceArchive.ContentHash(archive, Files.Length));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ChangesToGraphicsScriptsOrTranslationInvalidateTheProfile(int index)
    {
        var changed = Files.ToArray();
        changed[index].Text += "!";
        using var a = Build(Files);
        using var b = Build(changed);
        Assert.NotEqual(StoryResourceArchive.ContentHash(a, Files.Length), StoryResourceArchive.ContentHash(b, Files.Length));
    }

    [Fact]
    public void RejectsDuplicateNamesUnexpectedCountsAndBrokenBlocks()
    {
        using var duplicate = Build([Files[0], Files[0]]);
        Assert.Throws<InvalidDataException>(() => StoryResourceArchive.ContentHash(duplicate, 2));
        using var missing = Build(Files);
        Assert.Throws<InvalidDataException>(() => StoryResourceArchive.ContentHash(missing, Files.Length + 1));
        foreach (var index in new[] { 0, 4, 8, 12, 16, 20 })
        {
            using var damaged = Build(Files);
            damaged.GetBuffer()[index] ^= 0xff;
            Assert.Throws<InvalidDataException>(() => StoryResourceArchive.ContentHash(damaged, Files.Length));
        }
    }

    [Fact]
    public async Task UnreviewedArchiveDoesNotEnableStoryActions()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "resources.bin");
        try
        {
            using var archive = Build(Files);
            File.WriteAllBytes(path, archive.ToArray());
            var log = new List<string>();
            Assert.False(await StoryActionAssets.VerifyAsync(dir.FullName, log.Add));
            Assert.Single(log);
        }
        finally { File.Delete(path); dir.Delete(); }
    }

    private static MemoryStream Build((string Name, string Text)[] entries, CompressionLevel level = CompressionLevel.Fastest)
    {
        var archive = new MemoryStream();
        archive.Position = 16;
        using var index = new MemoryStream();
        using var rows = new BinaryWriter(index);
        using var names = new MemoryStream();
        rows.Write(entries.Length);
        foreach (var (name, text) in entries)
        {
            rows.Write(4 + 12 * entries.Length + (int)names.Length);
            names.Write(Encoding.ASCII.GetBytes(name + "\0"));
            rows.Write((int)archive.Position);
            rows.Write(Block(Encoding.UTF8.GetBytes(text)));
        }
        index.Write(names.ToArray());
        var start = (int)archive.Position;
        var length = Block(index.ToArray());
        var header = new byte[16];
        "ARC1"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), (int)archive.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), start);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), length);
        Transform(header, 0);
        archive.Position = 0;
        archive.Write(header);
        archive.Position = 0;
        return archive;

        int Block(byte[] bytes)
        {
            using var output = new MemoryStream();
            output.Write(new byte[4]);
            // GZipStream emits no member for a zero-byte write. ARC1 carries a complete empty member.
            if (bytes.Length == 0) output.Write(Convert.FromHexString("1F8B08000000000000FF03000000000000000000"));
            else using (var gzip = new GZipStream(output, level, leaveOpen: true)) gzip.Write(bytes);
            var data = output.ToArray();
            BinaryPrimitives.WriteInt32BigEndian(data, bytes.Length);
            Transform(data, (int)archive.Position);
            archive.Write(data);
            return data.Length;
        }
    }

    private static void Transform(byte[] bytes, int offset)
    {
        var seed = (uint)(0x19000000 + offset);
        for (var i = 0; i < bytes.Length; i++)
        {
            seed = unchecked(seed * 1103515245 + 12345);
            bytes[i] ^= (byte)(seed >> 24);
        }
    }
}
