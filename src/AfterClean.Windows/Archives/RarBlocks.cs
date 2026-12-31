using System.Buffers.Binary;
using System.Text;
using AfterClean.Core.Archives;

namespace AfterClean.Windows.Archives;

/// <summary>
/// Follows the blocks of a RAR file from the first to the end block and checks each header's
/// checksum, before the library sees the file. From a damaged file the library may never return,
/// or it lists less without saying so. It also does not tell of blocks that hold more than files,
/// such as NTFS streams. Archives without an end block, such as very old ones, are not supported.
/// </summary>
internal static class RarBlocks
{
    private const int MaxHeaderBytes = 2 * 1024 * 1024;
    private const int MaxBlocks = 2 * HeaderLimits.MaxEntries;

    /// <summary>Returns the number of files and folders, for comparison with the library.</summary>
    public static (ListingStatus Status, int Entries) Check(Stream stream)
    {
        try
        {
            stream.Position = 0;
            var signature = Read(stream, 7);
            return signature.AsSpan().SequenceEqual("Rar!\x1A\x07\0"u8) ? CountVersion4(stream)
                : signature.AsSpan().SequenceEqual("Rar!\x1A\x07\x01"u8) && stream.ReadByte() == 0 ? CountVersion5(stream)
                : Failed(ListingStatus.Unreadable);
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            return Failed(ListingStatus.Unreadable);
        }
    }

    private static (ListingStatus Status, int Entries) Failed(ListingStatus status) => (status, 0);

    private static (ListingStatus Status, int Entries) CountVersion5(Stream stream)
    {
        var files = 0;
        for (var i = 0; i < MaxBlocks; i++)
        {
            var checksum = BinaryPrimitives.ReadUInt32LittleEndian(Read(stream, 4));
            var sizeBytes = new List<byte>();
            do
            {
                sizeBytes.Add(Read(stream, 1)[0]);
            }
            while (sizeBytes[^1] >= 0x80 && sizeBytes.Count < 3);

            var at = 0;
            var size = Vint([.. sizeBytes], ref at);
            if (size is 0 or > MaxHeaderBytes)
            {
                return Failed(ListingStatus.Unreadable);
            }

            var header = Read(stream, (int)size);
            if (Crc32.Compute([.. sizeBytes, .. header]) != checksum)
            {
                return Failed(ListingStatus.Unreadable);
            }

            at = 0;
            var type = Vint(header, ref at);
            var flags = Vint(header, ref at);
            if ((flags & 1) != 0)
            {
                Vint(header, ref at); // size of the extra area
            }

            var data = (flags & 2) != 0 ? Vint(header, ref at) : 0;
            switch (type)
            {
                case 1 when (Vint(header, ref at) & 1) != 0:
                    return Failed(ListingStatus.MultiVolume);
                case 1: // archive
                    break;
                case 4: // everything that follows is encrypted
                    return Failed(ListingStatus.Encrypted);
                case 2: // file or folder
                    files++;
                    break;
                case 3 when IsHarmless(ServiceName(header, at)):
                    break;
                case 5: // end; 1 means that another volume follows
                    return Vint(header, ref at) == 0 ? (ListingStatus.Complete, files) : Failed(ListingStatus.MultiVolume);
                default:
                    return Failed(ListingStatus.Unreadable);
            }

            Skip(stream, data);
        }

        return Failed(ListingStatus.Unreadable);
    }

    private static string ServiceName(byte[] header, int at)
    {
        var flags = Vint(header, ref at);
        Vint(header, ref at); // unpacked size
        Vint(header, ref at); // attributes
        at += ((flags & 2) != 0 ? 4 : 0) + ((flags & 4) != 0 ? 4 : 0); // time, checksum
        Vint(header, ref at); // compression
        Vint(header, ref at); // system
        var length = (int)Vint(header, ref at);
        return Encoding.ASCII.GetString(header, at, length);
    }

    private static (ListingStatus Status, int Entries) CountVersion4(Stream stream)
    {
        const int fileHeaderSize = 32;
        var files = 0;
        for (var i = 0; i < MaxBlocks; i++)
        {
            var start = Read(stream, 7);
            var type = start[2];
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(start.AsSpan(3));
            var size = BinaryPrimitives.ReadUInt16LittleEndian(start.AsSpan(5));
            if (size < start.Length)
            {
                return Failed(ListingStatus.Unreadable);
            }

            byte[] header = [.. start, .. Read(stream, size - start.Length)];
            if ((ushort)Crc32.Compute(header.AsSpan(2)) != BinaryPrimitives.ReadUInt16LittleEndian(header))
            {
                return Failed(ListingStatus.Unreadable);
            }

            var isEntry = type is 0x74 or 0x7A;
            ulong data = isEntry || (flags & 0x8000) != 0 ? BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(7)) : 0;
            var isLarge = isEntry && (flags & 0x100) != 0;
            if (isLarge)
            {
                data |= (ulong)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(fileHeaderSize)) << 32;
            }

            switch (type)
            {
                case 0x73 when (flags & 0x80) != 0: // everything that follows is encrypted
                    return Failed(ListingStatus.Encrypted);
                case 0x73 when (flags & 1) != 0:
                    return Failed(ListingStatus.MultiVolume);
                case 0x73: // archive
                case 0x75 or 0x76 or 0x78 or 0x79: // comment, author, recovery record, signature
                    break;
                case 0x74: // file or folder
                    files++;
                    break;
                case 0x7A when IsHarmless(Encoding.ASCII.GetString(
                    header, fileHeaderSize + (isLarge ? 8 : 0), BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26)))):
                    break;
                case 0x7B: // end; 1 means that another volume follows
                    return (flags & 1) == 0 ? (ListingStatus.Complete, files) : Failed(ListingStatus.MultiVolume);
                default:
                    return Failed(ListingStatus.Unreadable);
            }

            Skip(stream, data);
        }

        return Failed(ListingStatus.Unreadable);
    }

    /// <summary>Comment, quick open list, recovery record, permissions and owner. Not streams.</summary>
    private static bool IsHarmless(string service) => service is "CMT" or "QO" or "RR" or "ACL" or "UOW";

    private static ulong Vint(byte[] data, ref int at)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var next = data[at++];
            value |= (ulong)(next & 0x7F) << shift;
            if (next < 0x80)
            {
                return value;
            }
        }

        throw new InvalidDataException();
    }

    private static byte[] Read(Stream stream, int count)
    {
        var data = new byte[count];
        stream.ReadExactly(data);
        return data;
    }

    private static void Skip(Stream stream, ulong count)
    {
        if (count > (ulong)(stream.Length - stream.Position))
        {
            throw new EndOfStreamException();
        }

        stream.Position += (long)count;
    }
}
