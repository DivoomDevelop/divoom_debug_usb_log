Unicode true
!include "MUI2.nsh"
Name "Divoom USB Log"
OutFile "..\release\Divoom-USB-Log-0.1.1-win-x64-setup.exe"
InstallDir "$LOCALAPPDATA\Programs\Divoom USB Log"
InstallDirRegKey HKCU "Software\Divoom\USBLog" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
VIProductVersion "0.1.1.0"
VIAddVersionKey "ProductName" "Divoom USB Log"
VIAddVersionKey "FileDescription" "Divoom USB Log Setup"
VIAddVersionKey "FileVersion" "0.1.1"
VIAddVersionKey "LegalCopyright" "Divoom"
!define MUI_ABORTWARNING
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\DivoomUsbLog.exe"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"

Section "Divoom USB Log"
 SetOutPath "$INSTDIR"
 File "..\out\windows\DivoomUsbLog.exe"
 File "..\out\windows\divoom-adb.exe"
 File "..\out\windows\THIRD-PARTY.txt"
 File "USB-Driver.txt"
 File "..\README.md"
 WriteUninstaller "$INSTDIR\Uninstall.exe"
 WriteRegStr HKCU "Software\Divoom\USBLog" "InstallDir" "$INSTDIR"
 WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DivoomUsbLog" "DisplayName" "Divoom USB Log"
 WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DivoomUsbLog" "Publisher" "Divoom"
 WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DivoomUsbLog" "DisplayVersion" "0.1.1"
 WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DivoomUsbLog" "UninstallString" '"$INSTDIR\Uninstall.exe"'
 CreateShortcut "$SMPROGRAMS\Divoom USB Log.lnk" "$INSTDIR\DivoomUsbLog.exe"
 IfFileExists "$DESKTOP\Divoom USB Log.lnk" +3
 WriteRegStr HKCU "Software\Divoom\USBLog" "DesktopShortcut" "$INSTDIR"
 CreateShortcut "$DESKTOP\Divoom USB Log.lnk" "$INSTDIR\DivoomUsbLog.exe"
SectionEnd

Section "Uninstall"
 Delete "$INSTDIR\DivoomUsbLog.exe"
 Delete "$INSTDIR\divoom-adb.exe"
 Delete "$INSTDIR\THIRD-PARTY.txt"
 Delete "$INSTDIR\USB-Driver.txt"
 Delete "$INSTDIR\README.md"
 Delete "$INSTDIR\Uninstall.exe"
 Delete "$SMPROGRAMS\Divoom USB Log.lnk"
 ReadRegStr $0 HKCU "Software\Divoom\USBLog" "DesktopShortcut"
 StrCmp $0 "$INSTDIR" 0 +2
 Delete "$DESKTOP\Divoom USB Log.lnk"
 DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\DivoomUsbLog"
 DeleteRegKey HKCU "Software\Divoom\USBLog"
 RMDir "$INSTDIR"
SectionEnd
