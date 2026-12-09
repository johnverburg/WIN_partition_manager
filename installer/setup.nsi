; Johnny Bravo Partition Manager — installer (Windows 7 SP1 … Windows 11, Server 2012 … 2025; x86, x64, ARM64)
Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!include "LogicLib.nsh"

!define APP      "Johnny Bravo Partition Manager"
!define EXE      "JohnnyBravoPartition.exe"
!define VERSION  "1.0.4"
!define UNKEY    "Software\Microsoft\Windows\CurrentVersion\Uninstall\JohnnyBravoPartition"

Name "${APP}"
OutFile "..\out\JohnnyBravoPartition-Setup-${VERSION}.exe"
InstallDir "$PROGRAMFILES\Johnny Bravo Partition Manager"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
BrandingText "${APP} ${VERSION}"
VIProductVersion "1.0.4.0"
VIAddVersionKey /LANG=1033 "ProductName" "${APP}"
VIAddVersionKey /LANG=1033 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1033 "FileDescription" "${APP} Setup"
VIAddVersionKey /LANG=1033 "LegalCopyright" "John Verburg"

!define MUI_ICON "..\assets\app.ico"
!define MUI_UNICON "..\assets\app.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Dutch"
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "German"

LangString NoNet ${LANG_DUTCH}   "Dit programma heeft .NET Framework 4.5 of nieuwer nodig (Windows 8.1/2012 R2 en nieuwer hebben dat al; op Windows 7 eerst .NET Framework 4.8 installeren).$\r$\n$\r$\nToch doorgaan?"
LangString NoNet ${LANG_ENGLISH} "This program needs .NET Framework 4.5 or newer (built in from Windows 8.1/2012 R2; on Windows 7 install .NET Framework 4.8 first).$\r$\n$\r$\nContinue anyway?"
LangString NoNet ${LANG_GERMAN}  "Dieses Programm benötigt .NET Framework 4.5 oder neuer (ab Windows 8.1/2012 R2 enthalten; unter Windows 7 zuerst .NET Framework 4.8 installieren).$\r$\n$\r$\nTrotzdem fortfahren?"
LangString SecApp ${LANG_DUTCH}   "Programma"
LangString SecApp ${LANG_ENGLISH} "Program"
LangString SecApp ${LANG_GERMAN}  "Programm"
LangString SecDesk ${LANG_DUTCH}   "Snelkoppeling op bureaublad"
LangString SecDesk ${LANG_ENGLISH} "Desktop shortcut"
LangString SecDesk ${LANG_GERMAN}  "Desktopverknüpfung"
LangString SecUsb ${LANG_DUTCH}   "Bouwscript voor opstartbare USB/ISO"
LangString SecUsb ${LANG_ENGLISH} "Bootable USB/ISO build script"
LangString SecUsb ${LANG_GERMAN}  "Skript für bootfähigen USB/ISO"

Function .onInit
  !insertmacro MUI_LANGDLL_DISPLAY
  ${If} ${RunningX64}
    SetRegView 64
    StrCpy $INSTDIR "$PROGRAMFILES64\Johnny Bravo Partition Manager"
  ${EndIf}
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < 378389
    IfSilent +2
    MessageBox MB_YESNO|MB_ICONEXCLAMATION "$(NoNet)" IDYES +2
    Abort
  ${EndIf}
FunctionEnd

Function un.onInit
  ${If} ${RunningX64}
    SetRegView 64
  ${EndIf}
FunctionEnd

Section "$(SecApp)" SEC_APP
  SectionIn RO
  SetShellVarContext all
  ; remove an install of 1.0.3, which was called "stack42 Partition Manager" (same program)
  ReadRegStr $0 HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\stack42PartitionManager" "InstallLocation"
  ${If} $0 != ""
  ${AndIf} ${FileExists} "$0\uninstall.exe"
    ExecWait '"$0\uninstall.exe" /S _?=$0'
    Delete "$0\uninstall.exe"
    RMDir "$0"
  ${EndIf}
  SetOutPath "$INSTDIR"
  File "..\out\${EXE}"
  File "..\README.md"
  CreateDirectory "$SMPROGRAMS\${APP}"
  CreateShortcut "$SMPROGRAMS\${APP}\${APP}.lnk" "$INSTDIR\${EXE}"
  CreateShortcut "$SMPROGRAMS\${APP}\${APP} (demo).lnk" "$INSTDIR\${EXE}" "--demo"
  WriteUninstaller "$INSTDIR\uninstall.exe"
  WriteRegStr HKLM "${UNKEY}" "DisplayName" "${APP}"
  WriteRegStr HKLM "${UNKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "${UNKEY}" "Publisher" "John Verburg"
  WriteRegStr HKLM "${UNKEY}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKLM "${UNKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UNKEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKLM "${UNKEY}" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegDWORD HKLM "${UNKEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNKEY}" "NoRepair" 1
  WriteRegDWORD HKLM "${UNKEY}" "EstimatedSize" 600
SectionEnd

Section "$(SecDesk)" SEC_DESK
  SetShellVarContext all
  CreateShortcut "$DESKTOP\${APP}.lnk" "$INSTDIR\${EXE}"
SectionEnd

Section "$(SecUsb)" SEC_USB
  SetOutPath "$INSTDIR\USB"
  File "..\winpe\Build-JBPartitionUSB.ps1"
  File "..\winpe\Build-JBPartitionUSB.cmd"
  SetShellVarContext all
  CreateShortcut "$SMPROGRAMS\${APP}\USB-ISO builder.lnk" "$INSTDIR\USB"
SectionEnd

Section "Uninstall"
  SetShellVarContext all
  Delete "$INSTDIR\${EXE}"
  Delete "$INSTDIR\README.md"
  Delete "$INSTDIR\settings.ini"
  Delete "$INSTDIR\USB\Build-JBPartitionUSB.ps1"
  Delete "$INSTDIR\USB\Build-JBPartitionUSB.cmd"
  RMDir "$INSTDIR\USB"
  Delete "$INSTDIR\uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${APP}\*.lnk"
  RMDir "$SMPROGRAMS\${APP}"
  Delete "$DESKTOP\${APP}.lnk"
  DeleteRegKey HKLM "${UNKEY}"
SectionEnd
