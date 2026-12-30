# AfterClean user guide

A tray app that asks whether to move the **original file** to the Recycle Bin after you installed or extracted it yourself. For MSI files and archives it asks only after confirming success, for EXE files only if the program seems to be installed. No file is moved before you press `Move to Recycle Bin`. Nothing is deleted permanently.

> Current state: `release candidate / manual pending`. Only automated tests are done. Installing and recycling on a real Windows system (M01 to M08) have not been checked yet. Do not try it with important files first.

## Getting started
**With the setup wizard (recommended):** run `AfterClean-Setup.exe`, choose a language and follow the steps. No administrator rights are needed. If an earlier AfterClean is running, choose `Exit` in its tray menu first. Then continue with step 3 below.

**Without installing:**
1. Copy `AfterClean.App.exe` to the folder where it should stay, for example `%LOCALAPPDATA%\Programs\AfterClean`. This one file is enough. Automatic start remembers the place, so choose one that will not change.
2. Run `AfterClean.App.exe`. It needs neither a separate .NET installation nor administrator rights.
3. In the first window, check the watched folders and the notification types and press `Start`. Automatic start is off by default. Downloads, Desktop and Documents are watched by default; use `Add folder…` for others, such as `D:\Files`. Subfolders are included.
4. An icon appears in the notification area. If you do not see it, press `^` to show hidden icons.

**Language:** the app uses Korean on a Korean Windows and English otherwise. You can change it in the settings under `언어 / Language`. Some buttons, such as Yes and No, come from Windows and keep its language.

The app is not signed, so SmartScreen may warn you. Run it only if you built it yourself or checked its source and SHA-256.

## Using it
- Install or extract as usual. The card appears usually 2 to 5 seconds (longer after a long extraction or for large files) after you close the installer or after everything is extracted.
- `Move to Recycle Bin`: moves the file after checking again that it is the same file and that the installed product or the extracted files are still there. The button works one second after the card appears, to avoid accidental clicks.
- `Keep`, closing the window, or no answer for 30 minutes: the file stays. You are asked again only if you install or extract it again later.
- If the file could not be moved, for example because another program is using it, it stays, and you are asked again when you install or extract it again.
- Tray menu: `Recent results` (also shows why you were not asked), `Settings`, `Pause`, `Exit`. Whatever you install or extract while the app is paused or closed is not reported later.

You can `Restore` moved files from the Windows Recycle Bin.

## What is supported
| Type | Supported | No card |
|---|---|---|
| MSI | You installed it yourself, and both the success record and the installed product are confirmed. Outside the watched folders only if you opened it directly in Explorer or on the desktop | Started by another program outside the watched folders, failed, cancelled, restart needed, repair, removal or patch, overlapping or contradicting events, installed by another account or an administration tool |
| EXE | It ran from a watched folder, and meanwhile a program with a matching name (or publisher, if the file names no product) appeared in the Windows `Installed apps` or changed its version. This is not certain proof, so the card says `This seems to be installed` | Cancelled, error code, restart needed, same version installed again, portable program, missing or different name, installation started before the app, overlapping installations |
| ZIP, RAR, 7Z | The archive and the extracted files are both inside watched folders (they may differ), and size and CRC-32 of every file match | Partly extracted, existing files skipped or only partly overwritten, extracted elsewhere, encrypted, split, no CRC, contains links, several archives with the same contents |
| Folders | Folders on internal NTFS drives | Network, USB and external drives, whole drives, linked folders, cloud-only files, Windows, program and app data folders, folders of other users |

Other limits
- If a program in a watched folder keeps writing the same files again that an archive contains (builds, backups), you may be asked each time. Remove such folders from the list.
- If you extract over existing files and the program writes into them instead of replacing them, this is not noticed and you are not asked.
- If an EXE installation fails in its last step, after it was added to the list, it can look successful. Check that the program works before moving the file.
- Small installers from the Microsoft Store (Store Installer) are not in the normal list of installed apps, so you are not asked.
- If an EXE directly in a watched folder ran and no matching program was found, `Recent results` shows the reason once.
- If a process of the installer that is neither the installed program nor a browser keeps running, the app waits for it. After 2 hours it does not ask.
- Windows records the result of some normal installations late, so you may not be asked.
- Desktop or Documents folders moved to OneDrive may not be watchable. They are then missing from the default list.
- If a program opens an MSI outside the watched folders through Explorer, this cannot be told from you opening it. Check `Folder` on the card.
- Archives that exist when the app starts are found in subfolders too, installers only directly in a watched folder. The limits are 50,000 files per folder and 500 remembered files per type.
- The app does not know about copies of an archive outside the watched folders (for example on USB) or beyond these limits. If you extract such a copy, you may be asked about the original in the watched folder. Check `Original folder` on the card.
- If very many files change at once in a watched folder (for example in software builds), installations and extractions running at that time are not reported. Such folders are better left out.
- If a game launcher or development tool extracts its own archive inside a watched folder, this cannot be told from you doing it. Remove folders managed by programs from the list.
- External drives connected by Thunderbolt may look internal. Virtual disks (VHD) are not supported.
- A partly extracted archive is listed as `Unclear` in `Recent results` after 2 hours.
- Missing empty folders are not noticed. Archives with more than 10,000 files are not checked.
- Nothing is moved if the Recycle Bin is turned off, smaller than the file, or if its settings cannot be read.
- If the Recycle Bin is almost full, Windows may remove its oldest items.
- While another program (for example a torrent client) keeps writing to an archive, it cannot be compared, so other archives are not reported either.
- If Windows asks whether to delete a file permanently, choose `No`. The app never answers such a question itself.
- If another program replaces the file with one of the same name in the very short moment before the move, that file may go to the Recycle Bin. This is not shown as a success.

## Stored information
To notice EXE installations, the app looks at the list of running processes once a second. Processes that have nothing to do with an EXE in a watched folder are not recorded.

`%LOCALAPPDATA%\AfterClean` holds the settings, the 100 most recent results and the logs (up to 3 files of 1 MB). Results and logs contain file names only, not full paths. The settings contain the paths of the folders you chose. Nothing is sent over the network.

## Removing it
**If you used the setup wizard:** choose `Exit` in the tray menu, then remove AfterClean in Windows under `Settings > Apps > Installed apps`. This also removes the automatic start entry, and asks whether to delete the settings and logs. A copied exe uses the same settings, so choose `No` if you still use one. The folder `%TEMP%\.net\AfterClean.App` with unpacked files stays; you may delete it.

**If you only copied the exe:**
1. Turn off automatic start in `Settings` and save. Do this first, so that no entry is left behind.
2. Choose `Exit` in the tray menu.
3. Delete `AfterClean.App.exe` and the folder `%LOCALAPPDATA%\AfterClean`. You may also delete `%TEMP%\.net\AfterClean.App`, where files needed at run time are unpacked.

If you turned the app off under `Startup apps` in Task Manager, it does not start automatically even if its settings say so.

Before moving the exe, turn off automatic start, and turn it on again afterwards.
