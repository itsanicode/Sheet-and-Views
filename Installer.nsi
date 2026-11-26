Unicode true
Name "Area Batch for Revit"
OutFile "AreaBatch-Setup.exe"
InstallDir "$LOCALAPPDATA\RevitAreaBatch"
RequestExecutionLevel user
SetCompressor /SOLID lzma
VIProductVersion "1.0.0.0"
VIAddVersionKey /LANG=1033 "ProductName" "Area Batch for Revit"
VIAddVersionKey /LANG=1033 "FileDescription" "Area Batch for Revit Installer"
VIAddVersionKey /LANG=1033 "FileVersion" "1.0.0"
VIAddVersionKey /LANG=1033 "ProductVersion" "1.0.0"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Aniket Kesari"
VIAddVersionKey /LANG=1033 "Comments" "-By Aniket Kesari"

!include "MUI2.nsh"
!define MUI_ICON "Assets/AreaBatch.ico"
!define MUI_UNICON "Assets/AreaBatch.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TEXT "-By Aniket Kesari$\r$\n$\r$\nClose Revit before installing. Setup adds Area Batch to Revit 2024, 2025 and 2026 for your Windows account.$\r$\n$\r$\nSelect Install to continue."
!define MUI_WELCOMEPAGE_TITLE "Install Area Batch for Revit"
!define MUI_FINISHPAGE_NOAUTOCLOSE
!define MUI_FINISHPAGE_TEXT "Open a Revit project and select Add-Ins → Area Batch."
!define MUI_PAGE_CUSTOMFUNCTION_SHOW SetInstallLabel
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Function SetInstallLabel
    GetDlgItem $0 $HWNDPARENT 1
    SendMessage $0 ${WM_SETTEXT} 0 "STR:Install"
FunctionEnd

!macro WriteManifest YEAR
    StrCpy $1 "$APPDATA\Autodesk\Revit\Addins\${YEAR}"
    ClearErrors
    CreateDirectory "$1"
    IfErrors installError
    FileOpen $0 "$1\RevitAreaBatch.addin.tmp" w
    IfErrors installError
    FileWriteUTF16LE /BOM $0 '<?xml version="1.0" encoding="utf-16"?>$\r$\n'
    FileWriteUTF16LE $0 '<RevitAddIns><AddIn Type="Application">$\r$\n'
    FileWriteUTF16LE $0 '<Name>Area Batch</Name>$\r$\n'
    FileWriteUTF16LE $0 '<Assembly><![CDATA[$INSTDIR\1.0.0\${YEAR}\RevitAreaBatch.dll]]></Assembly>$\r$\n'
    FileWriteUTF16LE $0 '<AddInId>C9DE30AF-4315-4697-8E0C-368628FC89B0</AddInId>$\r$\n'
    FileWriteUTF16LE $0 '<FullClassName>RevitAreaBatch.Addin</FullClassName>$\r$\n'
    FileWriteUTF16LE $0 '<VendorId>ARBT</VendorId><VendorDescription>Area Batch</VendorDescription>$\r$\n'
    FileWriteUTF16LE $0 '</AddIn></RevitAddIns>$\r$\n'
    IfErrors manifestError
    FileClose $0
    ; Replace the .addin only after the complete manifest has been written.
    System::Call 'kernel32::MoveFileExW(w "$1\RevitAreaBatch.addin.tmp", w "$1\RevitAreaBatch.addin", i 0x9)i.r2'
    StrCmp $2 0 installError
!macroend

Section "Area Batch"
    ClearErrors
    SetOutPath "$INSTDIR\1.0.0\2024"
    File "bin/2024/net48/RevitAreaBatch.dll"
    SetOutPath "$INSTDIR\1.0.0\2025"
    File "bin/2025/net8.0-windows/RevitAreaBatch.dll"
    SetOutPath "$INSTDIR\1.0.0\2026"
    File "bin/2026/net8.0-windows/RevitAreaBatch.dll"
    IfErrors installError

    WriteUninstaller "$INSTDIR\Uninstall.exe"
    IfErrors installError
    !insertmacro WriteManifest 2024
    !insertmacro WriteManifest 2025
    !insertmacro WriteManifest 2026

    ClearErrors
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RevitAreaBatch" "DisplayName" "Area Batch for Revit"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RevitAreaBatch" "DisplayVersion" "1.0.0"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RevitAreaBatch" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
    WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RevitAreaBatch" "NoModify" 1
    WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RevitAreaBatch" "NoRepair" 1
    IfErrors installError
    Goto installDone

manifestError:
    FileClose $0
installError:
    MessageBox MB_ICONSTOP "Setup could not finish. Close Revit, check that your Windows account can write to its AppData folders, then run setup again."
    SetErrorLevel 1
    Abort
installDone:
SectionEnd

Section "Uninstall"
    !macro RemoveManifest YEAR
        Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\RevitAreaBatch.addin"
        Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\RevitAreaBatch.addin.tmp"
        Delete "$INSTDIR\1.0.0\${YEAR}\RevitAreaBatch.dll"
        RMDir "$INSTDIR\1.0.0\${YEAR}"
    !macroend
    !insertmacro RemoveManifest 2024
    !insertmacro RemoveManifest 2025
    !insertmacro RemoveManifest 2026
    IfFileExists "$INSTDIR\1.0.0\2024\RevitAreaBatch.dll" locked
    IfFileExists "$INSTDIR\1.0.0\2025\RevitAreaBatch.dll" locked
    IfFileExists "$INSTDIR\1.0.0\2026\RevitAreaBatch.dll" locked
    IfFileExists "$APPDATA\Autodesk\Revit\Addins\2024\RevitAreaBatch.addin" locked
    IfFileExists "$APPDATA\Autodesk\Revit\Addins\2025\RevitAreaBatch.addin" locked
    IfFileExists "$APPDATA\Autodesk\Revit\Addins\2026\RevitAreaBatch.addin" locked
    RMDir "$INSTDIR\1.0.0"
    DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RevitAreaBatch"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
    Goto uninstallDone
locked:
    MessageBox MB_ICONSTOP "Close Revit and run the uninstaller again."
    SetErrorLevel 1
    Abort
uninstallDone:
SectionEnd
