using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using AfterClean.Windows.Archives;

namespace AfterClean.Core.Tests.Windows;

/// <summary>Builds small real archives. Contents are plain text.</summary>
internal static class ArchiveFixtures
{
    public static readonly (string Name, string Content)[] Files =
        [("docs/읽어보기.txt", "hello world"), ("empty.txt", ""), ("b.txt", "second file")];

    public static void CreateZip(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        zip.CreateEntry("docs/");
        foreach (var (name, content) in Files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    }

    /// <summary>Uses the tar tool that is part of Windows and macOS, which can write 7Z, or else 7-Zip.</summary>
    public static void CreateSevenZip(string path, string workFolder)
    {
        foreach (var (name, content) in Files)
        {
            var file = Path.Combine(workFolder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }

        string[] names = ["docs", "empty.txt", "b.txt"];
        var exitCode = Run(
            OperatingSystem.IsMacOS() ? "/usr/bin/tar" : Path.Combine(Environment.SystemDirectory, "tar.exe"), ["--format", "7zip", "-cf", path, .. names]);
        var sevenZip = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");
        if (exitCode != 0 && File.Exists(sevenZip))
        {
            // The tar tool of the English Windows on GitHub's servers crashes here.
            File.Delete(path);
            exitCode = Run(sevenZip, ["a", "-t7z", "-bso0", path, .. names]);
        }

        Assert.Equal(0, exitCode);

        int Run(string program, string[] arguments)
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments)
            {
                CreateNoWindow = true,
                WorkingDirectory = workFolder,
            })!;
            process.WaitForExit();
            return process.ExitCode;
        }
    }

    /// <summary>Minimal RAR 5 archive with stored files, written from the published format.</summary>
    public static byte[] CreateRar(bool withChecksums = true, ulong archiveFlags = 0, ulong lastFileFlags = 0, string? service = null)
    {
        using var rar = new MemoryStream();
        rar.Write("Rar!\x1A\x07\x01\0"u8);
        WriteBlock(rar, [.. Vint(1), .. Vint(0), .. Vint(archiveFlags)], []);
        for (var i = 0; i < Files.Length; i++)
        {
            var data = Encoding.UTF8.GetBytes(Files[i].Content);
            var name = Encoding.UTF8.GetBytes(Files[i].Name);
            var headerFlags = 2 | (i == Files.Length - 1 ? lastFileFlags : 0);
            byte[] header =
            [
                .. Vint(2), .. Vint(headerFlags), .. Vint((ulong)data.Length),
                .. Vint(withChecksums ? 4u : 0u), .. Vint((ulong)data.Length), .. Vint(0x20),
                .. withChecksums ? BitConverter.GetBytes(Crc32.Compute(data)) : [],
                .. Vint(0), .. Vint(0), .. Vint((ulong)name.Length), .. name,
            ];
            WriteBlock(rar, header, data);
        }

        if (service is not null)
        {
            byte[] serviceHeader =
            [
                .. Vint(3), .. Vint(2), .. Vint(4), .. Vint(0), .. Vint(4), .. Vint(0), .. Vint(0), .. Vint(0),
                .. Vint((ulong)service.Length), .. Encoding.ASCII.GetBytes(service),
            ];
            WriteBlock(rar, serviceHeader, "data"u8.ToArray());
        }

        WriteBlock(rar, [.. Vint(5), .. Vint(0), .. Vint(0)], []);
        return rar.ToArray();
    }

    /// <summary>The same files as RAR 4, whose blocks are built in another way.</summary>
    public static byte[] CreateRar4(string? service = null)
    {
        using var rar = new MemoryStream();
        rar.Write("Rar!\x1A\x07\0"u8);
        WriteBlock4(rar, 0x73, 0, new byte[6], []);
        foreach (var (name, content) in Files)
        {
            WriteEntry(0x74, name.Replace("읽어보기", "readme"), Encoding.UTF8.GetBytes(content));
        }

        if (service is not null)
        {
            WriteEntry(0x7A, service, "data"u8.ToArray());
        }

        WriteBlock4(rar, 0x7B, 0x4000, [], []);
        return rar.ToArray();

        void WriteEntry(byte type, string name, byte[] data)
        {
            var nameBytes = Encoding.ASCII.GetBytes(name);
            WriteBlock4(rar, type, 0x8000,
            [
                .. BitConverter.GetBytes(data.Length), .. BitConverter.GetBytes(data.Length), 2,
                .. BitConverter.GetBytes(Crc32.Compute(data)), .. new byte[4], 29, 0x30,
                .. BitConverter.GetBytes((ushort)nameBytes.Length), .. BitConverter.GetBytes(0x20), .. nameBytes,
            ], data);
        }
    }

    private static void WriteBlock4(Stream stream, byte type, ushort flags, byte[] header, byte[] data)
    {
        byte[] block =
            [type, .. BitConverter.GetBytes(flags), .. BitConverter.GetBytes((ushort)(header.Length + 7)), .. header];
        stream.Write(BitConverter.GetBytes((ushort)Crc32.Compute(block)));
        stream.Write(block);
        stream.Write(data);
    }

    private static void WriteBlock(Stream stream, byte[] header, byte[] data)
    {
        byte[] sized = [.. Vint((ulong)header.Length), .. header];
        stream.Write(BitConverter.GetBytes(Crc32.Compute(sized)));
        stream.Write(sized);
        stream.Write(data);
    }

    private static byte[] Vint(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            bytes.Add((byte)((value & 0x7F) | (value > 0x7F ? 0x80u : 0)));
            value >>= 7;
        }
        while (value > 0);
        return [.. bytes];
    }

    /// <summary>Marked as encrypted in the headers. The data itself is not meaningful.</summary>
    public static byte[] CreateEncrypted(string type)
    {
        switch (type)
        {
            case "zip":
            {
                using var stream = new MemoryStream();
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using var entry = zip.CreateEntry("a.txt", CompressionLevel.NoCompression).Open();
                    entry.Write(new byte[16]);
                }

                var bytes = stream.ToArray();
                bytes[6] |= 1;
                bytes[bytes.AsSpan().IndexOf("PK\x01\x02"u8) + 8] |= 1;
                return bytes;
            }

            case "rar":
            {
                using var rar = new MemoryStream();
                rar.Write("Rar!\x1A\x07\x01\0"u8);
                WriteBlock(rar, [.. Vint(1), .. Vint(0), .. Vint(0)], []);
                // With a password check value, as archivers write it. Without one the library
                // does not report the encryption (D18).
                byte[] check = [1, 2, 3, 4, 5, 6, 7, 8];
                byte[] record =
                [
                    .. Vint(1), .. Vint(0), .. Vint(1), 15, .. new byte[32], .. check, .. SHA256.HashData(check)[..4],
                ];
                byte[] extra = [.. Vint((ulong)record.Length), .. record];
                byte[] header =
                [
                    .. Vint(2), .. Vint(3), .. Vint((ulong)extra.Length), .. Vint(16), .. Vint(4), .. Vint(16),
                    .. Vint(0x20), 1, 2, 3, 4, .. Vint(0), .. Vint(0), .. Vint(5), .. "a.txt"u8, .. extra,
                ];
                WriteBlock(rar, header, new byte[16]);
                WriteBlock(rar, [.. Vint(5), .. Vint(0), .. Vint(0)], []);
                return rar.ToArray();
            }

            default:
            {
                var name = Encoding.Unicode.GetBytes("a.txt\0");
                byte[] header =
                [
                    0x01, 0x04,
                    0x06, 0, 1, 0x09, 16, 0, // packed streams
                    0x07, 0x0B, 1, 0, 1, 0x24, 0x06, 0xF1, 0x07, 0x01, 2, 0, 0, 0x0C, 16, 0x0A, 1, 1, 2, 3, 4, 0, // AES
                    0x08, 0,
                    0,
                    0x05, 1, 0x11, (byte)(name.Length + 1), 0, .. name, 0,
                    0,
                ];
                byte[] next =
                [
                    .. BitConverter.GetBytes(16UL), .. BitConverter.GetBytes((ulong)header.Length),
                    .. BitConverter.GetBytes(Crc32.Compute(header)),
                ];
                return
                [
                    0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4, .. BitConverter.GetBytes(Crc32.Compute(next)), .. next,
                    .. new byte[16], .. header,
                ];
            }
        }
    }
}
