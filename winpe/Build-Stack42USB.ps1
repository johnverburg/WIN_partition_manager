<#
.SYNOPSIS
  Builds a bootable USB stick and/or ISO with stack42 Partition Manager on Windows PE.

.DESCRIPTION
  Use the bootable edition to move or resize partitions that Windows is using (C:, the page file
  volume, a system/EFI partition): those cannot be locked while that Windows is running.

  Needs (on the PC that builds the media, Windows 10/11):
    - Windows ADK            https://learn.microsoft.com/windows-hardware/get-started/adk-install
    - Windows PE add-on for the ADK (same page)
  The media boots on UEFI (also with Secure Boot) and legacy BIOS computers and on virtual
  machines (Hyper-V, VMware, Proxmox/KVM: use the ISO).

.PARAMETER UsbDrive
  Drive letter of the USB stick, e.g. E:  — THE STICK IS FORMATTED.
.PARAMETER IsoPath
  Where to write an ISO file, e.g. C:\Temp\JBPartition.iso
.PARAMETER Arch
  amd64 (Intel/AMD 64-bit, default), arm64 or x86.
.PARAMETER InputLocale
  Keyboard layout in WinPE, e.g. en-US (default), nl-NL, de-DE, or 0409:00020409 (US-International).
.PARAMETER Resolution
  Screen resolution in WinPE, default 1280x800 (falls back automatically if unsupported).

.EXAMPLE
  .\Build-Stack42USB.ps1 -UsbDrive E:
.EXAMPLE
  .\Build-Stack42USB.ps1 -IsoPath C:\Temp\JBPartition.iso
.EXAMPLE
  .\Build-Stack42USB.ps1 -UsbDrive E: -IsoPath C:\Temp\JBPartition.iso -Arch arm64 -InputLocale 0409:00020409
#>
[CmdletBinding()]
param(
    [string]$UsbDrive,
    [string]$IsoPath,
    [ValidateSet('amd64', 'arm64', 'x86')][string]$Arch = 'amd64',
    [string]$ExePath,
    [string]$WorkDir = (Join-Path $env:TEMP 'JBPartition-WinPE'),
    [string]$InputLocale = 'en-US',
    [string]$Resolution = '1280x800'
)

$ErrorActionPreference = 'Stop'
function Step($t) { Write-Host ''; Write-Host "==> $t" -ForegroundColor Yellow }
function Fail($t) { Write-Host ''; Write-Host "ERROR: $t" -ForegroundColor Red; exit 1 }

# ---------------------------------------------------------------- checks
$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Fail 'Run this script as Administrator.'
}
if (-not $UsbDrive -and -not $IsoPath) { Fail 'Specify -UsbDrive E: and/or -IsoPath C:\path\file.iso' }
if ($UsbDrive) {
    $UsbDrive = $UsbDrive.TrimEnd('\').ToUpper()
    if ($UsbDrive -notmatch '^[A-Z]:$') { Fail "-UsbDrive must look like E:" }
    if ("$UsbDrive\" -eq "$env:SystemDrive\") { Fail 'That is the system drive.' }
    $vol = Get-WmiObject Win32_LogicalDisk -Filter "DeviceID='$UsbDrive'"
    if (-not $vol) { Fail "Drive $UsbDrive not found." }
    if ($vol.DriveType -ne 2) {
        Write-Host "Warning: $UsbDrive is not reported as a removable drive (some USB SSDs are fixed disks)." -ForegroundColor Yellow
    }
}
if (-not $ExePath) {
    foreach ($c in @((Join-Path $PSScriptRoot 'stack42-PartitionManager.exe'), (Join-Path (Split-Path $PSScriptRoot) 'stack42-PartitionManager.exe'))) {
        if (Test-Path $c) { $ExePath = $c; break }
    }
}
if (-not $ExePath -or -not (Test-Path $ExePath)) { Fail 'stack42-PartitionManager.exe not found. Put it next to this script or pass -ExePath.' }

$kits = $null
foreach ($k in 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots', 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots') {
    $v = (Get-ItemProperty $k -ErrorAction SilentlyContinue).KitsRoot10
    if ($v) { $kits = $v; break }
}
if (-not $kits) { Fail 'Windows ADK not found. Install the ADK and the Windows PE add-on first (see the help: Get-Help .\Build-Stack42USB.ps1).' }
$adk = Join-Path $kits 'Assessment and Deployment Kit'
$dandi = Join-Path $adk 'Deployment Tools\DandISetEnv.bat'
$peRoot = Join-Path $adk "Windows Preinstallation Environment\$Arch"
$ocs = Join-Path $peRoot 'WinPE_OCs'
if (-not (Test-Path $dandi)) { Fail "ADK Deployment Tools not found ($dandi)." }
if (-not (Test-Path $peRoot)) { Fail "Windows PE add-on for $Arch not found ($peRoot). Install the 'Windows PE add-on for the ADK'." }

# ---------------------------------------------------------------- WinPE working copy
Step "Preparing Windows PE ($Arch) in $WorkDir"
$mount = Join-Path $WorkDir 'mount'
if (Test-Path $mount) { & dism.exe /Unmount-Image /MountDir:"$mount" /Discard 2>$null | Out-Null }
if (Test-Path $WorkDir) { Remove-Item $WorkDir -Recurse -Force }
& cmd.exe /c "call `"$dandi`" >nul && copype.cmd $Arch `"$WorkDir`""
if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $WorkDir 'media\sources\boot.wim'))) { Fail 'copype failed.' }

Step 'Mounting boot.wim'
& dism.exe /Mount-Image /ImageFile:"$WorkDir\media\sources\boot.wim" /Index:1 /MountDir:"$mount"
if ($LASTEXITCODE -ne 0) { Fail 'Mounting boot.wim failed.' }

$ok = $false
try {
    # .NET Framework + WMI + storage cmdlets. Order matters (dependencies first).
    Step 'Adding WMI, .NET Framework, PowerShell and storage components'
    $lang = (Get-ChildItem $ocs -Directory | Where-Object { $_.Name -match '^[a-z]{2}-[a-z]{2}$' } | Select-Object -First 1).Name
    if (Test-Path (Join-Path $ocs 'en-us')) { $lang = 'en-us' }
    foreach ($pkg in 'WinPE-WMI', 'WinPE-NetFx', 'WinPE-Scripting', 'WinPE-PowerShell', 'WinPE-StorageWMI', 'WinPE-DismCmdlets', 'WinPE-FontSupport-WinRE') {
        $cab = Join-Path $ocs "$pkg.cab"
        if (-not (Test-Path $cab)) {
            if ($pkg -eq 'WinPE-NetFx') { Fail "WinPE-NetFx is not available for $Arch in this ADK, and the program needs .NET Framework. Build with -Arch amd64 instead." }
            Write-Host "  (skipping $pkg: not in this ADK)"; continue
        }
        Write-Host "  + $pkg"
        & dism.exe /Image:"$mount" /Add-Package /PackagePath:"$cab" /Quiet | Out-Null
        if ($LASTEXITCODE -ne 0 -and $pkg -in 'WinPE-WMI', 'WinPE-NetFx') { Fail "Adding $pkg failed." }
        $lcab = Join-Path $ocs "$lang\$($pkg)_$lang.cab"
        if (Test-Path $lcab) { & dism.exe /Image:"$mount" /Add-Package /PackagePath:"$lcab" /Quiet | Out-Null }
    }

    Step 'Copying the program'
    $dest = Join-Path $mount 'STACK42'
    New-Item -ItemType Directory -Force $dest | Out-Null
    Copy-Item $ExePath $dest -Force
    $readme = Join-Path (Split-Path $ExePath) 'README.md'
    if (Test-Path $readme) { Copy-Item $readme $dest -Force }

    # startnet.cmd: start from the USB stick when present (journal + logs survive a reboot there),
    # otherwise from the RAM disk.
    $startnet = @'
@echo off
wpeinit
powercfg /s 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c >nul 2>&1
set JB=X:\STACK42
for %%d in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do (
  if exist "%%d:\STACK42\stack42-PartitionManager.exe" if exist "%%d:\STACK42\usb.flag" set JB=%%d:\STACK42
)
echo.
echo   stack42 Partition Manager  -  %JB%
echo   Close the program to restart, shut down or return to this prompt.
echo   Start it again with:  "%JB%\stack42-PartitionManager.exe"
echo.
start "" "%JB%\stack42-PartitionManager.exe"
'@
    Set-Content -Path (Join-Path $mount 'Windows\System32\startnet.cmd') -Value $startnet -Encoding ASCII

    $w, $h = $Resolution.Split('x')
    $unattend = @"
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend">
  <settings pass="windowsPE">
    <component name="Microsoft-Windows-Setup" processorArchitecture="$Arch" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <Display><ColorDepth>32</ColorDepth><HorizontalResolution>$w</HorizontalResolution><VerticalResolution>$h</VerticalResolution></Display>
    </component>
  </settings>
</unattend>
"@
    Set-Content -Path (Join-Path $mount 'Unattend.xml') -Value $unattend -Encoding UTF8

    Step "Keyboard layout: $InputLocale"
    & dism.exe /Image:"$mount" /Set-InputLocale:$InputLocale | Out-Null
    $ok = $true
}
finally {
    Step ($(if ($ok) { 'Saving boot.wim' } else { 'Discarding changes' }))
    & dism.exe /Unmount-Image /MountDir:"$mount" $(if ($ok) { '/Commit' } else { '/Discard' })
}
if (-not $ok) { exit 1 }

# A copy on the media itself: when started from the stick, journals and logs are written there.
$media = Join-Path $WorkDir 'media'
New-Item -ItemType Directory -Force (Join-Path $media 'STACK42') | Out-Null
Copy-Item $ExePath (Join-Path $media 'STACK42') -Force

# ---------------------------------------------------------------- output
$make = Join-Path $adk 'Windows Preinstallation Environment\MakeWinPEMedia.cmd'
if ($IsoPath) {
    Step "Writing ISO $IsoPath"
    if (Test-Path $IsoPath) { Remove-Item $IsoPath -Force }
    & cmd.exe /c "call `"$dandi`" >nul && `"$make`" /ISO `"$WorkDir`" `"$IsoPath`""
    if ($LASTEXITCODE -ne 0) { Fail 'MakeWinPEMedia /ISO failed.' }
}
if ($UsbDrive) {
    Write-Host ''
    Write-Host "All data on $UsbDrive will be erased." -ForegroundColor Red
    $answer = Read-Host "Type YES to format $UsbDrive and make it bootable"
    if ($answer -ne 'YES') { Fail 'Cancelled.' }
    Step "Writing USB stick $UsbDrive"
    & cmd.exe /c "call `"$dandi`" >nul && `"$make`" /UFD /F `"$WorkDir`" $UsbDrive"
    if ($LASTEXITCODE -ne 0) { Fail 'MakeWinPEMedia /UFD failed. (Sticks over 32 GB: MakeWinPEMedia formats FAT32; use a stick of 32 GB or smaller, or write the ISO with Rufus.)' }
    Set-Content -Path "$UsbDrive\STACK42\usb.flag" -Value 'Journals and logs of moves started from this stick are kept in this folder.' -Encoding ASCII
}

Step 'Done'
if ($UsbDrive) { Write-Host "Boot the computer from $UsbDrive (UEFI or legacy BIOS). Secure Boot can stay on." }
if ($IsoPath) { Write-Host "Attach $IsoPath to a VM, or write it to a stick with Rufus/Ventoy." }
