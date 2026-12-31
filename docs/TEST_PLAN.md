# Acceptance and test matrix

Use xUnit, fake clock and fake OS adapters, isolated temporary directories only. Tests must be repeatable and assert observable outcomes including zero recycle calls on negative paths. Do not make the suite pass by skipping failing required cases.

| ID | Scenario | Expected |
|---|---|---|
| A01 | incomplete download, duplicates, rename | stable normal candidate only once |
| A02 | MSI exact path/product/operation + verified success | eligible, one prompt, no auto recycle |
| A03 | MSI cancel, failure, reboot 1641/3010 | no prompt, retained |
| A04 | unrelated MSI success and concurrent same-product sessions | unknown, retained |
| A05 | EXE exit 0, portable app, unknown bootstrapper | unknown, retained |
| A06 | EXE with a fitting new or updated app and no contradiction; fixture adapter | probable install, only with all checks |
| A07 | inaccessible/elevated process, PID reuse, lost events; MSI outside the watched folders not opened from Explorer, or in an excluded folder or drive | retained |
| A08 | Keep, dismiss, expiry | no recycle, no duplicate prompts for the same operation |
| A09 | explicit approval with stable identity | exactly one recycle call, success recorded |
| A10 | replaced file, renamed file, changed bytes, link, traversal, outside root | no recycle |
| A11 | recycle failure/cancel/unavailable; double click | no permanent deletion; at most one call |
| A12 | watcher overflow, queue pressure, cancellation, restart | bounded, no stale prompts |
| A13 | malformed settings/state | safe defaults, retain |
| A14 | startup default off and user toggles | adapter called only on explicit change |
| A15 | timeout and partial/out-of-order observations | no false eligible |
| Z01 | ZIP/RAR/7Z fully extracted, all sizes and CRCs match | eligible, one card with name, size, destination, also across two watched folders; no auto recycle |
| Z02 | partial, cancelled or failed extraction; wrong size or CRC | retained, no prompt |
| Z03 | encrypted/corrupt/multi-volume listing, missing CRC, empty archive, over limits | unknown, retained |
| Z04 | traversal, absolute, reserved, duplicate entry names | unknown, no access outside the destination |
| Z05 | files that existed before the session, still being written, two archives or destinations | unknown, retained |
| Z06 | extracted file deleted or changed before approval; archive replaced | no recycle |
| Z07 | archive notifications off, before and while a card is queued or visible | no card, retained; installer cards unaffected |
| Z08 | installer flow with archive module present | all A01-A15 unchanged; evidence of one kind refused by the other |

## Manual Windows smoke (user-owned, separate from automated tests)
Use Windows 11 standard user in a disposable VM, snapshot first. Only a user-approved benign test MSI/EXE that can be safely removed. Test data not personal files. Record OS version, fixture identity, steps, outcome, date and tester; pending if not run.
- M01 tray launch, single instance, pause/resume, exit and disposal.
- M02 real MSI positive supported flow, administrative install (`msiexec /a`) stays silent, cancel/fail and unrelated MSI negatives; if proof unavailable retain, record support gap.
- M03 EXE: common installers with and without elevation, update, cancel; portable programs stay silent.
- M04 explicit recycle test, verify actual Recycle Bin presence and restore; disabled recycle bin and identity change -> retain. Never accept permanent deletion prompts.
- M05 startup default off; user opt-in, sign out/in, opt-out; clean state.
- M06 idle 60 sec measurements CPU/RSS, verify no network traffic by design and no repeated alerts.
- M07 archives: extract ZIP with Explorer, and ZIP/RAR/7Z with a commonly used archiver; cancel one midway, delete an output before approving, extract to another watched folder and outside all of them.

Automatic gate is necessary but not sufficient for actual release. Record blocked or unrun cases explicitly.

## macOS
`scripts/verify-mac.sh` compiles the Windows solution, checks the Swift source, and runs `tests/AfterClean.Mac.Tests`: the path-independent Core tests, the Mac adapters, and whole extractions with `ditto`, `unzip` and `tar` (RAR, 7Z) in temporary folders with a pretended Trash. It does not run the Windows tests. Manual: X01-X06.
