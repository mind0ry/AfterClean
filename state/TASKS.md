# MVP backlog
All tasks initially TODO; change checkboxes only with actual evidence in PROGRESS. Each task must preserve prior tests.

- [x] T01 Bootstrap: create fixed solution and 3 source projects + xUnit test project; references and nullable on; verify script passes with at least one real policy test. Commands: `dotnet new sln --format sln -n AfterClean`; create classlib Core/Windows, winforms App (Windows target), xunit tests; add project references and solution members explicitly; remove generated placeholder tests.
- [x] T02 Core policies + state machine, fake clock, verdict reason codes, candidate and approval tokens. A02–A11/A15 core tests.
- [x] T03 Download observation + identity, bounded channels, restart/overflow safety (stamp each event with `ObservationEpoch.Stamp()` before queueing); Windows adapters and core tests A01/A07/A10/A12.
- [x] T04 Installation observations and conservative MSI linkage; generic EXE exclusion + fixture adapter. Document supported cases and actual capabilities. A02–A07/A15. No fabricated real EXE support.
- [x] T05 User-approved recycle gateway and fail-closed checks; A08–A11; independent safety review. Unsupported bin states must not attempt recycle.
- [x] T06 WinForms tray/card, Korean settings/history, startup opt-in and local state, single instance and cancellation; A12–A14.
- [x] T07 Integration with fake OS adapters, all required automatic tests, read-only QA and safety review, fix findings, record results.
- [x] T08 Release candidate publish, user guide, support matrix, limitations and manual checklist. Manual tests are separately pending unless actually run with approval.

Archive cleanup (added 2026-12-30 by user request). Order: Z01 -> T03 -> T04 -> Z02 -> T05 -> T06 + Z03 -> T07 -> T08.
- [x] Z01 Shared core made kind-neutral; `Core/Archives` evidence policy; per-kind notification switch; review findings N1-N7. Tests Z01-Z08 at policy level, all earlier tests preserved.
- [x] Z02 Archive listing reader (ZIP/RAR/7Z), extraction session tracking on T03's watcher, output verification and approval probe, using temporary directories. Tests Z01-Z06.
- [x] Z03 Archive card text, destination display (strip bidirectional and control characters; apply saved switches before the first `Offer`) and settings switch in the shared UI (with T06). Tests Z07/Z08.

Any location (added 2026-12-30 by user request, D27-D29).
- [x] F01 Several watched folders, MSI outside them, single-file exe; docs, tests, safety review.
- [x] F02 EXE installers as probable installs (approved 2026-12-30, D32); docs, tests, safety review, new build.
- [x] F03 English UI and guide (requested 2026-12-30, D33).
- [x] F04 Faster cards, ask again after a failed move (user report 2026-12-30, D34); tests, safety review, new build.
- [x] F05 Setup wizard (requested 2026-12-30, D35); guide, new build.
- [x] F06 Ask again after Keep, accept overwriting extractions (approved 2026-12-30, D36); tests, safety review, new build.

macOS version (requested 2026-12-31, D37).
- [x] X01 ZIP-only app for macOS: adapters, native windows, tests, safety review, guide, disk image. Manual checks X01-X06 PENDING; `scripts/verify.ps1` has to be run again on Windows because Core changed.
- [x] X02 RAR and 7Z in the macOS app (requested 2026-12-31, D40). Manual check X07 PENDING.

Manual release gate M01–M08: PENDING. Never check off based on an automated test alone.
