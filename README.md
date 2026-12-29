# Sukod

A free disk space analyzer for Windows and Android. It shows what fills a drive or a phone, down to the last file, with no limit on the number of files. The only limit is the memory of the device.

Hidden, system and protected files are always counted. What can't be read is listed with its path and the reason, and a scan that missed something says "at least" in front of its totals.

![Overview after a scan: the total, hidden and system files, file types and used space that wasn't found](docs/overview.png)

## What it does

- Folder tree sorted by size, with percentages and file counts
- Map and ring of any folder, with a step into every part
- Breakdown by type, extension, age and size, and a list of the largest files
- Duplicate finder that compares size, then parts of the content, then all of it
- Search with filters, also for hidden, system and protected files
- CSV and JSON export, saved scans, and a comparison of two scans
- App sizes on Android

It makes no network requests, and scans stay on the device. Only a network drive that you scan yourself is read over the network.

![Folder list with sizes, and a delete button that names the chosen folder](docs/folders.png)

![Map of a folder in dark mode](docs/map-dark.png)

![Duplicates with one copy of each file left unmarked](docs/duplicates.png)

<p>
  <img src="docs/phone.png" width="300" alt="Overview on a phone">
  <img src="docs/phone-dark.png" width="300" alt="Map on a phone in dark mode">
</p>

All pictures show invented sample files.

## Install on Windows

1. Download `Sukod.exe` from the [latest release](https://github.com/ralphchr/Sukod/releases/latest).
2. Start it. There is nothing to install, and .NET is not needed.
3. Choose **Limited** or keep **Full access**, then press **Scan**. Full access is preselected, so Windows asks for administrator rights at the first scan after each start. If you answer No, Sukod scans what your account can read. For Full access, read the note below first.

Sukod is not signed with a paid certificate, so Windows can show "Windows protected your PC" with "Unknown publisher". Choose **More info**, then **Run anyway**. The release page lists the SHA-256 of each file, and `Get-FileHash <file>` in PowerShell shows yours.

Needs 64-bit Windows 10 or 11.

Before you use Full access, put the exe in a folder that other programs can't change, such as a new one in `C:\Program Files`. Windows can load libraries that lie next to a program, so in Downloads another program could slip one in and get administrator rights with it. A program that already runs under your account has other ways to do that too, so use Full access only on a PC you trust.

Sukod unpacks three libraries that draw its window: in `%LOCALAPPDATA%\Sukod`, or in `C:\Program Files\Sukod` with Full access. The first one also holds your saved scans. To remove Sukod, delete the exe and these two folders.

## Install on Android

1. Download `Sukod.apk` from the [latest release](https://github.com/ralphchr/Sukod/releases/latest) on the phone.
2. Open it. Android asks once whether your browser or file app may install apps.
3. Allow "All files access" when Sukod asks for it. Without it, Sukod can't scan and says so.

Needs Android 11 or later on an ARM64 phone. Sukod is not in the Play Store.

## What each access mode can see

| Mode | What it adds | How to get it |
| --- | --- | --- |
| Windows, Limited | Everything your account may read | Choose it, or answer No when Windows asks |
| Windows, Full access | Other users' profiles and Recycle Bin folders, System Volume Information and other closed system folders | Preselected. Windows asks for administrator rights at the first scan after each start |
| Android, All files access | Internal storage and memory cards, without the private data of other apps | Allow it in the settings |
| Android, Shizuku (experimental) | `Android/data` and `Android/obb`, where the phone allows it | Install and start [Shizuku](https://shizuku.rikka.app/) |
| Android, Root (experimental) | `/data` and all other mounted partitions | A phone that is already rooted |

Without root, Android keeps the private data of other apps closed. With "Usage access", Sukod can still show how much space each app uses. For that it looks at the list of installed apps. The list stays on the phone.

Sukod never changes owners or permissions to get into a folder. The active mode is always on screen.

## Deleting files

- Sukod always asks first and shows the number of files and their total size. Hidden and system files get an extra warning.
- On Windows, files go to the Recycle Bin. If something can't go there, Sukod says so and asks again before it deletes for good.
- On Android, deleting is permanent.
- Windows system folders, boot files, the page file and the hibernation file are blocked, also with Full access.
- What is only visible through Shizuku or root can be looked at, not deleted.
- The duplicate finder always keeps one copy, and checks both files again right before it deletes one. Copies in the Recycle Bin don't count.

## Exported files

Sizes are in bytes and dates in UTC. In the CSV file, the first row has the type `Scan` and sums everything up. Then come one row for each file, folder and link, and at the end the places without content: `Unreadable` for what failed, `Left out` for what is counted elsewhere or takes no space. An empty size means that it couldn't be read.

## Speed

Measured on one laptop (Ryzen 5 7535HS, 31 GB memory, NVMe drive, Windows 11) with 1,000,000 generated files, hidden and system ones included. Every total was compared with what had been generated.

| | |
| --- | --- |
| First scan | 1.6 s |
| Same scan again, with the list in Windows' cache | 0.3 s |
| Highest memory use of the scan | 167 MB |
| Stopping a scan | 6 ms or less |
| CSV and JSON export | 1.0 s and 1.2 s |
| Finding the duplicates among 100,001 files | 26 s |

These figures are for the scan engine without the window. The released exe used up to 390 MB with the same files, and its window never took longer than 0.3 s to answer. A slower drive takes longer.

## Known limits

- A full scan of a real Windows system drive with administrator rights was never run. Full access was tested on generated folders only.
- Shizuku and root are experimental. Both were tested on an Android 16 emulator, root with a test tool in place of a real root app. Neither was tried on a phone.
- Sukod was not tried on a real phone, a real memory card or with a screen reader. The ARM64 app was built and checked, but only its version for the emulator was ever started.
- Windows can list an old size for a file that has several names, or had them, until something opens it. Sukod shows the real size when the name it was last changed through is part of the scan.
- Sukod needs about 19 MB free on drive C: for its first start. Each new version adds a folder of that size, and the old one stays until you delete it.
- Recycling as another administrator account uses the Recycle Bin of that account.
- A second Windows on another drive is not protected.
- Online-only files are recognised when the cloud app registers them with Windows. Sukod never downloads them.
- With root, the read-only system partitions can add up to slightly more than Android reports.
- Network drives are listed and can be scanned, but this was never tested. Sukod doesn't delete anything on them.
- Scheduled scans, a command line and automatic cleanup are not part of this version.

## Build it yourself

Needs the .NET 10 SDK. The Android app also needs its workload, JDK 21 and the Android SDK 36.

```
dotnet run --project src/Sukod.Windows
dotnet run --project tests/Sukod.Tests
dotnet build src/Sukod.Android
```

## License

[MIT](LICENSE). Parts by others are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
