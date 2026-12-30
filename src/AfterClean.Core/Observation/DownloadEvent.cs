using AfterClean.Core.Candidates;

namespace AfterClean.Core.Observation;

public enum DownloadEventKind
{
    Created = 0,
    Changed,
    Removed,
}

/// <summary>A rename is reported as Removed for the old path and Created for the new one.</summary>
public readonly record struct DownloadEvent(DownloadEventKind Kind, string Path, EpochStamp Stamp);
