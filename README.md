# Tidy

A small app for Mac and Windows that sorts a folder into subfolders by file type and finds duplicate files. It runs entirely on your computer: no account, no Claude needed, and your files never leave it. It goes online only when you click Check for updates or Install update.

## Get it on Windows

1. Open the [latest release](../../releases/latest) and download **Tidy.exe**.
2. Double-click it. Nothing to install: Tidy.exe is the whole app. You can keep it anywhere, such as your Desktop or Documents.
3. The first time only: Windows may say "Windows protected your PC", because Tidy isn't from the Microsoft Store. Click **More info**, then **Run anyway**. After that it opens normally.

Works on Windows 10 and 11. You can also drop a folder onto Tidy.exe to open it with that folder.

**Updating (1.6.0 and newer).** Click the gear at the top right, then **Check for updates**. If there is a newer version, **Install update** downloads it from this page's releases, checks it, replaces Tidy.exe and reopens Tidy. Nothing is installed until you click.

## Get it on Mac

1. Open the [latest release](../../releases/latest) and download **Tidy.dmg**.
2. Open the DMG and drag **Tidy** onto **Applications**.
3. The first time only: open Tidy from Applications. macOS says it can't check the app, because it isn't from the App Store. Click **Done**, then open **System Settings > Privacy & Security**, scroll down and click **Open Anyway** next to "Tidy". After that it opens normally.

**Updating (1.7.0 and newer).** Click the gear at the top right, then **Check for updates**. If there is a newer version, **Install update** downloads Tidy.dmg from this page's releases, checks it, replaces Tidy in Applications and reopens it. Nothing is installed until you click. Because Tidy isn't signed with a paid Apple account, macOS may ask again for access to your folders after an update.

## What it does

**Sort Folder.** Choose or drop a folder (external drives work too). Tidy shows a preview of every file, with real thumbnails, and where each will go: Images, Adobe Files (.psd, .ai, .indd, .aep, .prproj, .xd, brushes, swatches), Videos, Audio, Documents, Spreadsheets, Presentations, Archives, Installers, Code, Fonts or Others. If any files are exact copies of another, Tidy tells you how many and marks them, but sorts them by type like everything else. Nothing moves until you press **Move files**.

**Check Duplicates.** Add one folder to find copies anywhere inside it and its subfolders, or add several to also find copies shared between them, then press **Compare**. Tidy finds files that are exactly the same, even with different names. You click the copy to keep, then **Move extras to Duplicates** moves the others into a Duplicates folder inside the folder they were in.

**Sort Another.** When a sort finishes, press Sort Another to go back to the start screen for the next folder.

**Several folders at once.** Choose or drop more than one folder, or press **+**, to line them up. Each folder is sorted inside itself. If you pick an output folder instead, each one gets its own subfolder there, named after it ("Photos", then "Photos (2)" if the name is taken).

**Include Subfolder Contents.** Sorts the files inside subfolders too. The emptied subfolders are then moved into a folder called "Old folders", so nothing is thrown away. The box is separate on each tab: off on Sort Folder, on in Check Duplicates.

**If something gets in the way.** Files that are locked, in use or only in the cloud are skipped and listed with the reason, with **Try again**. If a drive is unplugged halfway, Tidy stops, shows what moved and what didn't, and offers **Continue** or **Undo**.

**Undo** puts the last run back.

## Why it can't lose your files

- The only delete is removing the original of a file that was copied to another drive and checked first. Duplicates are only moved into a Duplicates folder for you to check.
- It never overwrites: if a name is taken, the file gets " (1)" added.
- It moves files by renaming them. If a destination is on another drive, Tidy first checks there is enough room, then copies the file, checks the copy is identical byte for byte, and only then removes the original. If anything goes wrong the original stays. Undo copies back the same way.
- Every move is written to a hidden log in the folder the moment it happens, so Undo works even after a restart.
- It refuses your whole home folder, system folders, Applications and Library, and skips hidden files, apps and photo libraries.
- Duplicates are found by reading the full contents of every possible match (SHA-256), so a file is only called a duplicate if it's truly identical. Big video files are read a piece at a time.

## How it's built

Mac: Swift and SwiftUI, macOS 13 or newer, Apple-chip and Intel Macs. GitHub builds it on a Mac, runs the safety tests in `Tests/` (including moves to a second drive that gets unplugged), clicks through the window, lets an older copy update itself, takes screenshots, and attaches `Tidy.dmg` to each release. The file logic is in `Sources/TidyCore`, the window in `Sources/Tidy`.

Windows: C# and WPF on .NET Framework 4.8, which every Windows 10 and 11 PC already has, so `Tidy.exe` is one small file. It's in `windows/`: the file logic in `windows/src/Core`, the window in `windows/src/UI`. GitHub builds it on Windows, runs the safety tests on a real Windows machine (including a move between two drives, which is refused unless copying is allowed, and then must copy, check and remove the original), takes screenshots, and attaches `Tidy.exe` to each release. Moves use Windows' own rename (`MoveFileEx` without the copy or replace flags), so Windows itself refuses to overwrite a file. Across drives, Tidy does its own checked copy (see above). On Windows, Tidy refuses the whole C: drive, user folders, Windows, Program Files, ProgramData, AppData and the whole of OneDrive.
