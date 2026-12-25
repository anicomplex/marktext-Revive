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
!define MUI_WELCOMEFINISHPAGE_BITMAP "sidebar.bmp"
!define MUI_WELCOMEPAGE_TEXT "$(TEXT_WELCOME)"
!define MUI_COMPONENTSPAGE_SMALLDESC
!define MUI_LANGDLL_ALLLANGUAGES
!define MUI_LANGDLL_REGISTRY_ROOT HKCU
!define MUI_LANGDLL_REGISTRY_KEY "Software\MarkText Revive"
!define MUI_LANGDLL_REGISTRY_VALUENAME "InstallerLanguage"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"

!insertmacro MUI_PAGE_WELCOME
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

LangString TEXT_WELCOME ${LANG_ENGLISH} "MarkText Revive is a native Markdown editor for Windows, written in C# and WPF. It contains no Electron and no browser engine.$\r$\n$\r$\nIt is a rewrite of the open-source editor MarkText, which can stay installed next to it.$\r$\n$\r$\nYou need no administrator rights and no separate .NET. Your documents stay on this computer."
LangString TEXT_WELCOME ${LANG_SIMPCHINESE} "MarkText Revive 是 Windows 原生的 Markdown 编辑器，使用 C# 和 WPF 编写，不含 Electron，也不内置浏览器内核。$\r$\n$\r$\n它由开源编辑器 MarkText 重写而来，可以与原版同时安装。$\r$\n$\r$\n安装不需要管理员权限，也不需要另装 .NET。文档只保存在你的电脑上。"
LangString TEXT_WELCOME ${LANG_TRADCHINESE} "MarkText Revive 是 Windows 原生的 Markdown 編輯器，以 C# 和 WPF 編寫，不含 Electron，也不內建瀏覽器核心。$\r$\n$\r$\n它由開放原始碼編輯器 MarkText 重寫而來，可以與原版同時安裝。$\r$\n$\r$\n安裝不需要系統管理員權限，也不需要另外安裝 .NET。文件只保存在你的電腦上。"
LangString TEXT_WELCOME ${LANG_JAPANESE} "MarkText Revive は、C# と WPF で書かれた Windows ネイティブの Markdown エディターです。Electron もブラウザーエンジンも含みません。$\r$\n$\r$\nオープンソースのエディター MarkText を書き直したもので、元の版と同時にインストールできます。$\r$\n$\r$\n管理者権限も .NET の別途インストールも不要です。文書はこのコンピューターに保存されます。"
LangString TEXT_WELCOME ${LANG_KOREAN} "MarkText Revive는 C#과 WPF로 작성된 Windows 네이티브 Markdown 편집기입니다. Electron과 브라우저 엔진을 포함하지 않습니다.$\r$\n$\r$\n오픈 소스 편집기 MarkText를 다시 작성한 것으로, 원래 버전과 함께 설치할 수 있습니다.$\r$\n$\r$\n관리자 권한이나 별도의 .NET 설치가 필요하지 않습니다. 문서는 이 컴퓨터에 저장됩니다."
LangString TEXT_WELCOME ${LANG_GERMAN} "MarkText Revive ist ein nativer Markdown-Editor für Windows, geschrieben in C# und WPF. Er enthält weder Electron noch eine Browser-Engine.$\r$\n$\r$\nEr ist eine Neufassung des quelloffenen Editors MarkText, der daneben installiert bleiben kann.$\r$\n$\r$\nAdministratorrechte und eine eigene .NET-Installation sind nicht nötig. Ihre Dokumente bleiben auf diesem Computer."
LangString TEXT_WELCOME ${LANG_FRENCH} "MarkText Revive est un éditeur Markdown natif pour Windows, écrit en C# et WPF. Il ne contient ni Electron ni moteur de navigateur.$\r$\n$\r$\nC'est une réécriture de l'éditeur libre MarkText, qui peut rester installé à côté.$\r$\n$\r$\nAucun droit d'administrateur ni installation séparée de .NET n'est nécessaire. Vos documents restent sur cet ordinateur."
LangString TEXT_WELCOME ${LANG_SPANISH} "MarkText Revive es un editor de Markdown nativo para Windows, escrito en C# y WPF. No contiene Electron ni un motor de navegador.$\r$\n$\r$\nEs una reescritura del editor de código abierto MarkText, que puede seguir instalado al mismo tiempo.$\r$\n$\r$\nNo necesita permisos de administrador ni instalar .NET por separado. Sus documentos permanecen en este equipo."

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
  WriteRegStr HKCU "Software\MarkText Revive\Capabilities" "ApplicationDescription" "Native Markdown editor for Windows"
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
