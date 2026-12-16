; The Windows installer, written for NSIS (https://nsis.sourceforge.io). installer/build.cs builds it, and passes:
;   VERSION     three numbers, like 1.2.0
;   APP_DIR     the published app, with the browser app in its browser-app folder
;   VC_REDIST   Microsoft's Visual C++ runtime installer
;   SETUP_FILE  the installer to write
;
; /STARTATLOGIN on the installer's command line (for /S, where there's no finish page) starts GhostShow at login.
;
; What ends up on the computer:
;   <install folder>\bin\            the program, replaced whole on every upgrade
;   <install folder>\uninstall.exe
;   %APPDATA%\GhostShow\             settings and fixture profiles, written by the app. Never touched here.

Unicode true
SetCompressor /SOLID lzma

!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!include "FileFunc.nsh"

!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\GhostShow"
!define SETTINGS_KEY "Software\GhostShow"
!define APP_EXE "bin\ghostshow-app.exe"
; Starting at login: the same value the app's own option reads and writes (apps/GhostShow.App/StartAtLogin.cs).
!define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
!define RUN_VALUE "GhostShow"

Var StartAtLogin   ; "1": /STARTATLOGIN was given

Name "GhostShow"
OutFile "${SETUP_FILE}"
; Per-user install: a normal double-click should not require an administrator password.
InstallDir "$LOCALAPPDATA\Programs\GhostShow"
; An upgrade goes where the last version went.
InstallDirRegKey HKCU "${SETTINGS_KEY}" "InstallDir"
RequestExecutionLevel user

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "GhostShow"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "GhostShow installer"
VIAddVersionKey "LegalCopyright" "The GhostShow authors"

!define MUI_ICON "..\apps\GhostShow.App\Assets\ghostshow.ico"
!define MUI_UNICON "..\apps\GhostShow.App\Assets\ghostshow.ico"
!define MUI_ABORTWARNING

!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_TEXT "Start GhostShow"
!define MUI_FINISHPAGE_RUN_FUNCTION StartAppAsTheUser
; A second checkbox, for starting at login: ticked if it already does (an upgrade), and what it says when Finish is
; chosen is what happens (MUI's "show readme" checkbox, used for this).
!define MUI_FINISHPAGE_SHOWREADME ""
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Start GhostShow when I log in (in the tray, so the show is ready)"
!define MUI_FINISHPAGE_SHOWREADME_FUNCTION NothingMore
!define MUI_PAGE_CUSTOMFUNCTION_SHOW FinishPageShown
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE FinishPageLeft
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; A running program's file can't be opened for writing, which tells us whether GhostShow is running. It might be running
; a show, so ask the person to close it rather than closing it for them.
!macro WaitForAppToClose un
Function ${un}WaitForAppToClose
  retry:
    IfFileExists "$INSTDIR\${APP_EXE}" 0 closed
    ClearErrors
    FileOpen $0 "$INSTDIR\${APP_EXE}" a
    IfErrors running
    FileClose $0
    Goto closed
  running:
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "GhostShow is running, perhaps with only its icon in the tray. Quit it (File > Exit, or Quit GhostShow on the tray icon), then choose Retry." /SD IDCANCEL IDRETRY retry
    Abort
  closed:
FunctionEnd
!macroend
!insertmacro WaitForAppToClose ""
!insertmacro WaitForAppToClose "un."

; Starts GhostShow at login with only its tray icon, or no longer does.
Function WriteStartAtLogin
  WriteRegStr HKCU "${RUN_KEY}" "${RUN_VALUE}" '"$INSTDIR\${APP_EXE}" --background'
FunctionEnd

Function NothingMore
FunctionEnd

Function FinishPageShown
  ReadRegStr $0 HKCU "${RUN_KEY}" "${RUN_VALUE}"
  StrCmp $0 "" +2
  SendMessage $mui.FinishPage.ShowReadme ${BM_SETCHECK} ${BST_CHECKED} 0
FunctionEnd

Function FinishPageLeft
  SendMessage $mui.FinishPage.ShowReadme ${BM_GETCHECK} 0 0 $0
  StrCmp $0 ${BST_CHECKED} 0 off
  Call WriteStartAtLogin
  Return
  off:
  DeleteRegValue HKCU "${RUN_KEY}" "${RUN_VALUE}"
FunctionEnd

; This installer runs as administrator, and a program it starts directly would too: it would use the administrator's
; settings if that's a different account. Explorer starts it as the person who is logged in.
Function StartAppAsTheUser
  Exec '"$WINDIR\explorer.exe" "$INSTDIR\${APP_EXE}"'
FunctionEnd

; The sound library (SoundFlow's miniaudio.dll) needs the Visual C++ runtime, which a fresh Windows may not have. The
; rest of the app runs without it, so a failure here is a warning and not the end of the install.
Function InstallVisualCppRuntimeIfMissing
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64" "Installed"
  StrCmp $0 "1" done
  DetailPrint "Installing the Visual C++ runtime..."
  InitPluginsDir
  File "/oname=$PLUGINSDIR\VC_redist.x64.exe" "${VC_REDIST}"
  ExecWait '"$PLUGINSDIR\VC_redist.x64.exe" /install /quiet /norestart' $0
  ; 3010: installed, restart needed. 1638: a newer version is already there.
  StrCmp $0 "0" done
  StrCmp $0 "3010" done
  StrCmp $0 "1638" done
  MessageBox MB_OK|MB_ICONEXCLAMATION "The Visual C++ runtime couldn't be installed (error $0), so GhostShow may not be able to play sound." /SD IDOK
  done:
FunctionEnd

Function .onInit
  SetRegView 64
  SetShellVarContext current
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/STARTATLOGIN" $1
  ${IfNot} ${Errors}
    StrCpy $StartAtLogin "1"
  ${EndIf}
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "GhostShow needs 64-bit Windows 10 or newer." /SD IDOK
    Abort
  ${EndIf}
FunctionEnd

Section "GhostShow" SectionApp
  SectionIn RO
  Call WaitForAppToClose
  Call InstallVisualCppRuntimeIfMissing

  RMDir /r "$INSTDIR\bin"
  SetOutPath "$INSTDIR\bin"
  File /r "${APP_DIR}\*"

  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\uninstall.exe"
  CreateShortCut "$SMPROGRAMS\GhostShow.lnk" "$INSTDIR\${APP_EXE}"

  WriteRegStr HKCU "${SETTINGS_KEY}" "InstallDir" "$INSTDIR"
  ; For Windows' list of installed apps.
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" $0
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "GhostShow"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "GhostShow"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1

  ; Without a finish page (/S), only /STARTATLOGIN changes it; otherwise the finish page's checkbox does.
  ${If} $StartAtLogin == "1"
    Call WriteStartAtLogin
  ${EndIf}
SectionEnd

Section "Desktop shortcut" SectionDesktopShortcut
  SetShellVarContext current
  CreateShortCut "$DESKTOP\GhostShow.lnk" "$INSTDIR\${APP_EXE}"
SectionEnd

Function un.onInit
  SetRegView 64
  SetShellVarContext current
FunctionEnd

; Only removes what the installer put there, and the install folder only if that leaves it empty: the person may have
; chosen a folder with other things in it. Settings in %APPDATA% and shows stay. The Visual C++ runtime stays too,
; because other programs may be using it.
Section "Uninstall"
  Call un.WaitForAppToClose
  Delete "$SMPROGRAMS\GhostShow.lnk"
  Delete "$DESKTOP\GhostShow.lnk"
  RMDir /r "$INSTDIR\bin"
  Delete "$INSTDIR\uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
  DeleteRegKey HKCU "${SETTINGS_KEY}"
  DeleteRegValue HKCU "${RUN_KEY}" "${RUN_VALUE}"
SectionEnd
