Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!define APPKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\SoundLink"
!define RUNKEY "Software\Microsoft\Windows\CurrentVersion\Run"
Name "SoundLink ${VERSION}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\SoundLink"
RequestExecutionLevel user
SetCompressor /SOLID lzma
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "SoundLink"
VIAddVersionKey "FileDescription" "SoundLink 桌面端安装程序"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "SoundLink"
!define MUI_ICON "..\windows\SoundLink\SoundLink.ico"
!define MUI_WELCOMEPAGE_TEXT "将为当前用户安装 SoundLink 桌面端。$\r$\n$\r$\n如果旧版本仍在运行，请先右键单击任务栏托盘里的 SoundLink 图标，选择“退出”。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\SoundLink.exe"
!define MUI_FINISHPAGE_RUN_PARAMETERS "--show"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

!macro CheckRunning
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\SoundLink.Desktop.Single") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_OK|MB_ICONEXCLAMATION "请先从系统托盘退出 SoundLink，再重试。" /SD IDOK
    Abort
  ${EndIf}
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_OK "需要 64 位 Windows。" /SD IDOK
    Abort
  ${EndIf}
  !insertmacro CheckRunning
FunctionEnd
Function un.onInit
  !insertmacro CheckRunning
FunctionEnd

Section "SoundLink"
  SetShellVarContext current
  SetOutPath "$INSTDIR"
  File /r "${WORK}/SoundLink-Windows-x64/*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\SoundLink.lnk" "$INSTDIR\SoundLink.exe"
  WriteRegStr HKCU "${APPKEY}" "DisplayName" "SoundLink"
  WriteRegStr HKCU "${APPKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${APPKEY}" "DisplayIcon" "$INSTDIR\SoundLink.exe"
  WriteRegStr HKCU "${APPKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${APPKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${APPKEY}" "NoRepair" 1
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  ReadRegStr $0 HKCU "${RUNKEY}" "SoundLink"
  ${If} $0 == '"$INSTDIR\SoundLink.exe" --login'
    DeleteRegValue HKCU "${RUNKEY}" "SoundLink"
  ${EndIf}
  DeleteRegKey HKCU "${APPKEY}"
  Delete "$SMPROGRAMS\SoundLink.lnk"
  !include "${WORK}/remove.nsh"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
