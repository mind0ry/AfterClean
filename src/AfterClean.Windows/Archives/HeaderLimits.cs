using System.Buffers.Binary;
using AfterClean.Core.Archives;

namespace AfterClean.Windows.Archives;

/// <summary>
/// Looks at the few bytes that say how large an archive's directory is, before a library loads
/// all of it. Refuses anything unusual. A crafted 7Z can still state a huge number of files in a
/// small header, or nest compressed headers. The app's heap limit (runtimeconfig.template.json)
/// turns that into an ordinary failure to read the listing.
/// </summary>
internal static class HeaderLimits
{
    public const int MaxDirectoryBytes = 16 * 1024 * 1024;

    /// <summary>Files and folders together.</summary>
    public const int MaxEntries = 2 * ArchiveListing.MaxFiles;

    private const int MaxDictionaryBytes = 64 * 1024 * 1024;
    private const int EndRecordSize = 22;
    private const int LocatorSize = 20;
    private const int Zip64RecordSize = 56;

    public static ListingStatus CheckZip(Stream stream)
    {
        var tail = new byte[(int)Math.Min(stream.Length, EndRecordSize + ushort.MaxValue + LocatorSize)];
        stream.Position = stream.Length - tail.Length;
        stream.ReadExactly(tail);

        // The last signature is the one that .NET uses.
        var at = tail.AsSpan().LastIndexOf("PK\x05\x06"u8);
        if (at < 0
            || at + EndRecordSize > tail.Length
            || at + EndRecordSize + U16(tail, at + 20) != tail.Length)
        {
            return ListingStatus.Unreadable;
        }

        long end = stream.Length - tail.Length + at;
        long disk = U16(tail, at + 4), directoryDisk = U16(tail, at + 6);
        ulong here = U16(tail, at + 8), total = U16(tail, at + 10);
        ulong size = U32(tail, at + 12), offset = U32(tail, at + 16);
        if (at >= LocatorSize && tail.AsSpan(at - LocatorSize).StartsWith("PK\x06\x07"u8))
        {
            var locator = at - LocatorSize;
            var position = BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(locator + 8));
            if (U32(tail, locator + 4) != 0 || U32(tail, locator + 16) > 1)
            {
                return ListingStatus.MultiVolume;
            }

            end -= LocatorSize + Zip64RecordSize;
            if (end < 0 || position != (ulong)end)
            {
                return ListingStatus.Unreadable;
            }

            var record = new byte[Zip64RecordSize];
            stream.Position = end;
            stream.ReadExactly(record);
            if (!record.AsSpan().StartsWith("PK\x06\x06"u8))
            {
                return ListingStatus.Unreadable;
            }

            var plain = (disk, directoryDisk, here, total, size, offset);
            (disk, directoryDisk) = (U32(record, 16), U32(record, 20));
            here = BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(24));
            total = BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(32));
            size = BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(40));
            offset = BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(48));

            if (disk != 0 || directoryDisk != 0)
            {
                return ListingStatus.MultiVolume;
            }

            // Both records must say the same, or the library might use the one not checked here.
            if (!Agrees((ulong)plain.disk, (ulong)disk, ushort.MaxValue)
                || !Agrees((ulong)plain.directoryDisk, (ulong)directoryDisk, ushort.MaxValue)
                || !Agrees(plain.here, here, ushort.MaxValue)
                || !Agrees(plain.total, total, ushort.MaxValue)
                || !Agrees(plain.size, size, uint.MaxValue)
                || !Agrees(plain.offset, offset, uint.MaxValue))
            {
                return ListingStatus.Unreadable;
            }
        }

        if (disk != 0 || directoryDisk != 0 || here != total)
        {
            return ListingStatus.MultiVolume;
        }

        // The directory has to fill exactly the space before its end record, so that the stated
        // size is also the most that can be read.
        return size > MaxDirectoryBytes || total > MaxEntries ? ListingStatus.TooLarge
            : offset + size != (ulong)end ? ListingStatus.Unreadable
            : ListingStatus.Complete;
    }

    public static ListingStatus CheckSevenZip(Stream stream)
    {
        var (status, header) = ReadStoredHeader(stream);
        return status != ListingStatus.Complete ? status
            : header[0] switch
            {
                0x01 => ListingStatus.Complete,
                0x17 => CheckCompressedHeader(new(header), out _),
                _ => ListingStatus.Unreadable,
            };
    }

    /// <summary>The header with the file list, unpacked. Only after <see cref="CheckSevenZip"/>.</summary>
    public static byte[] ReadSevenZipHeader(Stream stream)
    {
        var (_, header) = ReadStoredHeader(stream);
        if (header[0] == 0x01)
        {
            return header;
        }

        CheckCompressedHeader(new(header), out var packed);
        stream.Position = 32 + (long)packed.Position;
        var data = new byte[checked((int)packed.Size)];
        stream.ReadExactly(data);
        using var unpacked = new SharpCompress.Compressors.LZMA.LzmaStream(
            packed.Properties, new MemoryStream(data), data.Length, (long)packed.UnpackedSize);
        var result = new byte[(int)packed.UnpackedSize];
        unpacked.ReadExactly(result);
        return result;
    }

    private static (ListingStatus Status, byte[] Header) ReadStoredHeader(Stream stream)
    {
        var start = new byte[32];
        stream.Position = 0;
        stream.ReadExactly(start);
        var offset = BinaryPrimitives.ReadUInt64LittleEndian(start.AsSpan(12));
        var size = BinaryPrimitives.ReadUInt64LittleEndian(start.AsSpan(20));
        if (!start.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C])
            || size == 0
            || offset > (ulong)stream.Length
            || size > (ulong)stream.Length)
        {
            return (ListingStatus.Unreadable, []);
        }

        if (size > MaxDirectoryBytes)
        {
            return (ListingStatus.TooLarge, []);
        }

        var header = new byte[(int)size];
        stream.Position = 32 + (long)offset;
        stream.ReadExactly(header);
        return (ListingStatus.Complete, header);
    }

    /// <summary>Accepts the only form in common use: one LZMA stream.</summary>
    private static ListingStatus CheckCompressedHeader(
        Reader r, out (ulong Position, ulong Size, byte[] Properties, ulong UnpackedSize) packed)
    {
        packed = default;
        r.Expect(0x17);
        r.Expect(0x06); // pack info
        var position = r.Number();
        if (r.Number() != 1)
        {
            return ListingStatus.Unreadable;
        }

        r.Expect(0x09);
        var size = r.Number();
        if (r.Peek() == 0x0A)
        {
            r.Byte();
            r.Expect(1); // all defined
            r.Skip(4);
        }

        r.Expect(0);
        r.Expect(0x07); // folders
        r.Expect(0x0B);
        r.Expect(1);
        r.Expect(0);
        if (r.Number() != 1)
        {
            return ListingStatus.Encrypted; // A second coder is there to encrypt.
        }

        r.Expect(0x23); // a simple coder with a 3 byte ID and properties
        r.Expect(0x03);
        r.Expect(0x01);
        r.Expect(0x01);
        r.Expect(5);
        var mode = r.Byte();
        var dictionary = r.UInt32();
        r.Expect(0x0C);
        var unpackedSize = r.Number();
        packed = (position, size, [mode, .. BitConverter.GetBytes(dictionary)], unpackedSize);
        return unpackedSize > MaxDirectoryBytes || size > MaxDirectoryBytes || dictionary > MaxDictionaryBytes
            ? ListingStatus.TooLarge : ListingStatus.Complete;
    }

    private static bool Agrees(ulong plain, ulong zip64, ulong placeholder) => plain == placeholder || plain == zip64;

    private static ushort U16(byte[] data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));

    private static uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));

    internal sealed class Reader(byte[] data)
    {
        private int _at;

        public bool IsAtEnd => _at == data.Length;

        public bool TryNumber(out ulong value)
        {
            var extra = 0;
            while (extra < 8 && (data[_at] & (0x80 >> extra)) != 0)
            {
                extra++;
            }

            value = _at + extra < data.Length ? Number() : 0;
            return _at > 0;
        }

        public byte Peek() => data[_at];

        public byte Byte() => data[_at++];

        public void Skip(int count) => _at += count;

        public uint UInt32()
        {
            Skip(4);
            return U32(data, _at - 4);
        }

        public void Expect(byte value)
        {
            if (Byte() != value)
            {
                throw new InvalidDataException();
            }
        }

        /// <summary>The leading ones of the first byte tell how many bytes follow.</summary>
        public ulong Number()
        {
            var first = Byte();
            ulong value = 0;
            for (var i = 0; i < 8; i++)
            {
                var mask = 0x80 >> i;
                if ((first & mask) == 0)
                {
                    return value | ((ulong)(first & (mask - 1)) << (8 * i));
                }

                value |= (ulong)Byte() << (8 * i);
            }

            return value;
        }
    }
}
