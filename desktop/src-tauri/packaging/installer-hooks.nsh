; Hooks of the Windows installer (tauri.release.conf.json).
;
; DumpMiner joins the "Open with" list of .dmp files without taking them over: Visual Studio or WinDbg stays the default
; program of a person who has one (OpenWithProgids, as Windows asks of programs that do not own a file type).

!define DUMPMINER_PROGID "DumpMiner.Dump"

!macro NSIS_HOOK_POSTINSTALL
  WriteRegStr SHCTX "Software\Classes\${DUMPMINER_PROGID}" "" "Memory dump"
  WriteRegStr SHCTX "Software\Classes\${DUMPMINER_PROGID}" "FriendlyTypeName" "Memory dump"
  WriteRegStr SHCTX "Software\Classes\${DUMPMINER_PROGID}\DefaultIcon" "" "$\"$INSTDIR\${MAINBINARYNAME}.exe$\",0"
  WriteRegStr SHCTX "Software\Classes\${DUMPMINER_PROGID}\shell\open" "" "Open with ${PRODUCTNAME}"
  WriteRegStr SHCTX "Software\Classes\${DUMPMINER_PROGID}\shell\open\command" "" "$\"$INSTDIR\${MAINBINARYNAME}.exe$\" $\"%1$\""
  WriteRegStr SHCTX "Software\Classes\.dmp\OpenWithProgids" "${DUMPMINER_PROGID}" ""
  WriteRegStr SHCTX "Software\Classes\Applications\${MAINBINARYNAME}.exe\SupportedTypes" ".dmp" ""
  System::Call "shell32::SHChangeNotify(i 0x08000000, i 0x1000, p 0, p 0)"

  ; Tauri writes only UninstallString, which opens the uninstall wizard. Package managers such as winget uninstall
  ; without asking with QuietUninstallString when there is one. The uninstaller deletes the whole key.
  WriteRegStr SHCTX "${UNINSTKEY}" "QuietUninstallString" "$\"$INSTDIR\uninstall.exe$\" /S"
!macroend

!macro NSIS_HOOK_POSTUNINSTALL
  DeleteRegValue SHCTX "Software\Classes\.dmp\OpenWithProgids" "${DUMPMINER_PROGID}"
  DeleteRegKey SHCTX "Software\Classes\${DUMPMINER_PROGID}"
  DeleteRegKey SHCTX "Software\Classes\Applications\${MAINBINARYNAME}.exe"
  System::Call "shell32::SHChangeNotify(i 0x08000000, i 0x1000, p 0, p 0)"
!macroend
