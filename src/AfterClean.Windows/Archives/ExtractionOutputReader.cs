using AfterClean.Core.Archives;
using AfterClean.Core.Files;
using AfterClean.Windows.Files;
using Microsoft.Win32.SafeHandles;

namespace AfterClean.Windows.Archives;

/// <summary>Reads extracted files. Never changes them.</summary>
public sealed class ExtractionOutputReader(IFileScope scope, TimeProvider clock) : IExtractionOutputReader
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
        var inScope = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in expected.Keys)
        {
            var path = destination + '\\' + relative;
            var folder = Path.GetDirectoryName(path)!;
            if (!inScope.TryGetValue(folder, out var allowed))
            {
                inScope[folder] = allowed = IsInScope(folder);
            }

            if (!allowed)
            {
                continue; // Missing, or refused later by the other checks.
            }

            try
            {
                if (File.Exists(path))
                {
                    using var handle = NativeMethods.OpenForMetadata(path);
                    if (NativeMethods.GetChangeTime(handle) < before)
                    {
                        existing[relative] = VerifiedFile.ReadSnapshot(handle);
                    }
                }
            }
            catch (FileNotFoundException)
            {
                // Just deleted, probably to be replaced.
            }
            catch (Exception)
            {
                existing[relative] = null; // There, but its age is not known.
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
            foreach (var (_, path) in found)
            {
                using var handle = Open(path);
                status = CheckOpened(handle, path);
                if (status != OutputStatus.Complete)
                {
                    return ExtractionOutput.Of(status);
                }
            }

            var files = new List<ExtractedFile>(found.Count);
            var snapshots = new Dictionary<string, FileSnapshot>(found.Count, StringComparer.OrdinalIgnoreCase);
            var buffer = new byte[BufferSize];
            foreach (var (relative, path) in found)
            {
                using var handle = Open(path);
                status = CheckOpened(handle, path);
                if (status != OutputStatus.Complete)
                {
                    return ExtractionOutput.Of(status) with { ContentRead = contentRead };
                }

                contentRead = true;
                var changedAt = NativeMethods.GetChangeTime(handle);
                var snapshot = VerifiedFile.ReadSnapshot(handle);
                var crc = await ReadCrcAsync(handle, buffer, cancellationToken).ConfigureAwait(false);
                if (VerifiedFile.ReadSnapshot(handle) != snapshot)
                {
                    return ExtractionOutput.Of(OutputStatus.NotSettled) with { ContentRead = true };
                }

                files.Add(new(relative, snapshot.Size, crc, CreatedInSession: changedAt >= since));
                snapshots.Add(path, snapshot);
            }

            return new(OutputStatus.Complete, files, snapshots) { ContentRead = true };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return ExtractionOutput.Of(
                PathChecks.ToStatus(e) == FileStatus.InUse ? OutputStatus.NotSettled : OutputStatus.Incomplete) with
            {
                ContentRead = contentRead,
            };
        }
    }

    /// <summary>Fails while anyone is writing, and blocks new writers until it is closed.</summary>
    private static SafeFileHandle Open(string path) =>
        File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);

    private OutputStatus CheckOpened(SafeFileHandle handle, string path) =>
        !string.Equals(NativeMethods.GetFinalPath(handle), path, StringComparison.OrdinalIgnoreCase)
            || PathChecks.IsLinkOrPlaceholder(File.GetAttributes(handle)) ? OutputStatus.OutOfScope
        : NativeMethods.GetChangeTime(handle) > clock.GetUtcNow() - ArchiveExtractionDetector.QuietPeriod
            ? OutputStatus.NotSettled : OutputStatus.Complete;

    private OutputStatus Find(
        string destination, IReadOnlyDictionary<string, long> expected, out List<(string Relative, string Path)> found)
    {
        found = [];
        foreach (var folder in expected.GroupBy(
            e => Path.GetDirectoryName(e.Key) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var path = folder.Key.Length == 0 ? destination : destination + '\\' + folder.Key;
            if (!IsInScope(path))
            {
                return Directory.Exists(path) ? OutputStatus.OutOfScope : OutputStatus.Incomplete;
            }

            // Names come from the folder, not from the archive, so a short-name alias or an odd
            // name cannot stand in for another file.
            var present = new DirectoryInfo(path)
                .EnumerateFiles("*", new EnumerationOptions { AttributesToSkip = 0 })
                .ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var (relative, size) in folder)
            {
                if (!present.TryGetValue(Path.GetFileName(relative), out var file) || file.Length != size)
                {
                    return OutputStatus.Incomplete;
                }

                found.Add((relative, file.FullName));
            }
        }

        return OutputStatus.Complete;
    }

    private bool IsInScope(string folder)
    {
        try
        {
            return scope.IsFolderInScope(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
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
