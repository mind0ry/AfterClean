# Progress
Status: IN PROGRESS
Current task: T03 (implemented, safety review pending); T04 next
Iterations this invocation: 2 (/goal of 2026-12-30: finish to release candidate, max 20)
Consecutive same failure: 0
Manual Windows validation: PENDING

## Session record template (append)
- Date / task / iteration:
- Scope / changed files:
- Commands actually executed / exit codes / test counts / artifact paths:
- Review findings and dispositions:
- Remaining limitations / blockers:
- Next exact task:

Never replace an unexecuted test with a claimed pass. At interruption or cap, leave resumable state. On a new user-authorized invocation reset iteration count, not history.

## Session records
- Date / task / iteration: 2026-12-30 / T01 (pre-flight only) / 0
- Scope / changed files: read all docs, state, skills and scripts; only `state/PROGRESS.md` changed. No source code created.
- Commands actually executed: `dotnet --info` -> "No SDKs were found" (runtime 8.0.8 only); searched usual user/machine SDK locations -> none; `winget show Microsoft.DotNet.SDK.10` -> 10.0.405 available. `verify.ps1` not run; no tests exist.
- Review findings and dispositions: none.
- Remaining limitations / blockers: .NET 10 SDK is required to build and test; installing tools needs user approval (develop-loop step 1).
- Next exact task: after approval, install SDK, confirm `dotnet --list-sdks` shows 10.x, then do T01 bootstrap.

- Date / task / iteration: 2026-12-30 / T01 / 1
- Scope / changed files: user approved the winget install of .NET SDK 10.0.405. Created InstallerCleaner.sln, Directory.Build.props, Core/Windows/App/Core.Tests projects, `Core/Evidence/*`, EvidencePolicyTests.
- Commands actually executed: `powershell -NoProfile -File scripts/verify.ps1` -> exit 0, 10/10 passed, `artifacts/verification/20261230-144932-f8549b34`.
- Remaining limitations / blockers: App entry point is a bootstrap stub until T06.
- Next exact task: T02.

- Date / task / iteration: 2026-12-30 / T02 / 2
- Scope / changed files: `Core/Candidates/*`, `Core/Files/FileIdentity.cs`, `Core/Approval/*`, matching tests and fakes.
- Commands actually executed: `powershell -NoProfile -File scripts/verify.ps1` -> exit 0, 41/41 passed, `artifacts/verification/20261230-145123-f329f616`.
- Review findings and dispositions: independent safety review requested, result pending; T02 stays unchecked until it is resolved.
- Remaining limitations / blockers: A04-A07 are covered only at policy level; observation and correlation come in T03/T04.
- Next exact task: resolve review findings, then T03.

- Date / task / iteration: 2026-12-30 / T02 review fixes / 3
- Scope / changed files: Core Evidence, Candidates, Files, Approval and their tests (see REVIEW.md).
- Commands actually executed: `powershell -NoProfile -File scripts/verify.ps1` -> exit 0, 60/60 passed, `artifacts/verification/20261230-145534-f308b8d4`.
- Review findings and dispositions: H1, M1-M3, L1-L6 fixed; L7 deferred to T06; re-review pending.
- Next exact task: check T02 off if the re-review has no critical/high, then T03.

- Date / task / iteration: 2026-12-30 / rename to AfterClean + T02 closed / 1
- Scope / changed files: solution, projects, namespaces, docs and scripts renamed (D10). T02 checked off: re-review found 0 critical/high.
- Commands actually executed: `powershell -NoProfile -File scripts/verify.ps1` -> exit 0, 60/60 passed, `artifacts/verification/20261230-145821-b7489ca2`.

- Date / task / iteration: 2026-12-30 / Z01 / 2
- Scope / changed files: requirement docs and backlog for archive cleanup; `Core/Archives/*`, `Core/Installers/*`, `Core/Evidence/ICompletionEvidence.cs`, `Core/Candidates/*`, `Core/Approval/*`; matching tests.
- Commands actually executed: `scripts/verify.ps1` -> exit 1, 115/117 (`20261230-150139-8c738ba8`): an already cancelled approval could still commit, and FileStatus was set on success. Both fixed in code. Rerun -> exit 0, 117/117, `artifacts/verification/20261230-150154-d83291d6`.
- Review findings and dispositions: N1-N7 and L6 addressed (REVIEW.md); review of Z01 pending, so Z01 stays unchecked.
- Remaining limitations / blockers: policy and shared flow only. Nothing detects real archives or installs yet, and the app has no UI.
- Next exact task: resolve Z01 review findings, then T03.

- Date / task / iteration: 2026-12-30 / Z01 review fixes / 1 (new /goal)
- Commands actually executed: `scripts/verify.ps1` -> exit 0, 130/130, `artifacts/verification/20261230-150628-4380dc97`. Z01 checked off.
- User approved in the goal: SharpCompress NuGet package, listing only, in AfterClean.Windows, after a license check.

- Date / task / iteration: 2026-12-30 / T03 / 2
- Scope / changed files: `Core/Observation/*`, `Core/Files/FileSnapshot.cs`, `Windows/Files/*`, tests in `Observation/` and `Windows/`.
- Commands actually executed: `scripts/verify.ps1` -> exit 1, 157/158 (test helper built a path with mixed separators); helper fixed, rerun -> exit 0, 158/158 (`20261230-150941-3e2b4fee`).

- Date / task / iteration: 2026-12-30 / T03 review fixes, T04 / 3
- Commands actually executed: `scripts/verify.ps1` -> T04 200/200 (`20261230-151206-337f650f`); T03 fixes 218/218 (`20261230-151355-c5c2d4df`).

- Date / task / iteration: 2026-12-30 / Z02 and T04 review fixes / 4
- Commands actually executed: `scripts/verify.ps1` -> exit 1, 257/261 (`20261230-151822-d9bd9886`). Causes: SharpCompress reports 7Z entries without data as encrypted and throws for a RAR entry without CRC; one watcher test read the queue after a wake-up that belonged to an earlier loss. Fixed (the encryption check stays for entries with data; the RAR test now expects the whole listing to be refused, which is stricter). Rerun -> exit 0, 274/274 (`20261230-152027-7762431e`).
- One earlier test (`Next_transaction_in_the_grace_period...`) had fixed an unsafe behaviour found in review; it is kept, and tests for late contradictions were added.

- Date / task / iteration: 2026-12-30 / T05 / 5
- Commands actually executed: `scripts/verify.ps1` -> exit 0, 309/309 (`20261230-152223-6498c239`). The real shell deletion was never performed; tests use a fake shell and only prepare and drop the COM request.

- Date / task / iteration: 2026-12-30 / Z02 review fixes, T06 + Z03 / 6
- Commands actually executed: `scripts/verify.ps1` -> 329/329 (`20261230-153013-6f952adb`), 362/362 (`20261230-153116-09f1a162`). Windows rendered off-screen and looked at. The app itself was not started, because that would create settings in the real profile and watch the real Downloads folder.

- Date / task / iteration: 2026-12-30 / T07 integration tests / 7
- Commands actually executed: `scripts/verify.ps1` -> 372/372 (`20261230-153232-9ecdd0c7`); after splitting the slow tests into parallel classes 372/372 (`20261230-153319-d89e2954`).

- Date / task / iteration: 2026-12-30 / T05-T07 review fixes / 8
- Commands actually executed: `scripts/verify.ps1` -> exit 1, 376/377 (`20261230-153612-54ef1c60`, order of two checks in HeaderLimits, code fixed); 377/377 (`20261230-153635-95b61621`); exit 1, build error in a new test (`20261230-153841-7caa1ed4`); exit 1, 387/390 (new tests: two unrealistic encrypted fixtures and one helper that evaluated twice, tests fixed); 390/390 (`20261230-153942-ecebc342`); 392/392 (`20261230-154037-c31798ce`).

- Date / task / iteration: 2026-12-30 / T08 / 9
- Scope / changed files: docs/USER_GUIDE.md (with the support matrix), docs/MANUAL_TEST.md, THIRD_PARTY_NOTICES.txt, scripts/publish.ps1.
- Commands actually executed: `scripts/publish.ps1` -> exit 0, gate 392/392 (`20261230-154107-cce54716`), output `artifacts/publish/win-x64/20261230-154120-4773f3bb` (120 MB, unsigned), SHA-256 of AfterClean.App.exe `0183232FA6BEEF22923D3A3DE3CF0903EC8C6B1F67C90AF0248679C31F3FCE31`; all file hashes checked.
- Status: **release candidate / manual pending**. M01-M07 not run. The app has never been started on a real desktop, and no real MSI, archiver or Recycle Bin was used.
- Next exact task: the user runs docs/MANUAL_TEST.md in a disposable VM. Start with M01, M02-1, M04-1 and M07-1. If M02-1 shows no card, look at the reason in the history first (D16 names a known cause).

- Date / task / iteration: 2026-12-30 / F01 any location / 10
- User approval: the user asked for files outside Downloads and accepted the proposed scope, the CLAUDE.md change and a new build ("권하는 방식대로 해줘").
- Scope / changed files: `Windows/Files/{FileScope,WatchedFolder,LocalDrive,DownloadWatchers,DownloadWatcher}.cs`, `Windows/Installers/MsiSystem.cs`, tracker, both detectors, monitor, settings window, card text, tests, `scripts/publish.ps1` (single file), CLAUDE.md, docs.
- Commands actually executed: `scripts/verify.ps1` -> 423/423 (`20261230-155331-be9f0f40`), 438/438 after the review fixes (`20261230-155929-6c5068c0`); `scripts/publish.ps1` -> 423/423 (`20261230-155454-5cfdada2`, superseded output `20261230-155511-10632fc7`), then exit 0 with 439/439 (`20261230-160144-cd36899b`).
- Current output: `artifacts/publish/win-x64/20261230-160201-5b5afb7e/AfterClean.App.exe` (single file, unsigned), SHA-256 `7262D1FF7A724DDE8CD7AD98A23D8837B0F101347CF15E2DB0E7D33775CEFCF0`. Earlier outputs are superseded.
- Status: **release candidate / manual pending**. M01-M07 not run; the exe has never been started, so the single-file start is unproven too. No real MSI opened from Explorer was seen.
- Next exact task: the user runs docs/MANUAL_TEST.md in a disposable VM, first M01, M02-1, M02-4, M04-1, M07-1, M07-4.

- Date / task / iteration: 2026-12-30 / F02 EXE installers as probable installs / 11
- User report: installed an EXE from Downloads and got no card (EXE was unsupported). The user chose the installed-apps comparison ("2번으로 진행해줘"), including the rule change. The user has therefore started the previous build; no other manual result is known.
- Scope / changed files: `Core/Installers/{ExePorts,AppMatch,ExeInstallDetector,InstallProbe}.cs`, `Windows/Installers/ExeSystem.cs`, evidence policy, card text, monitor, AppHost, settings text, MSI detector (reports ended products), tests, CLAUDE.md, docs.
- Commands actually executed: `scripts/verify.ps1` -> 493 (`20261230-161821-66f040b5`), 496 (`20261230-161955-8c2a4342`), exit 1 with 517/518 (`20261230-162511-b3a7cc61`: a click right after the card appeared was refused because the candidate's own run was still listed; code fixed), 518 (`20261230-162608-e9dd67c1`), 527 (`20261230-162840-78cba6dc`); `scripts/publish.ps1` -> exit 0, 527/527 (`20261230-162909-59bb6bfd`).
- Read-only check on this PC: version information of the 10 EXE files in Downloads against the installed apps. 7 fit the right app by name; the app of one is not in the list; 2 are Store installers, which are not supported. This shows the name comparison only, not detection. Process list about 4 ms per second, app list 4-6 ms per read.
- Current output: `artifacts/publish/win-x64/20261230-162930-fb488a10/AfterClean.App.exe`, unsigned, SHA-256 `2F7C1D3B6F2C13A361F212BB3C83DC351485EA6BF8D8BBBA46366F17F9B6EBC1`. Earlier outputs are superseded.
- Status: **release candidate / manual pending**. No real EXE installation was observed by this build.
- Next exact task: the user tries M03-1 to M03-4, and reports the reason in the history if no card appears.

- Date / task / iteration: 2026-12-30 / F03 English UI / 12
- User request: "영어버전도 만들어줘. 그리고 마법사설치로는 안되나". English done; a setup wizard needs a build tool (Inno Setup 6.7.3 through winget), whose installation was not yet approved. No setup script exists.
- Scope / changed files: `Texts.cs`, `AppData.cs` (Language), the App windows, `Program.cs`, `EnglishTests.cs`, `StorageTests.cs`, `docs/USER_GUIDE.en.md`, `publish.ps1` (ships the guide), docs. Detection, identity, recycling and startup code unchanged, so no safety review.
- Commands actually executed: `scripts/verify.ps1` -> 536/536 (`20261230-163503-98a0233f`); `scripts/publish.ps1` twice -> 536/536 (`20261230-163532-51ff8583`, `20261230-163607-7a3688d0`, the second after widening the history columns). English windows rendered off-screen and looked at; the tray menu was not.
- Current output: `artifacts/publish/win-x64/20261230-163630-63a58281/AfterClean.App.exe`, unsigned, SHA-256 `93D22BB0E1AAAA8B11FEDAED793C8D022CFC1086D65D4AE3A2704673A8F2D2D6`. Earlier outputs are superseded.
- Status: **release candidate / manual pending**.
- Next exact task: the user's answer about Inno Setup; M03-1 to M03-4 by the user.

- Date / task / iteration: 2026-12-30 / F04 faster cards and failed moves, F05 setup wizard / 13
- User reports and requests: no card after extracting again, cards slow; then "마법사 설치도 만들어줘" (answer to the question about installing Inno Setup and building the wizard).
- Real use seen in the app's own log on this PC (user's actions, build of 16:36): `UniGetUI.Installer.x64.exe` Recycled; two archives Recycled; `UniGetUI.x64.zip` RecycleFailed at 16:41:17, then twice AlreadySuggested. Cause of the failed move not known (no error code was logged then); a program holding the file is only a guess.
- Changes: D34 and D35. Inno Setup 6.7.3 installed through winget for this user only.
- Commands actually executed: `scripts/verify.ps1` -> build error, 1 failed test (wrong test data), 548/548 (`20261230-165337-e90842a9`), 1 failed test (`20261230-165655-c41e9c4c`, fake returned a shared set); `scripts/publish.ps1` -> 559/559 (`20261230-165730-5f7b3a2c`), 559/559 (`20261230-165935-8315080f`).
- Current output: `artifacts/publish/win-x64/20261230-165958-25a2a821/`, unsigned: `AfterClean-Setup.exe` SHA-256 `350F360A64621E267E219C06A50A5CE76523D8D05B9B55CE544F861119BB5D0D`, `AfterClean.App.exe` SHA-256 `16F6EE67FB2F08B8EBF4014AF12537A1B254B1A849584BF0E17B995327BA73F2`.
- Not done: the wizard was compiled but never started; M01-M08 PENDING. Status: **release candidate / manual pending**.
- Next exact task: the user installs with the wizard (M08) and extracts an archive again; if a move fails, read the `Shell:` line in log.txt.

- Date / task / iteration: 2026-12-30 / F06 ask again after Keep, overwriting extractions / 14
- User report: archive kept once, then extracted over older files: no card. Both rule changes (D36) approved by the user.
- Commands actually executed: `scripts/verify.ps1` -> failed runs while tests were adapted, 561/561 (`20261230-172131-a8e26768`), 566/566 (`20261230-172239-ab9502bc`); `scripts/publish.ps1` -> 566/566 (`20261230-172310-9a78f62c`), 570/570 (`20261230-172552-a0864067`).
- Current output: `artifacts/publish/win-x64/20261230-172615-9d1222f3/`, unsigned: `AfterClean-Setup.exe` SHA-256 `D115AA11B70A51A274027E3E48AB5D7103FCD9F27B88F9E5402E60D0D8A35886`, `AfterClean.App.exe` SHA-256 `AFC28C3600D1CF8EDAF36443D1603373316CB294FF57E9E002CDB5DA0CFBD351`.
- The user installed an earlier wizard build on this PC (seen under the user's program folder). M01-M08 not recorded as done: PENDING. Status: **release candidate / manual pending**.
- First commit and push to GitHub at the user's request.

- Date / task / iteration: 2026-12-31 / X01 macOS version, ZIP only / 15
- User request: a Mac version in this project, only for ZIP files.
- Changes: D37; `src/AfterClean.Mac`, `tests/AfterClean.Mac.Tests`, `scripts/verify-mac.sh`, `scripts/publish-mac.sh`, `docs/USER_GUIDE.mac.md`; small edits in Core.
- Commands actually executed on macOS 27 (arm64): `scripts/publish-mac.sh` (includes the gate) -> 130/130, 137/137, 139/139 (`20261231-175342-96795`). The Windows solution was compiled (0 warnings), its tests were NOT run.
- Seen with the built app in a separate home folder and the real Archive Utility: cards for a small ZIP, one with a single folder, and one of 1.5 GB with 1502 files; quitting keeps the file. Footprint 53 MB. Windows drawn from sample data and looked at. The button for the Trash was not pressed.
- Current output: `artifacts/publish/osx-arm64/20261231-175420-96794/AfterClean-0.1.0-arm64.dmg`, signed ad hoc, SHA-256 `f450324ca0230488783e7ddc2857d6c89faa60f1a61d4f18b517eaaad1bc69ae`.
- Status: **release candidate / manual pending**. Nothing committed.
- Next exact task: X01-X06 by the user; `scripts/verify.ps1` on Windows.

- Date / task / iteration: 2026-12-31 / X01 extracting again after Keep, other folders, Trash, resources / 16
- User request: try the real Trash (approved), and test what failed on Windows: no card after Keep and extracting again, and extracting to another path.
- Changes: D38, D39.
- Commands actually executed: `scripts/publish-mac.sh` -> 147/147 (`20261231-181553-110`). The archive, tracker and approval tests of `AfterClean.Core.Tests`, copied with `/` for `\` in paths and run on macOS: 162/163; the last one only needs the repository folder, its rule was checked with grep. `scripts/verify.ps1` was NOT run.
- With the real Archive Utility, `ditto` and `unzip`, through the app's own host without its windows: 13 extractions after Keep, at once, numbered, overwriting and in other folders gave the expected card or none. One test archive was moved to the user's Trash (`AfterClean-시험-trash.zip`), result Recycled. Not done: a click on the real button, Put Back.
- Measured (build before D39): idle 41 MB and about 0.4 % CPU over 50 s; 20,000 new files 52 MB, 0.4 s CPU; a 1.5 GB ZIP 66 MB, 1.8 s CPU; no network connections.
- Current output: `artifacts/publish/osx-arm64/20261231-181652-109/AfterClean-0.1.0-arm64.dmg`, SHA-256 `1452be4d13f584392641b87bac69b321d655af258bde71b7c82786cb9c05141d`. Earlier Mac outputs are superseded.
- Status: **release candidate / manual pending**. Nothing committed.
- Next exact task: X01-X06 by the user; `scripts/verify.ps1` on Windows.

- Date / task / iteration: 2026-12-31 / release 0.1.0 / 17
- The user installed the Mac disk image of 18:17 and reported that it works well (no list of the single checks X01-X06, so they stay open), then asked for commit, push, a README for users and downloads.
- Changes: README, `docs/RELEASE_NOTES.md`, `.github/workflows/build.yml` (verifies both systems on every push, publishes a release for a tag).
- Automatic checks on GitHub (Actions run 3, commit 011a231): `scripts/verify.ps1` on Windows and `scripts/verify-mac.sh` on macOS passed. Runs 1 and 2 failed on Windows: `tar.exe` of the server crashed (0xC0000005) while a test built its 7Z file, in 4 tests; the fixture now falls back to 7-Zip, no check was changed.
- Status: **release candidate / manual pending** (M01-M08, X01-X06). Tag `v0.1.0` starts the release build.

- Date / task / iteration: 2026-12-31 / X02 RAR and 7Z on macOS / 18
- Release 0.1.0 was published from tag `v0.1.0`; both downloads were fetched and match their SHA-256.
- Changes: D40, README (why the Mac app leaves disk images alone).
- Checks: `scripts/publish-mac.sh` -> 172/172 (`20261231-195751-10751`). 7Z with the real Archive Utility: 4 extractions, 4 cards. The listing code gave the expected status for 111 public sample archives of SharpCompress. `scripts/verify.ps1` was NOT run since these changes. RAR was not tried with a real Mac app.
- Known: Windows 0.1.0 can hang on one kind of damaged RAR (library loop); fixed here, not released.
- Current output: `artifacts/publish/osx-arm64/20261231-195852-10750/AfterClean-0.1.0-arm64.dmg`, SHA-256 `e11906003960a7185439443dfd0e4a27adc47bb98f03132c3d9520c7c46a6f3b`.
- The user approved commit, push and release as 0.2.0.
- Next exact task: commit, push and version 0.2.0 if the user agrees; X07.
- GitHub Actions run 6 (commit 58770e8): `scripts/verify.ps1` passed on Windows. The macOS job never started, because GitHub had no free Mac runner, and was cancelled. Tag `v0.2.0` waits for a run in which both pass.
