# Evidence policy (fail closed)

Windows has no universal reliable success event for arbitrary EXE installers. Observer availability, elevated processes, child installers, and MSI service boundaries differ. Unknown is preferable to a false positive. Never claim 100% coverage.

## File identity
Only normal files on an internal fixed NTFS volume: archives (and extracted files) below a watched folder, MSI files also elsewhere. Windows, program, application data and other users' folders are always excluded, on every drive. Capture volume/file ID from handle, size, last-write timestamp, and SHA-256 once stable; re-check on user approval. Reject reparse points on every path component; validate root identity too. Detect file replacement, rename, size/hash change, missing file, inaccessible handle and hard-link ambiguity; retain. Do not parse/run arbitrary binaries; MSI metadata read-only, no custom actions or installer invocation. Bounded reads, async cancellation. Require enough stability and no active writer (exclusive read where feasible); if lock/access failure, retain. Handle lifetime and shell path-based race must be documented; no destructive fallback.

## MSI (primary)
- Candidate must be linked to an actual `msiexec` install operation for that exact path, current user's session, with reliable time/order and process identity. Shell launch and Windows Installer service processes can break correlation; if so retain. Never infer from global event alone.
- A file outside the watched folders has not been observed, so it needs more: the msiexec client must have been started by Windows Explorer (parent process by full path and start time) with the plain open command `msiexec /i "file"` for this very path and no other option, both asked for this one process and not stored, because programs also run MSI files of their own that they may need again. Its NTFS change time must be before the client started, as for every MSI.
- Read ProductCode via read-only MSI database metadata (and ProductName only for display). Use structured event evidence when available; Windows Installer Application log source `MsiInstaller`, success event 11707 is one signal. Do not depend on localized message text. Correlate product code and operation/session; when 11707 lacks unique identifiers use corroborating structured evidence or mark Unknown. Event timestamps alone do not establish causal connection.
- Require exact path invocation evidence + product/operation-linked success evidence + no matching failure/cancel/reboot and no ambiguity about overlapping installs. A reliably captured applicable exit code or linked structured installation completion status can corroborate; never treat process stop alone as success. If success event and process outcome conflict, retain.
- MSI result 0 indicates success for the relevant MSI operation, 1602 cancellation, 1603 fatal error, 1641/3010 reboot initiated/required: latter two retain by conservative product policy. Unknown exit status may only be accepted if equally reliable structured completion proves no reboot/failure; otherwise retain. Repair, uninstall, patch and unknown command mode excluded.

## EXE
- No certain proof exists for arbitrary EXE files. The user approved a second, weaker verdict (D32): probable install, shown with its own wording. File name, signature, version text, process exit, exit code 0 or a change in the installed apps alone are still not enough.
- Probable needs all of: this exact EXE in a watched folder was seen starting (not already running when the app started); its file did not change since; the list of installed apps, read at the start and again 3 seconds after the last installer process ended (up to 10 seconds if no entry fits by name yet), has a visible entry that is new or has another version; that entry fits the EXE's version information; every process of the EXE itself ended with code 0; no new file replacement waits for a restart; observation was not lost.
- Fits: all telling words of the product name or description are in the entry's name, more than the maker's name alone. For a new entry the same publisher is also enough if the EXE names no product of its own (for example "Google Installer" and Google Chrome), so that a portable program does not fit another product of its maker. For a changed version it is not, since large publishers update other products at any time.
- Child processes are followed by parent number and start time. Those that cannot be opened count as part of the installer. Programs in Program Files, in the user's application data or in the new entry's own folder may go on running, unless their file name points to an installer or updater; the name only makes the app wait. An EXE that lies in the folder of an installed program, or in the one above its icon or uninstaller, is never offered.
- 1602/1223 => cancelled, 1641/3010 or a waiting replacement => reboot, any other or unknown code => Unknown. 1602, 1603, 1223, 1641 or 3010 from a part (such as msiexec) retains too. Another watched EXE that ran meanwhile, also one started by this one, or a watched MSI that fits a changed entry => ambiguous, the EXE is retained.
- On approval the entry must still be there with the same version. A new run of the same EXE withdraws the suggestion.
- Known errors: an installer that fails after it registered the app; a program from the same publisher installed by something else at the same time.
- The following points are for certain proof, which is not implemented and would use the wording of MSI files.
- Support narrowly verified installer family/version through a capability interface. Require exact file execution, strong family identification and identity-correlated positive install outcome (e.g. verified vendor-documented completion evidence and matching product installation), no pending child/reboot/cancel, and no competing session. Don't use unsigned arbitrary log text as sole proof. Never scan sensitive folders for logs.
- Bootstrapper child/PID chain is a hint only. If child is elevated/unobservable, or parent exits early, retain. Existing product, portable runner, app self-updater, uninstall/repair are not proof. Registry delta is supporting evidence only, no Win32_Product.
- Start with generic deny-by-default adapter and synthetic fixture tests. Implement a real EXE adapter only if documented evidence and controlled Windows test are available; otherwise mark unsupported in release notes. Chrome UI example is illustrative, not a promise ChromeSetup is supported.

## Archives (separate module)
Windows has no event for a finished extraction, and a tool's exit code is not proof. The proof is the result itself: everything the archive lists exists in the destination.

- Formats: ZIP, RAR, 7Z in the watched folders. The listing (names, sizes, CRC-32) is read without extracting or running anything. Encrypted or unreadable listing, multi-volume, links, missing CRC, a RAR with a damaged header, NTFS streams or no end block, unsafe or duplicate names, no files, or more than the entry/byte limits => Unknown.
- Session: starts when output of a listed entry appears after the archive was observed as stable. Destination must be inside a watched folder, not necessarily the archive's own; the session's own files identify it. No disk search. Zero or several possible destinations or archives => Unknown. Another archive counts as possible if its listing also explains every output file and is itself complete on disk, in whichever watched folder it is. One that is in use delays the decision.
- Before a listing is loaded, the archive's own statement of its directory size is limited (D20).
- Success requires all of: every listed file exists at its exact relative path with the same size and CRC-32; each was created or completely written again during the session (an existing file must have become another file or have a new write time); nothing in the destination is still being written and it stayed unchanged for the quiet period; observation was not lost.
- Missing file => partial => Failed. Different size or CRC => Failed. A cancelled or failed extraction shows up as one of these; there is no separate guess. Skipped or renamed outputs, and old files that were not written again => retain. An overwrite that writes into the old files without creating any file causes no session and is not noticed. One that restores the old write time in place cannot be proven and is retained.
- On approval, re-check that all extracted files are still present and identical, then the shared archive identity checks. If the user has moved, edited or deleted any of them, retain the archive.
- An installer inside an archive is unrelated to the archive's own candidate.

### macOS (archives only)
The same detector and policy, with these differences (D37):
- Names are compared in composed Unicode form. Unmarked names are read as UTF-8, else in the old code page of the region.
- Not compared, because the Finder does not extract them as files or rewrites them at any time: `._*` files below a top-level `__MACOSX` folder, and `.DS_Store`. A `._*` file with a resource fork can hold real content, so such an archive is Unknown.
- RAR and 7Z use the same listing code as on Windows, so links there are not supported. `.DS_Store` is left out as well, but every `._*` file has to be there as a file.
- A symbolic link in a ZIP counts as a file whose content is its target text. The link on disk is compared the same way and never followed; a link extracted as a plain file, or the reverse, does not match.
- A new folder may be named after the archive with a number (`name 2`), as the Finder does if the name is taken. The only top file or folder of an archive may have such a number too; everything is then verified below that name.
- The archive must not have come into its folder, or been written, after the extraction began. The system's change time cannot be used, because opening a file in the Finder sets it.
- macOS has no locks that keep writers out. Size, times and identity are compared before and after reading instead, including the change time.
- Whether a file is new is judged by when it came into its folder or was written, not by the change time, which moves with any attribute.

## Decision table
| Exact eligible file | Exact install linkage | Verified success | Conflicting/unknown/reboot | Verdict |
|---|---|---|---|---|
| yes | yes | yes | no | Eligible |
| no | any | any | any | Excluded |
| yes | no | any | any | Unknown |
| yes | yes | no | any | Unknown/Failed |
| yes | yes | yes | yes | Retain |

For an EXE "verified success" is replaced by the evidence in section EXE and the verdict is "probable install".

All decisions additionally require current identity and user approval before recycle. Record reason codes; never silently promote Unknown after timeout.
