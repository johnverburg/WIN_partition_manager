# Johnny Bravo Partition Manager

A partition manager for Windows that moves, grows and shrinks partitions. It shares its look with
the Johnny Bravo LAN Scanner: one
accent colour (the blond quiff, `#ffc629`), light and dark themes, and Dutch / English / German.

![Main window](docs/screenshot-light.png)

You plan changes in a queue first. The partition list and the disk map show what the disks will look
like. Nothing is written until you press the yellow button.

| Dark theme | Resize / move dialog |
|---|---|
| ![Dark](docs/screenshot-dark.png) | ![Resize](docs/screenshot-resize.png) |

> **Status:** version 1.0.4. The move engine and the FAT resizer pass automated tests on disk images.
> The Windows-specific code has not yet been run on real disks: partition tables, volume locking,
> diskpart and boot repair. Try it in a VM first, or use **More › Simulation mode**, which checks and
> logs everything but writes nothing.

---

## Downloads

All files are in [`release/`](release):

| File | Use |
|---|---|
| `JohnnyBravoPartition-Setup-1.0.4.exe` | Installer with a Start menu entry and an uninstaller. Silent install: `/S` |
| `JohnnyBravoPartition-1.0.4-x64.msi` | MSI for Intune, GPO or SCCM on 64-bit Windows, including Windows 11 ARM64 |
| `JohnnyBravoPartition-1.0.4-x86.msi` | MSI for 32-bit Windows |
| `JohnnyBravoPartition-1.0.4-portable.zip` | Runs without installing. Includes the bootable USB/ISO builder |
| `SHA256SUMS.txt` | Checksums |

One executable covers every CPU. It is built "AnyCPU" against .NET Framework 4.5:

* It runs natively on x64 and x86.
* It runs natively on ARM64 where .NET Framework 4.8.1 is installed (Windows 11 ARM). Elsewhere on ARM64 it runs under emulation.
* It always asks for administrator rights.

Deploy with Intune (Win32 app or line-of-business MSI):

```
msiexec /i JohnnyBravoPartition-1.0.4-x64.msi /qn
JohnnyBravoPartition-Setup-1.0.4.exe /S
```

## Changes

* **1.0.4** — Back to the name **Johnny Bravo Partition Manager** and the `JohnnyBravoPartition…` file names. Upgrading from 1.0.3 ("stack42 Partition Manager"): the setup removes that install, the MSI upgrades it in place, and settings are carried over.
* **1.0.3** — Released as "stack42 Partition Manager".
* **1.0.2** — Update button: the program checks GitHub for a newer release (at startup, or via *More › Check for updates*). The update is downloaded, checked against the release's SHA256SUMS.txt, and installed the same way the program was installed: setup.exe, MSI, or by replacing the portable exe.
* **1.0.1** — Grow and shrink an unlocked BitLocker volume that has NTFS inside (Windows 11 encrypts C: by default, also in VMs). BitLocker stays on; Windows resizes the encrypted volume itself. The message for in-use partitions now only appears when neither resizing nor moving is possible.
* **1.0.0** — First release.

## Supported systems

**Operating systems:** Windows 7 SP1, 8, 8.1, 10 and 11; Windows Server 2012, 2012 R2, 2016,
2019, 2022 and 2025.

.NET Framework 4.5 or newer is required. It is built into Windows 8.1 and Server 2012 R2 and
later. Windows 7 and Server 2012 may need .NET Framework 4.8 installed first.

**Devices:**

* HDD, SSD, SSHD and NVMe
* Hardware RAID volumes
* IDE, SATA, SCSI and SAS disks
* iSCSI and IEEE 1394 (FireWire)
* USB 1.0, 2.0 and 3.0 disks, and removable media
* Virtual disks (Hyper-V, VMware, Proxmox/KVM)
* UEFI/EFI boot disks
* MBR and GPT partition styles

**File systems:**

| | NTFS (also inside an unlocked BitLocker volume) | FAT32 / FAT16 / FAT12 | exFAT, ReFS, Ext2/3/4, locked BitLocker, other |
|---|---|---|---|
| Move | ✓ | ✓ | ✓ |
| Grow / shrink | ✓ | ✓ | — |
| Create / delete / format / copy | ✓ | ✓ | ✓ * |

\* Ext partitions are created with the Linux partition type. Format them on Linux, because Windows
cannot make Ext file systems.

Dynamic disks and Storage Spaces are shown but not changed.

## Features

* **Resize / move.** Drag the partition or its edges, or type the free space before, the size and the
  free space after. The dialog shows the smallest and largest size possible.
* **Create, delete, format and copy** partitions. Copies can go to another disk.
* **Drive letters and labels.** You can also mark an MBR partition active and initialize an empty
  disk as GPT or MBR.
* **Check the file system** with chkdsk.
* **Repair boot files** with bcdboot, for UEFI or BIOS.
* **Undo** and **clear queue** before applying.
* **Simulation mode** checks every step and logs it, but writes nothing.
* **Demo mode** (`JohnnyBravoPartition.exe --demo`) shows made-up disks, so you can try the program
  safely.
* **Logs** are written next to the exe (portable or USB) or to `%ProgramData%\JohnnyBravoPartition\logs`.

## How a move works

A move is designed to survive a power cut:

1. The volume is locked and dismounted, so no program can write to it.
2. The partition gets a temporary "move in progress" type. That stops Windows from mounting a
   half-moved file system after a crash or reboot.
3. The data is copied in blocks of up to 16 MB, and a block is never larger than the distance the
   partition moves. That guarantees a block's source is never overwritten before the block has
   been copied, so the last block can always be copied again safely. After each block the program:
   * flushes the disk cache,
   * reads the block back and compares it,
   * records the position in a journal. The journal has two slots, each with a SHA-256 checksum, so
     it stays readable even if the power fails while it is being written.
4. Boot sector fields that hold the partition's position are updated: NTFS and FAT "hidden
   sectors", and the exFAT partition offset with its boot checksum.
5. The partition table gets the new start and the original type, and the drive letters are restored.
6. Boot fixes:
   * **MBR disks with Windows:** the offline `MountedDevices` registry entries are rewritten, and
     `bcdboot` refreshes the BCD.
   * **GPT disks:** after moving the EFI partition, `bcdboot` refreshes the firmware boot entry.
     Other GPT moves need no fix, because GPT refers to partitions by GUID.
   * **Recovery partitions:** WinRE is disabled and re-enabled around the move.

If a move is interrupted, the program offers to resume it the next time it starts. You can also
choose **More › Resume interrupted move**.

How sizes change:

* **NTFS** is grown and shrunk by Windows itself (diskpart), which moves files out of the way when
  shrinking. The smallest possible size comes from the Windows Storage API. On Windows 7 that API
  is missing, so the program estimates the minimum and Windows checks it when applying.
* **FAT** resizing uses the program's own code. FAT can grow up to the size its FAT table was made
  for at format time, and the dialog shows that limit. It can shrink down to the last cluster in use.

## Updates

The program checks this repository's latest release at startup. You can switch that off with
*More › Check for updates at startup*, and check by hand with *More › Check for updates*. When a
newer version exists, a yellow "Update available" chip appears at the top right.

The update follows how the program was installed:

* **setup.exe:** the new installer is run silently.
* **MSI:** the new MSI is installed with `msiexec`. For Intune-managed devices you will usually
  deploy the new MSI through Intune instead.
* **Portable:** the exe is replaced in place.

Each download is checked against the release's `SHA256SUMS.txt` before it runs, and the program
then restarts. The check uses GitHub's public API, so it needs this repository to be public.
The bootable USB edition does not update itself; build a new stick instead.

## Bootable USB / ISO

Windows cannot lock the volume it runs from. To move C:, the page-file volume or a partition in
front of them, start the computer from the bootable edition. Growing or shrinking C: works from
the running Windows.

Build the media on any Windows 10/11 PC that has the free
[Windows ADK and the Windows PE add-on](https://learn.microsoft.com/windows-hardware/get-started/adk-install):

```
USB\Build-JBPartitionUSB.cmd                                  # double-click; asks what to make
powershell -File Build-JBPartitionUSB.ps1 -UsbDrive E:        # formats E: and makes it bootable
powershell -File Build-JBPartitionUSB.ps1 -IsoPath C:\Temp\JBPartition.iso
```

Options:

* `-Arch amd64|arm64|x86`. ARM64 works only if your ADK contains WinPE-NetFx for ARM64; the script
  tells you if it does not.
* `-InputLocale` sets the keyboard layout, for example `nl-NL` or `0409:00020409`.
* `-Resolution` sets the screen size, default `1280x800`.

The media boots on UEFI, with Secure Boot left on, and on legacy BIOS. Use the ISO for virtual
machines, or write it to a stick with Rufus or Ventoy. When the program starts from the USB stick,
its journals and logs are kept on the stick, so an interrupted move can be resumed after a reboot.

**A common job.** The recovery partition sits right after C: and blocks growing it. Queue two steps:
move the recovery partition to the end of the disk, then grow C: into the space this frees. Both
steps run from the running Windows.

## Building

The project builds on Linux or Windows, without Visual Studio. It needs:

* the .NET SDK, for the Roslyn compiler;
* the .NET Framework 4.5 reference assemblies (on Linux: `mono-complete`);
* `nsis` and `wixl` (msitools) for the installers.

```
./build.sh        # → out/JohnnyBravoPartition.exe
./package.sh      # → release/: setup.exe, x64/x86 MSI, portable zip, source zip, checksums
```

The engine tests need `dosfstools`, `mtools` and `exfatprogs`:

```
cd tests && dotnet run -c Release
```

They cover:

* moving data on disk images, including overlapping moves and moves that are not a whole number of
  blocks;
* simulated power cuts with half-written blocks, followed by a resume;
* growing and shrinking FAT12, FAT16 and FAT32, checked with `fsck.fat`, with every file compared
  afterwards;
* the boot sector patches for FAT and exFAT, checked with `fsck.fat` and `fsck.exfat`;
* writing and reading back the Windows partition table structures, MBR and GPT, byte for byte.

`shot.sh` renders the demo mode with Mono under Xvfb, to check the layout.

## Project layout

```
src/Core/       engine — no UI
  DiskScanner.cs    disks, partition tables, volumes (Win32 IOCTLs)
  DriveLayout.cs    DRIVE_LAYOUT_INFORMATION_EX read/write
  MoveEngine.cs     crash-safe block mover + journal
  FatResizer.cs     FAT12/16/32 grow/shrink
  FsDetect.cs       file system detection, boot sector patches
  Executor.cs       runs queued operations (diskpart, layout changes, boot fixes)
  Operations.cs     operation queue and preview simulation
  Strings.cs        NL / EN / DE
src/App/        WinForms UI (custom drawn in the LAN Scanner palette)
winpe/          bootable USB / ISO builder (PowerShell + cmd launcher)
installer/      NSIS installer and WiX (wixl) MSI definitions
tests/          engine tests on disk images
```

## Known limitations

* Logical drives (inside an MBR extended partition) can be resized at the right-hand side, but not moved.
* Windows formats FAT32 only up to 32 GB.
* The executable is not code-signed, so SmartScreen may warn the first time it runs.
* Keep a backup. The program is careful, but disks and power supplies are not always reliable.
