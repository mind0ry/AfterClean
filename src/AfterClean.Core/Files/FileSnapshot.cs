namespace AfterClean.Core.Files;

/// <summary>Cheap identity without a content hash, for noticing changes only.</summary>
public sealed record FileSnapshot(ulong VolumeSerial, UInt128 FileId, long Size, DateTimeOffset LastWriteUtc)
{
    public bool Matches(FileIdentity identity) =>
        VolumeSerial == identity.VolumeSerial
        && FileId == identity.FileId
        && Size == identity.Size
        && LastWriteUtc == identity.LastWriteUtc;
}

public interface IFileSnapshotReader
{
    /// <summary>Null when the file is missing, is a link, or cannot be read.</summary>
    FileSnapshot? TryRead(string path);
}
