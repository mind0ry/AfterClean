using AfterClean.Core.Archives;
using AfterClean.Core.Files;
using AfterClean.Mac.Files;
using AfterClean.Windows.Archives;
using Microsoft.Win32.SafeHandles;

namespace AfterClean.Mac.Archives;

/// <summary>Reads extracted files. Never changes them and never follows a link.</summary>
internal sealed class MacOutputReader(MacScope scope, TimeProvider clock) : IExtractionOutputReader
{
    private const int BufferSize = 1024 * 1024;

    public OutputStatus Check(string destination, IReadOnlyDictionary<string, long> expected)
    {
        try
        {
            return Find(destination, expected, out _);
        }
        catch (Exception)
        {
            return OutputStatus.Incomplete;
        }
    }

    public IReadOnlyDictionary<string, FileSnapshot?> FindExisting(
        string destination, IReadOnlyDictionary<string, long> expected, DateTimeOffset before)
    {
        var existing = new Dictionary<string, FileSnapshot?>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in expected.Keys.GroupBy(k => Path.GetDirectoryName(k) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            if (!scope.IsFolderInScope(Path.Combine(destination, folder.Key)))
            {
                continue; // Missing, or refused later by the other checks.
            }

            foreach (var relative in folder)
            {
                try
                {
                    var path = destination + '/' + relative;
                    var facts = Native.Read(path);
                    if (GetWrittenTime(path, facts) < before)
                    {
                        existing[relative] = facts.Snapshot;
                    }
                }
                catch (Exception)
                {
                    // Missing, or its folder is closed: Archive Utility does that for a moment
                    // while it extracts. An old file is still refused by ReadAsync, which judges
                    // every file by its own times.
                }
            }
        }

        return existing;
    }

    public async Task<ExtractionOutput> ReadAsync(
        string destination,
        IReadOnlyDictionary<string, long> expected,
        DateTimeOffset since,
        CancellationToken cancellationToken)
    {
        var contentRead = false;
        try
        {
            var status = Find(destination, expected, out var found);
            if (status != OutputStatus.Complete)
            {
                return ExtractionOutput.Of(status);
            }

            // One busy file must not cause the others to be read again and again.
            if (found.Any(f => !IsSettled(f.Facts)))
            {
                return ExtractionOutput.Of(OutputStatus.NotSettled);
            }

            var files = new List<ExtractedFile>(found.Count);
            var snapshots = new Dictionary<string, FileSnapshot>(found.Count, StringComparer.OrdinalIgnoreCase);
            var buffer = new byte[BufferSize];
            foreach (var (relative, path, facts) in found)
            {
                contentRead = true;
                uint crc;
                if (facts.IsLink)
                {
                    crc = Crc32.Compute(Native.ReadLink(path));
                }
                else
                {
                    using var handle = Native.Open(path);
                    if (Native.Read(handle) != facts)
                    {
                        return ExtractionOutput.Of(OutputStatus.NotSettled) with { ContentRead = true };
                    }

                    crc = await ReadCrcAsync(handle, buffer, cancellationToken).ConfigureAwait(false);
                }

                // The system's change time shows every write, even one that restores the write time.
                if (Native.Read(path) != facts)
                {
                    return ExtractionOutput.Of(OutputStatus.NotSettled) with { ContentRead = true };
                }

                files.Add(new(
                    relative, facts.Snapshot.Size, crc, CreatedInSession: GetWrittenTime(path, facts) >= since, facts.IsLink));
                snapshots.Add(path, facts.Snapshot);
            }

            return new(OutputStatus.Complete, files, snapshots) { ContentRead = true };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return ExtractionOutput.Of(OutputStatus.Incomplete) with { ContentRead = contentRead };
        }
    }

    /// <summary>
    /// When the file came into its folder or was written. Not the change time, which also moves
    /// when only an attribute changes, for example because a file is opened. A write time in the
    /// future comes from the archive and says nothing. Null means unknown.
    /// </summary>
    private DateTimeOffset? GetWrittenTime(string path, FileFacts facts) =>
        Native.GetAddedTime(path) is not { } added ? null
        : facts.Snapshot.LastWriteUtc > added && facts.Snapshot.LastWriteUtc <= clock.GetUtcNow()
            ? facts.Snapshot.LastWriteUtc : added;

    private bool IsSettled(FileFacts facts) =>
        facts.ChangedAt <= clock.GetUtcNow() - ArchiveExtractionDetector.QuietPeriod;

    private OutputStatus Find(
        string destination,
        IReadOnlyDictionary<string, long> expected,
        out List<(string Relative, string Path, FileFacts Facts)> found)
    {
        found = [];
        foreach (var folder in expected.GroupBy(
            e => Path.GetDirectoryName(e.Key) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var path = Path.Combine(destination, folder.Key);
            if (!scope.IsFolderInScope(path))
            {
                return Directory.Exists(path) ? OutputStatus.OutOfScope : OutputStatus.Incomplete;
            }

            // Names come from the folder, not from the archive.
            var present = Directory.EnumerateFileSystemEntries(path, "*", new EnumerationOptions { AttributesToSkip = 0 })
                .ToDictionary(f => Path.GetFileName(f).Normalize(), StringComparer.OrdinalIgnoreCase);
            foreach (var (relative, size) in folder)
            {
                if (!present.TryGetValue(Path.GetFileName(relative), out var name)
                    || Native.Read(name) is not { IsPlaceholder: false } facts
                    || !(facts.IsFile || facts.IsLink)
                    || !scope.IsOnVolume(facts)
                    || facts.Snapshot.Size != size)
                {
                    return OutputStatus.Incomplete;
                }

                found.Add((relative, name.Normalize(), facts));
            }
        }

        return OutputStatus.Complete;
    }

    private static async Task<uint> ReadCrcAsync(
        SafeFileHandle handle, byte[] buffer, CancellationToken cancellationToken)
    {
        var crc = new Crc32();
        long offset = 0;
        int read;
        while ((read = await RandomAccess.ReadAsync(handle, buffer, offset, cancellationToken).ConfigureAwait(false)) > 0)
        {
            crc.Append(buffer.AsSpan(0, read));
            offset += read;
        }

        return crc.Value;
    }
}
