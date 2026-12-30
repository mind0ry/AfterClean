using AfterClean.Core.Files;

namespace AfterClean.Core.Evidence;

public enum CandidateKind
{
    Unknown = 0,
    Installer,
    Archive,
}

/// <summary>
/// Facts gathered by one detection module about one operation on one file. Each module brings
/// its own policy; the shared candidate only checks that the facts belong to it.
/// </summary>
public interface ICompletionEvidence
{
    CandidateKind Kind { get; }

    /// <summary>The install operation or extraction session the facts were observed for.</summary>
    Guid OperationId { get; }

    /// <summary>Identity of the original file that operation used.</summary>
    FileIdentity? File { get; }

    /// <summary>For display only, for example the folder an archive was extracted to.</summary>
    string? Destination { get; }

    /// <summary>For display only.</summary>
    string? ProductName => null;

    Verdict Evaluate();
}
