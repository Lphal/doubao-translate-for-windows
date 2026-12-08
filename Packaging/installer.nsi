; 豆包翻译的 NSIS 安装包脚本（替代 WiX 方案）。
;
; 设计：
; - 用户级安装（RequestExecutionLevel user）：不弹 UAC，默认装到
;   %LOCALAPPDATA%\Programs\豆包翻译，安装目录可在向导中修改。
; - 简体中文界面（NSIS 自带 SimpChinese）。
; - 文件来自 dotnet publish 的输出目录 ..\dist\Release。
; - 安装/卸载前检查应用是否在运行，避免文件被占用。

Unicode true
SetCompressor /SOLID lzma
SetCompressorDictSize 64
CRCCheck on
RequestExecutionLevel user

; 高分屏适配：让安装向导自己按 DPI 渲染，避免 Windows 把整个窗口按位图拉伸而发虚。
; dpiAware 供旧系统使用，dpiAwareness（Win10 1607+）优先，支持跨不同缩放显示器。
ManifestDPIAware true
ManifestDPIAwareness PerMonitorV2
ManifestSupportedOS all

!include "MUI2.nsh"
!include "LogicLib.nsh"

!define PRODUCT_NAME "豆包翻译"
!ifndef PRODUCT_VERSION
  !error "请通过 build-installer.ps1 提供产品版本"
!endif
!ifndef PRODUCT_FILE_VERSION
  !error "请通过 build-installer.ps1 提供文件版本"
!endif
!define PRODUCT_PUBLISHER "com.local.doubaotranslate"
!define APP_EXE "DoubaoTranslate.exe"
!ifndef SOURCE_DIR
  !define SOURCE_DIR "..\dist\Release"
!endif
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\DoubaoTranslate"
!define REG_APP_KEY "Software\com.local.doubaotranslate"

Name "${PRODUCT_NAME}"
OutFile "..\dist\DoubaoTranslate-Setup-${PRODUCT_VERSION}-x64.exe"
InstallDir "$LOCALAPPDATA\Programs\豆包翻译"
InstallDirRegKey HKCU "${REG_APP_KEY}" "InstallDir"
BrandingText "豆包翻译（非官方豆包客户端）"

VIProductVersion "${PRODUCT_FILE_VERSION}"
VIAddVersionKey "ProductName" "${PRODUCT_NAME}"
VIAddVersionKey "ProductVersion" "${PRODUCT_VERSION}"
VIAddVersionKey "FileVersion" "${PRODUCT_VERSION}"
VIAddVersionKey "CompanyName" "${PRODUCT_PUBLISHER}"
VIAddVersionKey "FileDescription" "${PRODUCT_NAME} 安装程序"
VIAddVersionKey "LegalCopyright" "非官方豆包翻译客户端"

!define MUI_ICON "..\Sources\DoubaoTranslate\Assets\app.ico"
!define MUI_UNICON "..\Sources\DoubaoTranslate\Assets\app.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "运行豆包翻译"
!define MUI_FINISHPAGE_LINK "豆包翻译是非官方客户端，仅用于个人本机翻译"
!define MUI_FINISHPAGE_LINK_LOCATION "https://www.doubao.com"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "license.rtf"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "SimpChinese"

; 应用主窗口标题（隐藏到托盘时窗口仍存在，FindWindow 也能找到）。
!define APP_WINDOW_TITLE "${PRODUCT_NAME}"

; 应用正在运行时提示退出；用户选择“重试”会再次检查。
; 静默安装（/S）没有交互，不能弹对话框，否则无人值守安装会卡住。
!macro CHECK_RUNNING_EXE unlabel
  ${IfNot} ${Silent}
    ${unlabel}:
    FindWindow $0 "" "${APP_WINDOW_TITLE}"
    ${If} $0 != 0
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION \
        "检测到豆包翻译正在运行。$\r$\n请先从托盘菜单退出应用，然后点击“重试”。" \
        IDRETRY ${unlabel}
      Abort
    ${EndIf}
  ${EndIf}
!macroend

Function .onInit
  !insertmacro CHECK_RUNNING_EXE check_running_install
FunctionEnd

Function un.onInit
  !insertmacro CHECK_RUNNING_EXE check_running_uninstall
FunctionEnd

Section "豆包翻译（必需）" SecMain
  SectionIn RO
  SetShellVarContext current

  SetOutPath "$INSTDIR"
  ; 发布目录整体打包；调试符号（*.pdb）不随安装包分发。
  File /r /x *.pdb "${SOURCE_DIR}\*.*"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  CreateDirectory "$SMPROGRAMS\豆包翻译"
  CreateShortCut "$SMPROGRAMS\豆包翻译\豆包翻译.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
  CreateShortCut "$SMPROGRAMS\豆包翻译\卸载豆包翻译.lnk" "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "${REG_APP_KEY}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${PRODUCT_NAME}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${PRODUCT_VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "Publisher" "${PRODUCT_PUBLISHER}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE},0"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
SectionEnd

Section "创建桌面快捷方式" SecDesktop
  CreateShortCut "$DESKTOP\豆包翻译.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "豆包翻译主程序、开始菜单快捷方式与卸载程序。"
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "在桌面创建豆包翻译的快捷方式。"
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  SetShellVarContext current

  Delete "$DESKTOP\豆包翻译.lnk"
  RMDir /r "$SMPROGRAMS\豆包翻译"

  DeleteRegKey HKCU "${UNINST_KEY}"
  DeleteRegKey HKCU "${REG_APP_KEY}"

  ; 安装目录整体删除（登录态与设置在 %LOCALAPPDATA%\DoubaoTranslate，保留不动）。
  RMDir /r "$INSTDIR"
SectionEnd
