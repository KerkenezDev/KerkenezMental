# Macros & AutoHotkey v2 Integration

KerkenezMental ships a **single unified standalone executable (`KerkenezMental.exe`)** that lazy-loads each mode on demand (while the `.NET 10` WPF UI lives in `app\KerkenezMental.App.exe`):

| Invocation | What Loads | Idle Memory | Purpose |
| :--- | :--- | :--- | :--- |
| `KerkenezMental.exe` (normal click / shortcut) | Starts daemon if enabled & not running, then launches `app\KerkenezMental.App.exe` | N/A | Opens the main UI (works whether daemon is ON or OFF) |
| `KerkenezMental.exe --daemon` | Win32 message loop + optional tray icon ONLY (zero Direct2D/BCrypt/SQLite/`.NET`) | `<= 2 MB` Private Bytes | Optional background global hotkey listener |
| `KerkenezMental.exe --overlay` | Lazy-loads Direct2D / DirectWrite / DWM / BCrypt / SQLite | `0 MB` (exits after submit/`Esc`) | One-shot bottom-edge capture box (`< 150 ms` cold spawn) |
| Macro / AHK mode (daemon OFF) | External launcher calls `--overlay` | **`0 MB` resident** | Bind any macro tool directly to `KerkenezMental.exe --overlay` |

Both `--daemon` and `--overlay` hold **zero private keys** and **never launch `llama-server.exe`**. They seal entries using only the static `X25519` public key (`vault.pub`) and write directly to `vault.db` (even while OpSec mode is locked).

## AutoHotkey v2 (0 MB Idle Mode)

1. Open **KerkenezMental -> Settings -> Quick Capture** and toggle **Enable built-in native hotkey daemon** to **OFF**.
2. Drop [`scripts/KerkenezMental.ahk`](../scripts/KerkenezMental.ahk) into your Startup folder (or paste this line into your existing AHK v2 script):

```ahk
^!m:: Run('"C:\Path\To\KerkenezMental\KerkenezMental.exe" --overlay')
```

## Documented CLI Surface

```powershell
# Normal launch (starts daemon if active in config & not running, always opens UI)
KerkenezMental.exe

# Quick-capture overlay directly (fastest, zero .NET startup overhead)
KerkenezMental.exe --overlay
KerkenezMental.exe --overlay --data-dir "C:\Custom\MentalData"

# Background hotkey daemon controls
KerkenezMental.exe --daemon [--hotkey "Ctrl+Alt+M"] [--tray | --no-tray]
KerkenezMental.exe --daemon-stop

# JSON status probe (forwarded to app\KerkenezMental.App.exe)
KerkenezMental.exe --status --json
```

## Stream Deck, PowerToys & Other Macro Engines

Point any "Open / Launch Program" action at `KerkenezMental.exe` with argument `--overlay`. If the overlay is already open, invoking it again focuses or dismisses it cleanly.
