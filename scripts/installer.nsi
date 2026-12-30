Unicode true
ManifestDPIAware true

; Genius Battery Windows 托盘应用安装包
; 用法：makensis /DVERSION=0.3.0 scripts\installer.nsi
; 产物：dist\genius-battery-tray-v<version>-setup.exe

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "nsDialogs.nsh"
!include "x64.nsh"

!ifndef VERSION
  !define VERSION "0.0.0"
!endif

; 以下路径相对本脚本所在目录 scripts\（NSIS 编译时以脚本目录为当前目录）
!define ROOT ".."
!define SRCDIR "..\tray\bin\Release\net48"
!define ICON "..\tray\installer\icon.ico"
!define SHORTCUT_ICON "GeniusBattery-G1.ico"

!define APP_NAME "Genius Battery"
!define APP_EXE "BloodBarTray.exe"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\BloodBarTray"
!define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
!define STARTMENU_DIR "$SMPROGRAMS\Genius Battery"

Name "${APP_NAME} v${VERSION}"
OutFile "${ROOT}\dist\genius-battery-tray-v${VERSION}-setup.exe"
InstallDir "$PROGRAMFILES64\BloodBarTray"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
SetCompressorDictSize 64
BrandingText "Genius Battery"

!define MUI_ICON "${ICON}"
!define MUI_UNICON "${ICON}"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "立即运行 Genius Battery（显示在系统托盘）"

; 无欢迎页、无组件页：安装目录 → 安装 → 完成（桌面快捷方式总是创建）
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
UninstPage custom un.DataPage un.DataPageLeave
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "SimpChinese"

; ---------- 公共：检测 BloodBarTray.exe 是否在运行 ----------
; 返回值：$R0 = 1 正在运行 / 0 未运行
Function CheckRunning
  ; tasklist + find 的组合：找到进程时 find 退出码 0，否则 1
  nsExec::ExecToStack 'cmd /c tasklist /FI "IMAGENAME eq ${APP_EXE}" /NH | find /I "${APP_EXE}" >NUL'
  Pop $0
  Pop $1
  StrCpy $R0 0
  ${If} $0 == 0
    StrCpy $R0 1
  ${EndIf}
FunctionEnd

Function un.CheckRunning
  nsExec::ExecToStack 'cmd /c tasklist /FI "IMAGENAME eq ${APP_EXE}" /NH | find /I "${APP_EXE}" >NUL'
  Pop $0
  Pop $1
  StrCpy $R0 0
  ${If} $0 == 0
    StrCpy $R0 1
  ${EndIf}
FunctionEnd

; ---------- 变量 ----------
Var DeleteUserData
Var DataCheckbox
Var UserDataDir

; ---------- 安装前检查 ----------
Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "Genius Battery 仅支持 64 位 Windows 10 / 11。"
    Abort
  ${EndIf}
  SetRegView 64

  ; 覆盖安装：沿用上次的安装路径作为默认目录
  ReadRegStr $0 HKLM "${UNINST_KEY}" "InstallLocation"
  ${If} $0 != ""
    StrCpy $INSTDIR $0
  ${EndIf}

  ; 正在运行则提示退出后重试
  retry_install:
    Call CheckRunning
    ${If} $R0 == 1
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "检测到 Genius Battery 正在运行。$\r$\n请先在托盘图标上右键选择「退出」，然后点击「重试」继续安装。" IDRETRY retry_install
      Abort
    ${EndIf}
FunctionEnd

; ---------- 安装区 ----------
Section "Genius Battery" SecMain
  SectionIn RO
  SetRegView 64
  SetOutPath "$INSTDIR"
  File "${SRCDIR}\${APP_EXE}"
  File "${SRCDIR}\${APP_EXE}.config"
  File "${SRCDIR}\*.dll"
  File "/oname=${SHORTCUT_ICON}" "${ICON}"
  WriteUninstaller "$INSTDIR\uninstall.exe"

  ; 开始菜单 + 桌面快捷方式（所有用户）；先清掉旧版中文命名的快捷方式
  SetShellVarContext all
  CreateDirectory "${STARTMENU_DIR}"
  Delete "${STARTMENU_DIR}\血条余额.lnk"
  Delete "${STARTMENU_DIR}\卸载 BloodBarTray.lnk"
  Delete "$DESKTOP\血条余额.lnk"
  CreateShortcut "${STARTMENU_DIR}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${SHORTCUT_ICON}" 0
  CreateShortcut "${STARTMENU_DIR}\卸载 ${APP_NAME}.lnk" "$INSTDIR\uninstall.exe"
  CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${SHORTCUT_ICON}" 0
  System::Call 'shell32::SHChangeNotify(i 0x2000, i 0x5, w "$INSTDIR\${SHORTCUT_ICON}", p 0)'
  System::Call 'shell32::SHChangeNotify(i 0x2000, i 0x5, w "$DESKTOP\${APP_NAME}.lnk", p 0)'
  System::Call 'shell32::SHChangeNotify(i 0x2000, i 0x5, w "${STARTMENU_DIR}\${APP_NAME}.lnk", p 0)'

  ; 「应用和功能」卸载项（64 位视图）
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  WriteRegStr HKLM "${UNINST_KEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKLM "${UNINST_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "${UNINST_KEY}" "Publisher" "${APP_NAME}"
  WriteRegStr HKLM "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE}"
  WriteRegStr HKLM "${UNINST_KEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKLM "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegDWORD HKLM "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINST_KEY}" "NoRepair" 1
  WriteRegDWORD HKLM "${UNINST_KEY}" "EstimatedSize" "$0"

  ; 用户之前开过「开机自启」：改指向新安装路径（只动当前用户 HKCU Run）
  SetRegView 64
  ReadRegStr $0 HKCU "${RUN_KEY}" "BloodBarTray"
  ${If} $0 != ""
    WriteRegStr HKCU "${RUN_KEY}" "BloodBarTray" '"$INSTDIR\${APP_EXE}"'
  ${EndIf}
SectionEnd

; ---------- 卸载 ----------
Function un.onInit
  SetRegView 64
  StrCpy $DeleteUserData 0
  ; 先按「当前用户」上下文记下用户数据目录：卸载区里 SetShellVarContext all 会把 $APPDATA
  ; 切到 C:\ProgramData，所以这里先把路径存好
  SetShellVarContext current
  StrCpy $UserDataDir "$APPDATA\BloodBarTray"
FunctionEnd

Function un.DataPage
  !insertmacro MUI_HEADER_TEXT "卸载 Genius Battery" "选择是否同时删除用户数据"
  nsDialogs::Create 1018
  Pop $0
  ${If} $0 == error
    Abort
  ${EndIf}
  ${NSD_CreateCheckbox} 0 0u 100% 12u "同时删除用户数据（%APPDATA%\BloodBarTray）"
  Pop $DataCheckbox
  ${NSD_Uncheck} $DataCheckbox
  ; 返回本页时恢复上次的勾选（nsDialogs 每次重新创建控件）
  ${If} $DeleteUserData == 1
    ${NSD_Check} $DataCheckbox
  ${EndIf}
  ; 勾选状态变化时立即写入 $DeleteUserData（不依赖页面 leave 回调）
  ${NSD_OnClick} $DataCheckbox un.OnDataToggle
  ${NSD_CreateLabel} 0 18u 100% 34u "不勾选则保留配置、密钥与历史记录，以后重新安装可继续使用。$\r$\n注意：仅删除执行本次卸载的当前用户的 %APPDATA%\BloodBarTray。"
  Pop $0
  nsDialogs::Show
FunctionEnd

Function un.OnDataToggle
  ${NSD_GetState} $DataCheckbox $0
  ${If} $0 == ${BST_CHECKED}
    StrCpy $DeleteUserData 1
  ${Else}
    StrCpy $DeleteUserData 0
  ${EndIf}
FunctionEnd

Function un.DataPageLeave
  ${NSD_GetState} $DataCheckbox $0
  ${If} $0 == ${BST_CHECKED}
    StrCpy $DeleteUserData 1
  ${Else}
    StrCpy $DeleteUserData 0
  ${EndIf}
FunctionEnd

Section "Uninstall"
  SetRegView 64

  ; 正在运行则提示退出后重试
  retry_uninstall:
    Call un.CheckRunning
    ${If} $R0 == 1
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "检测到 Genius Battery 正在运行。$\r$\n请先在托盘图标上右键选择「退出」，然后点击「重试」继续卸载。" IDRETRY retry_uninstall
      Abort
    ${EndIf}

  ; 程序文件（只删安装包写入的文件，避免误删用户放在该目录的其它文件）
  Delete "$INSTDIR\${APP_EXE}"
  Delete "$INSTDIR\${APP_EXE}.config"
  Delete "$INSTDIR\${SHORTCUT_ICON}"
  Delete "$INSTDIR\Microsoft.Bcl.AsyncInterfaces.dll"
  Delete "$INSTDIR\System.Buffers.dll"
  Delete "$INSTDIR\System.Memory.dll"
  Delete "$INSTDIR\System.Numerics.Vectors.dll"
  Delete "$INSTDIR\System.Runtime.CompilerServices.Unsafe.dll"
  Delete "$INSTDIR\System.Text.Encodings.Web.dll"
  Delete "$INSTDIR\System.Text.Json.dll"
  Delete "$INSTDIR\System.Threading.Tasks.Extensions.dll"
  Delete "$INSTDIR\System.ValueTuple.dll"
  Delete "$INSTDIR\uninstall.exe"

  ; 快捷方式（同时清理旧版中文命名的快捷方式残留）
  SetShellVarContext all
  Delete "${STARTMENU_DIR}\${APP_NAME}.lnk"
  Delete "${STARTMENU_DIR}\卸载 ${APP_NAME}.lnk"
  Delete "${STARTMENU_DIR}\血条余额.lnk"
  Delete "${STARTMENU_DIR}\卸载 BloodBarTray.lnk"
  RMDir "${STARTMENU_DIR}"
  Delete "$DESKTOP\${APP_NAME}.lnk"
  Delete "$DESKTOP\血条余额.lnk"

  ; 注册表：卸载项 + 开机自启
  DeleteRegKey HKLM "${UNINST_KEY}"
  DeleteRegValue HKCU "${RUN_KEY}" "BloodBarTray"

  ; 可选：删除当前用户数据（路径在 un.onInit 里按当前用户上下文记下）
  ${If} $DeleteUserData == 1
    RMDir /r "$UserDataDir"
  ${EndIf}

  RMDir "$INSTDIR"
SectionEnd
