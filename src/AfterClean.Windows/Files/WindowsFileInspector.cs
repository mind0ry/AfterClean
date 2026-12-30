using AfterClean.Core.Files;

namespace AfterClean.Windows.Files;

public sealed class WindowsFileInspector(IFileScope scope) : IFileInspector, IFileSnapshotReader
{
    public async Task<FileInspection> InspectAsync(string path, CancellationToken cancellationToken)
    {
        using var file = VerifiedFile.TryOpen(scope, path, out var status);
        if (file is null)
        {
            return FileInspection.Rejected(status);
        }

        try
        {
            return await file.InspectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException e)
        {
            return FileInspection.Rejected(PathChecks.ToStatus(e));
        }
    }

    public FileSnapshot? TryRead(string path)
    {
        try
        {
            if (!scope.Contains(path))
            {
                return null;
            }

            // Metadata access works even while an installer has the file open.
            using var handle = NativeMethods.OpenForMetadata(path);
            var attributes = File.GetAttributes(handle);
            return PathChecks.IsLinkOrPlaceholder(attributes) || attributes.HasFlag(FileAttributes.Directory)
                ? null : VerifiedFile.ReadSnapshot(handle);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
