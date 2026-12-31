# Release gate

1. Build + automated tests (`scripts/verify.ps1`), nonzero test count, no failed/skipped required tests, review evidence in `artifacts/verification/`.
2. All tasks checked only if implemented, no high/critical safety findings. Read-only reviewers report findings with file/line evidence; developer fixes, then re-review.
3. Windows manual matrix completed before declaring ready for everyday use. If unavailable report `release candidate / manual pending` and keep default conservative. No claim of a tested EXE if none.
4. `scripts/publish.ps1` generates a self-contained single-file win-x64 exe (D29) and a setup wizard around it (D35, needs Inno Setup 6). Do not copy/install automatically. Runtime directory includes only necessary app files, no Claude docs or secrets. Add version info, SHA-256 of output binary, license notices (including third-party packages) and user guide (startup opt-out, exit, uninstall, supported installers). Unsigned builds may trigger SmartScreen; don't advise bypassing it.
5. Publish script produces a candidate, not proof of Windows acceptance. User must approve real installation/use.
6. A tag equal to the version (`v0.1.0`) makes `.github/workflows/build.yml` run both publish scripts and put the setup wizard, the disk image and their SHA-256 on GitHub Releases. The notes come from `docs/RELEASE_NOTES.md`.
