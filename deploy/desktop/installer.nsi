Unicode true
Name "TitusBooks"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "LegalCopyright" "Copyright (c) TitusBooks contributors"
VIAddVersionKey "ProductName" "TitusBooks"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "TitusBooks desktop installer"
VIAddVersionKey "FileVersion" "${VERSION}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\TitusBooks"
RequestExecutionLevel user
!define UNINSTALL "Software\Microsoft\Windows\CurrentVersion\Uninstall\TitusBooks"
Section
    SetOutPath "$INSTDIR"
    File "${INPUT}/FinancialApp.Desktop.exe"
    File "${INPUT}/appsettings.json"
    CreateShortcut "$SMPROGRAMS\TitusBooks.lnk" "$INSTDIR\FinancialApp.Desktop.exe"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    WriteRegStr HKCU "${UNINSTALL}" "DisplayName" "TitusBooks"
    WriteRegStr HKCU "${UNINSTALL}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "${UNINSTALL}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
SectionEnd

Section "Uninstall"
    Delete "$SMPROGRAMS\TitusBooks.lnk"
    Delete "$INSTDIR\FinancialApp.Desktop.exe"
    Delete "$INSTDIR\appsettings.json"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
    DeleteRegKey HKCU "${UNINSTALL}"
SectionEnd
