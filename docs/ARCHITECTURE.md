# Architecture

```text
FileSystemWatcher + limited reconciliation   Process / MSI event observers
                  |                                  |
                  +------ bounded Channel -----------+
                                    |
                        Correlator + EvidencePolicy (Core)
                                    |
                          Candidate state machine
                                    |
                        Prompt queue / UI dispatcher
                                    |
                         User decision (Keep / Move)
                                    |
                   Path + identity revalidation -> Recycle adapter
```

Detection is split per kind and joined only at the shared candidate:

```text
Installers module (process/MSI evidence) --+
                                           +--> ICompletionEvidence -> Candidate -> SuggestionCoordinator -> Recycle adapter
Archives module (listing vs. output)  -----+
```

- `Core/Installers` and `Core/Archives` never reference each other. Each supplies `ICompletionEvidence` (its own policy) and an `ICompletionProbe` (re-check at approval). `Core/Candidates`, `Core/Approval` and `Core/Files` are shared and contain no kind-specific rules.
- `Core`: models (FileIdentity, Candidate, Observation, InstallEvidence, Verdict), pure policies, state machine, clock/identity/recycle interfaces. No Windows API. Unit tests via fakes.
- `Windows`: Known Folder resolution, filesystem watcher, a check of the one msiexec client named by an installer event (D17), a once-a-second look at the process list of the session for EXE files in watched folders (D32), MSI event reader, read-only list of installed apps, stable file identity via Win32 handle, recycle adapter, opt-in startup adapter.
- `App`: WinForms ApplicationContext + NotifyIcon, settings dialog, pending suggestions, Korean cards, UI dispatcher, single-instance mutex, graceful cancellation. No polling UI thread. Provide nonmodal card fallback to balloon/native toast; actionable buttons must work without requiring a cloud account.
- `Core.Tests`: xUnit deterministic policy, fake clock, synthetic observation tests. Add Windows-specific tests only as separate explicit opt-in with fixtures; never delete real downloads in automated tests.

Scope: `FileScope` decides for every read and for recycling which paths are allowed (`WatchedFolder` for archives and output, `LocalDrive` plus `WatchedFolder.IsSuitable` for MSI files). `DownloadWatchers` runs one watcher per folder; a missing folder is set aside while others work, and comes back by itself.

## States
Observed → Stable → ExecutionLinked → AwaitingEvidence → Eligible → Prompted → Approving → Recycling → Recycled / RetainedError / RecycleOutcomeUnknown, or Prompted → Kept. For archives, ExecutionLinked means an extraction session was linked.
Any uncertainty leads to Unknown/Excluded/Failed/Expired (retain). Restart invalidates in-flight decisions; do not infer missed success from historical logs. Persist terminal dedup fingerprints, not raw command lines. `PendingReboot` retained, not auto-cleared. Use correlation IDs and file identity, not PID alone (PID reuse).

## Flow control
Events are bounded (initial capacity 512, 8192 for file events; tune with tests). Event producer never blocks UI. On overflow invalidate the shared `ObservationEpoch`, which ends all in-flight candidates, and perform a bounded reconciliation; reconciliation cannot reconstruct lost install-success proof. Use asynchronous worker, debounce duplicate changes, cancellation token, timeouts (candidate tracking 2h max initially). At most one card visible; max 20 pending; overflow retains files. Cache capped (e.g. 500 candidates / 7 days for terminal state); no unbounded retries. Errors fail closed.

## Storage
`%LOCALAPPDATA%/AfterClean/` settings.json, state.json and rolling diagnostic log (e.g. 3 x 1MB). Atomic replace, corrupt file -> safe defaults / no stale prompts. Log minimal product/file names and outcome, no command-line args or full paths by default. Registry startup HKCU only after explicit opt-in, fixed executable path with correct quoting; remove entry only if owned. App uninstall/portable removal docs include clearing startup via app first.

## macOS
`AfterClean.Mac` (net10.0) replaces `Windows` and `App`: file access through system calls, `FileSystemWatcher`, archive listing (RAR and 7Z share their source with Windows), Trash, and the app logic. `Core` is shared; its installer modules are not started. `Ui/AfterCleanUi.swift` is a native library that only draws windows and reports clicks as JSON (`App/Ui.cs`). Data is in `~/Library/Application Support/AfterClean`. Apple silicon and macOS 14 or later.
