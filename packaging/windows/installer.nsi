; Installer of MarkText Revive. Built by build.ps1, which passes VERSION, ARCH, SOURCE (the published files), FILES (generated
; lists of these files) and OUTPUT.
;
; It installs for the current user, needs no administrator, and never touches %APPDATA%\MarkText Revive: settings,
; recovery files and own themes survive an update and an uninstallation.
Unicode true
SetCompressor /SOLID lzma
SetCompressorDictSize 64
RequestExecutionLevel user
ManifestDPIAware true

!include MUI2.nsh
!include FileFunc.nsh
!include LogicLib.nsh
!include WinVer.nsh
!include x64.nsh

!define NAME "MarkText Revive"
!define EXE "MarkTextRevive.exe"
!define PROGID "MarkTextRevive.Markdown"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\MarkTextRevive"
!define MUTEX "Local\MarkTextRevive-Running"

Name "${NAME}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\${NAME}"
InstallDirRegKey HKCU "Software\MarkText Revive" "InstallDir"
BrandingText "${NAME} ${VERSION}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${NAME}"
VIAddVersionKey "FileDescription" "${NAME} Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "CompanyName" "anicomplex"
VIAddVersionKey "LegalCopyright" "MarkText Revive by anicomplex, based on MarkText by Luo Ran and contributors. MIT License"

!define MUI_ICON "..\..\src\MarkText.Revive\Assets\icon.ico"
!define MUI_UNICON "..\..\src\MarkText.Revive\Assets\icon.ico"
!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_SMALLDESC
!define MUI_LANGDLL_ALLLANGUAGES
!define MUI_LANGDLL_REGISTRY_ROOT HKCU
!define MUI_LANGDLL_REGISTRY_KEY "Software\MarkText Revive"
!define MUI_LANGDLL_REGISTRY_VALUENAME "InstallerLanguage"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"

!insertmacro MUI_PAGE_LICENSE "..\..\LICENSE"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "TradChinese"
!insertmacro MUI_LANGUAGE "Japanese"
!insertmacro MUI_LANGUAGE "Korean"
!insertmacro MUI_LANGUAGE "German"
!insertmacro MUI_LANGUAGE "French"
!insertmacro MUI_LANGUAGE "Spanish"

!macro Text name english chinese
  LangString ${name} ${LANG_ENGLISH} "${english}"
  LangString ${name} ${LANG_SIMPCHINESE} "${chinese}"
  LangString ${name} ${LANG_TRADCHINESE} "${english}"
  LangString ${name} ${LANG_JAPANESE} "${english}"
  LangString ${name} ${LANG_KOREAN} "${english}"
  LangString ${name} ${LANG_GERMAN} "${english}"
  LangString ${name} ${LANG_FRENCH} "${english}"
  LangString ${name} ${LANG_SPANISH} "${english}"
!macroend
!insertmacro Text SEC_APP "MarkText Revive (required)" "MarkText Revive（必需）"
!insertmacro Text SEC_FILES "Open Markdown files with MarkText Revive" "关联 Markdown 文件"
!insertmacro Text SEC_DESKTOP "Desktop shortcut" "桌面快捷方式"
!insertmacro Text TEXT_RUNNING "MarkText Revive is still running. Please save your documents and close it, then choose Retry." "MarkText Revive 正在运行。请保存文档并关闭程序，然后点击“重试”。"
!insertmacro Text TEXT_64BIT "This version needs 64-bit Windows 10 or Windows 11." "此版本需要 64 位的 Windows 10 或 Windows 11。"

!insertmacro GetSize
!insertmacro RefreshShellIcons
!insertmacro un.RefreshShellIcons

; The application holds a mutex as long as it runs.
!macro WaitForExit un
Function ${un}WaitForExit
  StrCpy $1 0
  again:
    System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "${MUTEX}") p .r0'
    ${If} $0 P= 0
      Return
    ${EndIf}
    System::Call 'kernel32::CloseHandle(p r0)'
    IfSilent 0 ask
      IntOp $1 $1 + 1
      ${If} $1 > 20
        SetErrorLevel 3
        Quit
      ${EndIf}
      Sleep 500
      Goto again
  ask:
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(TEXT_RUNNING)" IDRETRY again
    SetErrorLevel 3
    Quit
FunctionEnd
!macroend
!insertmacro WaitForExit ""
!insertmacro WaitForExit "un."

Function .onInit
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP "$(TEXT_64BIT)" /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
  SetRegView 64
  !insertmacro MUI_LANGDLL_DISPLAY
FunctionEnd

Function un.onInit
  SetRegView 64
  !insertmacro MUI_UNGETLANGUAGE
FunctionEnd

Section "$(SEC_APP)" SecApp
  SectionIn RO
  Call WaitForExit

  ; An older version may have files that this one does not. Its own list of files removes them, and nothing else.
  ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
  ${If} $0 != ""
  ${AndIf} ${FileExists} "$0\Uninstall.exe"
    CopyFiles /SILENT "$0\Uninstall.exe" "$PLUGINSDIR\old-uninstall.exe"
    ExecWait '"$PLUGINSDIR\old-uninstall.exe" /S /UPDATE _?=$0'
  ${EndIf}

  !include "${FILES}\install.nsh"
  SetOutPath "$INSTDIR"
  File /oname=markdown.ico "..\..\src\MarkText.Revive\Assets\markdown.ico"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortCut "$SMPROGRAMS\${NAME}.lnk" "$INSTDIR\${EXE}"

  WriteRegStr HKCU "Software\MarkText Revive" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${NAME}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "anicomplex"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "URLInfoAbout" "https://github.com/anicomplex/marktext-Revive"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" "$0"

  ; Known to "Open with" and to the default apps of the settings, whether or not the user wants the association now.
  WriteRegStr HKCU "Software\Classes\${PROGID}" "" "Markdown"
  WriteRegStr HKCU "Software\Classes\${PROGID}" "FriendlyTypeName" "Markdown"
  WriteRegStr HKCU "Software\Classes\${PROGID}\DefaultIcon" "" "$INSTDIR\markdown.ico"
  WriteRegStr HKCU "Software\Classes\${PROGID}\shell\open" "FriendlyAppName" "${NAME}"
  WriteRegStr HKCU "Software\Classes\${PROGID}\shell\open\command" "" '"$INSTDIR\${EXE}" "%1"'
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}" "FriendlyAppName" "${NAME}"
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}\shell\open\command" "" '"$INSTDIR\${EXE}" "%1"'
  WriteRegStr HKCU "Software\MarkText Revive\Capabilities" "ApplicationName" "${NAME}"
  WriteRegStr HKCU "Software\MarkText Revive\Capabilities" "ApplicationDescription" "Markdown editor"
  WriteRegStr HKCU "Software\RegisteredApplications" "${NAME}" "Software\MarkText Revive\Capabilities"
SectionEnd

!macro Associate extension
  WriteRegStr HKCU "Software\Classes\.${extension}\OpenWithProgids" "${PROGID}" ""
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}\SupportedTypes" ".${extension}" ""
  WriteRegStr HKCU "Software\MarkText Revive\Capabilities\FileAssociations" ".${extension}" "${PROGID}"
  ReadRegStr $0 HKCU "Software\Classes\.${extension}" ""
  ${If} $0 == ""
    WriteRegStr HKCU "Software\Classes\.${extension}" "" "${PROGID}"
  ${EndIf}
!macroend

!macro Dissociate extension
  DeleteRegValue HKCU "Software\Classes\.${extension}\OpenWithProgids" "${PROGID}"
  ReadRegStr $0 HKCU "Software\Classes\.${extension}" ""
  ${If} $0 == "${PROGID}"
    DeleteRegValue HKCU "Software\Classes\.${extension}" ""
  ${EndIf}
  DeleteRegKey /ifempty HKCU "Software\Classes\.${extension}\OpenWithProgids"
  DeleteRegKey /ifempty HKCU "Software\Classes\.${extension}"
!macroend

!macro ForEachExtension macro
  !insertmacro ${macro} md
  !insertmacro ${macro} markdown
  !insertmacro ${macro} mmd
  !insertmacro ${macro} mdown
  !insertmacro ${macro} mdtxt
  !insertmacro ${macro} mdtext
!macroend

Section "$(SEC_FILES)" SecFiles
  !insertmacro ForEachExtension Associate
  ${RefreshShellIcons}
SectionEnd

Section "$(SEC_DESKTOP)" SecDesktop
  CreateShortCut "$DESKTOP\${NAME}.lnk" "$INSTDIR\${EXE}"
SectionEnd

Section "Uninstall"
  Call un.WaitForExit
  !include "${FILES}\uninstall.nsh"
  Delete "$INSTDIR\markdown.ico"

  ; An update keeps what the user chose before: shortcuts and associations stay as they are.
  ${GetParameters} $1
  ClearErrors
  ${GetOptions} $1 "/UPDATE" $2
  ${If} ${Errors}
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
    Delete "$SMPROGRAMS\${NAME}.lnk"
    Delete "$DESKTOP\${NAME}.lnk"
    !insertmacro ForEachExtension Dissociate
    DeleteRegKey HKCU "Software\Classes\${PROGID}"
    DeleteRegKey HKCU "Software\Classes\Applications\${EXE}"
    DeleteRegValue HKCU "Software\RegisteredApplications" "${NAME}"
    DeleteRegKey HKCU "Software\MarkText Revive"
    DeleteRegKey HKCU "${UNINSTALL_KEY}"
    ${un.RefreshShellIcons}
  ${EndIf}
SectionEnd
