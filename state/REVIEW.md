# Reviews
No review performed; application not implemented.

Append date, reviewer, scope/commit or changed files, findings (severity, file/line, repro, recommendation), dispositions, re-review evidence. Keep unresolved findings explicit. Critical/high findings block release.

## 2026-12-30 - safety-reviewer (independent subagent, static) - T01/T02 Core
Scope: all of `src/InstallerCleaner.Core` and `tests/InstallerCleaner.Core.Tests`. Result: 0 critical, 1 high, 3 medium, 7 low.

| ID | Finding | Disposition |
|---|---|---|
| H1 | Contradicting evidence after Eligible was dropped; the file could still be recycled | Fixed: evidence can end a candidate until the `Recycling` commit point; `RetainAll` for lost events |
| M1 | Evidence not bound to an operation or file | Fixed: evidence carries operation ID and identity; second operation or other file retains |
| M2 | Probe could not see a new install using the file | Fixed: probe gets path and identity, runs again after inspection |
| M3 | Gateway contract did not require rechecking identity | Fixed: contract documented, `IdentityMismatch` added |
| L1 | Lifetimes used the wall clock | Fixed: monotonic timestamps (dedup still uses wall clock for later persistence) |
| L2 | No time limit on revalidation | Fixed: 2 minute limit; the shell call itself stays single-flight |
| L3 | Unknown recycle outcome described as retained | Fixed: separate `RecycleOutcomeUnknown` state |
| L4 | File remembered as suggested before being shown | Fixed: remembered when shown |
| L5 | Hash not validated | Fixed: 64 hex digits, normalized |
| L6 | Inspection result did not say what was checked | Fixed: `FileStatus` and mandatory check list |
| L7 | No dedup snapshot API; card lacks product name and relative path | OPEN (low), due in T06 |

Gate after fixes: 60/60 passed, `artifacts/verification/20261230-145534-f308b8d4`. Re-review: see next entry.

## 2026-12-30 - safety-reviewer - re-review of T02 fixes
Result: H1, M1-M3, L1-L5 resolved, L6 partly. New: 0 critical, 0 high, 2 medium, 5 low. T02 closed on the critical/high criterion.

| ID | Finding | Disposition (in Z01, awaiting re-review) |
|---|---|---|
| N1 (medium) | Lost events did not end candidates that were not offered yet | `ObservationEpoch` shared by all candidates |
| N2 (medium) | Commit point came before the gateway's own recheck, which had no limit | `tryCommit` callback right before the shell call; one limit from click to commit |
| N3 | Cancelling abandoned work could block or throw | Done in the background, exceptions contained; no dedicated test yet |
| N4 | Evidence of a missed second operation on the same file was ignored | Retains as ConflictingEvidence |
| N5 | UI not told about a withdrawn card | `IsCurrent` contract: check once a second while a card is open (UI in T06) |
| N6 | Time asleep not counted toward the limit | Checked on the monotonic clock at commit |
| N7 | Overlapping adapter calls not mentioned | Stated in the interface contracts |
| L6 | Reason for a refused file check was dropped | `ApprovalResult.FileStatus` |

## 2026-12-30 - safety-reviewer - Z01 shared core and archive policy
Result: 0 critical, 0 high, 4 medium, 6 low. N1-N7 and L6 confirmed resolved. Z01 closed on the critical/high criterion.

| ID | Finding | Disposition |
|---|---|---|
| Z1 (medium) | Candidate built from an old queued event got the new epoch | Fixed: events carry `ObservationEpoch.Stamp()` taken on receipt |
| Z2 (medium) | Evidence could not state destination scope; listing not tied to identity | Fixed: `ConfirmedDestinationInScope`; one-handle rule documented for Z02 |
| Z3 (medium) | Unknown size looked like an empty file | Fixed: nullable size, 0 bytes with nonzero CRC refused, `Complete` defined |
| Z4 (medium) | Rereading large outputs at approval would exceed the limit | Fixed in contract, D13 |
| Z5 | Exception from late evidence lost the withdrawal | Fixed: ends as EvidenceError |
| Z6, Z7, Z8, Z10 | Contract wording; output removed during recheck; path format | Documented, normalized, tested |
| Z9 | Short-name aliases; misleading characters on the card | Enumeration rule documented for Z02; display cleanup added to Z03 |

## 2026-12-30 - safety-reviewer - T03 observation and identity
Result: 0 critical, 1 high (H1), 4 medium, 8 low. All fixed with regression tests (218/218, `20261230-151355-c5c2d4df`). Re-review: 0 critical/high, one new low (N1, restart race in DownloadWatcher), fixed later with a failure counter and a test. T03 closed.

## 2026-12-30 - safety-reviewer - T04 MSI detection
Result: 0 critical, 0 high, 5 medium, 6 low. T04 closed on the critical/high criterion.

| ID | Finding | Disposition |
|---|---|---|
| M1 | File could be replaced while the wizard was open | Fixed: file must be unchanged since the client started |
| M2 | Contradictions during and after the grace period were missed | Fixed: full grace period, later events for the product withdraw |
| M3 | Probe reported Finished without facts | Fixed: facts per operation; Active while the client or any transaction is open |
| M4 | Judging could overtake queued contradictions | Fixed: one worker, judging only with an empty queue |
| M5 | Administrative install could look like an install | Partly: product must be installed. `/a` of an already installed product is in manual test M02 |
| L1-L6 | Image path, callback exceptions, restart, reset, DLL search path, non-MSI paths | Fixed |
| N1 (re-review) | Possible deadlock when the event watcher is replaced | Fixed: disposed outside the lock, loss reported. No dedicated test |

## 2026-12-30 - safety-reviewer - Z02 archive detection
Result: 0 critical, 0 high, 6 medium, 6 low.

| ID | Finding | Disposition |
|---|---|---|
| M1 | Leftover sessions blocked the approval of a correct extraction | Fixed: judging ends all sessions of that archive |
| M2 | Very long entry name could exhaust memory | Fixed: 1,000 characters, 64 parts, 10,000 folders; failures contained per archive |
| M3 | Entry limit applied after the library had read everything | Fixed by `HeaderLimits`; known gap in D20 |
| M4 | One busy file caused repeated full reads | Fixed: all files checked first, at most 3 content reads |
| M5 | Rival archives beyond the limits were missed | Fixed: `FindRivalAsync` over all tracked archives (D21) |
| M6 | Split ZIP could be listed as complete | Fixed: disk numbers and a `.z01` neighbour |
| L1 | Overwritten files counted as created | Mostly fixed; remaining second in D21 |
| L2, L5, L6 | Late removal, single worker, format-specific parsers | Fixed |
| L3 | Empty folders not compared | Folder entries with a size refused; empty folders documented in the user guide |
| L4 | Unix links in RAR 4 | Fixed; no RAR 4 fixture |

## 2026-12-30 - safety-reviewer - Z02 fixes, T05 recycling, T06/Z03 app
Result: 0 critical, 0 high, 3 medium, 11 low. The reviewer checked the COM declarations from memory only; no Windows header is on this PC.

| ID | Finding | Disposition |
|---|---|---|
| Z02-N1 (medium) | Tiny 7Z header can state a huge file count | Heap limit (D25). Tried in a separate process: 2, 5, 10 and 200 million files all end as an exception within 1 s, at most 533 MB |
| T06-M1 (medium) | Result of a recycle could be lost at exit | Fixed: ended candidates reported after the loops stop, unknown outcome shown |
| T06-M2 (medium) | Loops and host had no tests | Fixed: `tests/.../Integration`. TrayContext itself is covered only by M01/M05 |
| T05-L1 | Bin turned off between check and shell call | Fixed: checked again in the shell's callback |
| T05-L2 | Older bin contents may be pushed out | Documented; M04-4 |
| T06-L1-L7, Z02-N2-N4 | Pause, other profiles, startup owner, disposal order, replaced folder, save failure, menu, ZIP64, refused archives, scope | Fixed |

Final re-review: 0 critical, 0 high, 1 medium (Z02-R1: a refused copy was no longer a rival). Fixed with the reviewer's proposal (same size counts as a copy, D21) and a test for both sizes; this last fix was not reviewed again.

## 2026-12-30 - qa-reviewer - T07 coverage and release readiness
Result: 0 critical, 0 high, 9 medium, 9 low. No automated test changes the registry, startup, real Recycle Bin or real Downloads.

| ID | Finding | Disposition |
|---|---|---|
| M1 | One assertion could not fail | Fixed |
| M2 | No proof that suggestions resume after pause or loss | Fixed |
| M3-M5 | Two destinations, unsafe names, encrypted archives not proven | Tests added, with crafted encrypted ZIP/RAR/7Z. No fixture for split 7Z, 7Z without CRC, or links in RAR/7Z |
| M6-M8 | Switch wiring, app host, shell flags | Tests added |
| M9 | Partial and ambiguous extractions left no record | Fixed, D24 |
| L1-L9 | Timing, weak tests, gate limits | Mostly fixed; gate made stricter (D26). EXE evidence stops at the policy level, since no EXE is supported |

## 2026-12-30 - safety-reviewer - F01 several folders, MSI at any location
First review: 0 critical, 0 high, 2 medium, 6 low. Re-review after the fixes: 0 critical, 0 high, 0 medium, 5 low.

| ID | Finding | Disposition |
|---|---|---|
| Z02-R1 | Refused copy of the same size | Confirmed resolved |
| F-M1 (medium) | An unknown copy may have been the one extracted | Own limit for archives, recursive scan, location on the card; rest documented |
| F-M2 (medium) | Explorer also starts logon programs | Plain open command required |
| F-L1-F-L6 | Session eviction, listing cost, LocalLow, drive types, bursts, settings of the first version | Fixed, F-L5 documented |
| R1 | Buffer could move while the command line is read | Fixed (pinned, bounds checked) |
| R2 | Opened path not compared with the event | Fixed, tested |
| R3 | One scan after another in a burst | Fixed, tested |
| R4, R5 | Very large collections; programs that unpack their own archives | Documented (D30, user guide) |

The fixes for R1-R3 were tested but not reviewed again.

## 2026-12-30 - safety-reviewer - F02 EXE installers
First review: 0 critical, 0 high, 4 medium, 8 low; R1-R3 of F01 confirmed. Re-review: 0 critical, 0 high, 1 medium, 5 low.

| ID | Finding | Disposition |
|---|---|---|
| E-M1 | Portable program fits another product of its publisher | Publisher counts only if the EXE names no product |
| E-M2 | Watched EXE started by another one was not seen as ambiguous | Fixed, tested |
| E-M3, N5 | Updater of a program inside a watched folder | Never offered, tested |
| E-M4, N1 (medium) | Installer that continues from a program folder | Waits for it, tested |
| E-L1-E-L8, N2-N4, N6 | Restart, slow reading, gaps, words, parts and MSI, disposal, texts | Fixed; other accounts documented (E-L7) |

The fixes for N1-N6 were tested but not reviewed again.

## 2026-12-30 - safety-reviewer - F04 and F05
F04: 0 critical, 0 high, 1 medium (S1: waiting events could withdraw a correct card), 5 low; all fixed or decided (D34). Re-review: S1-S6 resolved. F05 wizard: 0 critical, 0 high, 0 medium, 5 low (W1-W5); fixed in script and guides afterwards, not reviewed again. Open and unverified: whether the gateway's own handle can make the shell's move fail; the log now shows the error code.

## 2026-12-30 - safety-reviewer - F06
First review: 0 critical, 0 high, 2 medium (O1 fixed; O2 repeated cards accepted and documented), 4 low. Re-review: 0 critical, 0 high, 1 medium (P1, late events blocked a valid card), 3 low. P1 and P4 fixed with tests but not reviewed again; P2 and P3 recorded in D36.

## 2026-12-31 - safety-reviewer - macOS version
0 critical, 0 high, 4 medium, 2 low. Fixed with tests, not reviewed again: disks mounted inside a watched folder, resource forks in `__MACOSX`, link and file types not compared, attribute changes taken for an extraction, `~/Applications` and app bundles. L5 (long Finder extractions) did not apply as described (Archive Utility creates the folder at once), but checking it showed another cause, also fixed: the folder is closed for a moment during extraction, and its files then counted as old.

## 2026-12-31 - safety-reviewer - D38 and the earlier macOS fixes
0 critical, 0 high, 2 medium, 1 low; earlier macOS fixes: no defect found. All three fixed with tests, not reviewed again: moved results asked twice (D39), rival archives were not tried under a numbered name, an unrelated file in a numbered folder blocked approval.

## 2026-12-31 - safety-reviewer - RAR and 7Z on macOS (D40), two rounds
Round 1: 0 critical, 0 high, 1 medium, 2 low, 1 open question (damage inside a RAR). Fixed by `RarBlocks` and by reading 7Z link types from the header.
Round 2, of these fixes: 0 critical, 0 high, 1 medium, 2 low, all in `CheckSevenZipTypes` (decoy attributes in a crafted header, run time, Unix mark). Fixed with tests; these last changes were not reviewed again.
