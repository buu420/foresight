using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace ChronoTriggerAccessibility.Mod.AudioDescriptions;

/// <summary>CT Explore rewrites ARC1 block offsets and gzip headers on installation.
/// Bind each ordered, zero-terminated path to its big-endian size and unpacked bytes.
/// No asset is extracted to disk, and no path from the archive is opened.</summary>
internal static class StoryResourceArchive
{
    private const int MaxIndex = 512 * 1024, MaxAsset = 16 * 1024 * 1024;

    internal static string ContentHash(Stream source, int expectedEntries)
    {
        Span<byte> header = stackalloc byte[16];
        source.Position = 0;
        source.ReadExactly(header);
        Decode(header, 0x19000000);
        var indexOffset = Int(header[8..]);
        var indexSize = Int(header[12..]);
        if (!header[..4].SequenceEqual("ARC1"u8) || Int(header[4..]) != source.Length ||
            indexOffset < 16 || indexSize is < 24 or > MaxIndex || indexOffset != source.Length - indexSize)
            throw new InvalidDataException("Invalid ARC1 directory bounds.");

        using var directory = new Block(source, indexOffset, indexSize, MaxIndex);
        var index = new byte[directory.ExpandedSize];
        using (var gzip = new GZipStream(directory, CompressionMode.Decompress))
        {
            gzip.ReadExactly(index);
            if (gzip.ReadByte() != -1) throw new InvalidDataException("Invalid ARC1 directory size.");
        }
        if (index.Length < 4 || Int(index) != expectedEntries || expectedEntries is < 1 or > 10000 ||
            4 + 12 * expectedEntries > index.Length)
            throw new InvalidDataException("Unexpected ARC1 file count.");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        ReadOnlySpan<byte> previous = default;
        long remaining = 512L * 1024 * 1024;
        for (var i = 0; i < expectedEntries; i++)
        {
            var row = index.AsSpan(4 + i * 12, 12);
            var path = Int(row);
            var offset = Int(row[4..]);
            var size = Int(row[8..]);
            if (path < 4 + 12 * expectedEntries || path >= index.Length ||
                offset < 16 || size is < 24 or > MaxAsset || offset > indexOffset - size)
                throw new InvalidDataException("Invalid ARC1 entry bounds.");
            var name = index.AsSpan(path, Math.Min(128, index.Length - path));
            var end = name.IndexOf((byte)0);
            if (end <= 0 || previous.SequenceCompareTo(name[..end]) >= 0)
                throw new InvalidDataException("Invalid or unordered ARC1 path.");
            previous = name[..end];
            hash.AppendData(name[..(end + 1)]);

            using var block = new Block(source, offset, size, MaxAsset);
            remaining -= block.ExpandedSize;
            if (remaining < 0) throw new InvalidDataException("ARC1 content exceeds the reviewed size limit.");
            BinaryPrimitives.WriteInt32BigEndian(buffer, block.ExpandedSize);
            hash.AppendData(buffer, 0, 4);
            using var gzip = new GZipStream(block, CompressionMode.Decompress);
            for (var left = block.ExpandedSize; left > 0;)
            {
                var count = Math.Min(buffer.Length, left);
                gzip.ReadExactly(buffer, 0, count);
                hash.AppendData(buffer, 0, count);
                left -= count;
            }
            if (gzip.ReadByte() != -1) throw new InvalidDataException("Invalid ARC1 asset size.");
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static int Int(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt32LittleEndian(bytes);

    private static uint Decode(Span<byte> bytes, uint seed)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            seed = unchecked(seed * 0x41c64e6d + 12345);
            bytes[i] ^= (byte)(seed >> 24);
        }
        return seed;
    }

    // Limit the inflater to a single block and keep large allocations out of the 32-bit game.
    private sealed class Block : Stream
    {
        private readonly Stream source;
        private uint seed;
        private int left;
        public int ExpandedSize { get; }

        public Block(Stream source, int offset, int size, int limit)
        {
            this.source = source;
            source.Position = offset;
            seed = 0x19000000u + (uint)offset;
            left = size;
            Span<byte> length = stackalloc byte[4];
            ReadExactly(length);
            ExpandedSize = BinaryPrimitives.ReadInt32BigEndian(length);
            if (ExpandedSize < 0 || ExpandedSize > limit) throw new InvalidDataException("Invalid ARC1 block size.");
        }

        public override int Read(Span<byte> buffer)
        {
            var count = source.Read(buffer[..Math.Min(buffer.Length, left)]);
            seed = Decode(buffer[..count], seed);
            left -= count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
