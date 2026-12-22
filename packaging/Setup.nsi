; Installeur Windows — Suno Exporter (construit avec makensis sous Linux)
!include "MUI2.nsh"

!define APP_VERSION "1.3.8"
Name "Suno Exporter"
OutFile "SunoExporter-${APP_VERSION}-win64-setup.exe"
InstallDir "$PROGRAMFILES64\Suno Exporter"
InstallDirRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\SunoExporter" "InstallLocation"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
Unicode true

!define MUI_ABORTWARNING
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\SunoExporter.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Lancer Suno Exporter"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "French"

!ifndef PUBLISH
  !define PUBLISH "publish/win-x64"
!endif

Section "Suno Exporter" SecMain
  SectionIn RO
  SetOutPath "$INSTDIR"
  File /r "${PUBLISH}/*.*"
  CreateDirectory "$SMPROGRAMS\Suno Exporter"
  CreateShortCut "$SMPROGRAMS\Suno Exporter\Suno Exporter.lnk" "$INSTDIR\SunoExporter.exe"
  CreateShortCut "$SMPROGRAMS\Suno Exporter\Désinstaller.lnk" "$INSTDIR\uninstall.exe"
  CreateShortCut "$DESKTOP\Suno Exporter.lnk" "$INSTDIR\SunoExporter.exe"
  WriteUninstaller "$INSTDIR\uninstall.exe"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\SunoExporter" "DisplayName" "Suno Exporter"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\SunoExporter" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\SunoExporter" "Publisher" "Hervé Del Aguila"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\SunoExporter" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\SunoExporter" "UninstallString" "$INSTDIR\uninstall.exe"
SectionEnd

Section "Uninstall"
  RMDir /r "$INSTDIR"
  Delete "$SMPROGRAMS\Suno Exporter\Suno Exporter.lnk"
  Delete "$SMPROGRAMS\Suno Exporter\Désinstaller.lnk"
  RMDir "$SMPROGRAMS\Suno Exporter"
  Delete "$DESKTOP\Suno Exporter.lnk"
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\SunoExporter"
SectionEnd
