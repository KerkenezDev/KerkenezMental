#Requires AutoHotkey v2.0
; KerkenezMental Quick-Capture (Drop-In AutoHotkey v2 Script)
; Tip: Disable the built-in hotkey daemon in KerkenezMental Settings for 0 MB idle RAM.
; Default hotkey: Ctrl+Alt+M (standard keyboard shortcut; customize freely).

^!m:: {
    if (existing := WinExist("ahk_class KerkenezMentalOverlayClass")) {
        if WinActive("ahk_id " existing) {
            WinClose("ahk_id " existing)
        } else {
            WinActivate("ahk_id " existing)
        }
        return
    }

    host := A_ScriptDir "\..\KerkenezMental.exe"
    if FileExist(host) {
        Run('"' host '" --overlay', , , &pid)
        deadline := A_TickCount + 2000
        while (A_TickCount < deadline) {
            if (hwnd := WinExist("ahk_class KerkenezMentalOverlayClass ahk_pid " pid)) {
                WinActivate("ahk_id " hwnd)
                return
            }
            if !ProcessExist(pid)
                return
            Sleep(15)
        }
        return
    }
    MsgBox("KerkenezMental.exe not found next to scripts folder.", "Kerkenez Mental", "Icon!")
}
