# Kerkenez Mental

A calm, local-first mental-health journaling app for Windows built around **two strictly separated stages**:

1. **Evaluation (100% Local):** A fine-tuned bilingual (`EN` / `TR` / mixed) `Qwen3-1.7B` (`IQ4_XS`) model (`KerkenezDev/evaluation-engine` `v1.0.0`) runs locally on `127.0.0.1:18788` with GBNF-constrained decoding to turn encrypted journal dumps into compact, zero-PII coded telemetry lines (`mental-eval.v1`). **Raw prose never leaves your SSD.**
2. **Reflection (Symmetric Cloud or Export):** Monthly (or on-demand) pattern synthesis uses **only coded telemetry** — either via any OpenAI-compatible API endpoint inside the app (with anchored follow-up Q&A) or via one-click **Export for external AI** with a first-class **Paste / Import** round-trip into the exact same Reflections archive and continuity timeline.

> **Not medical care:** Kerkenez Mental is a quiet personal reflection tool — not diagnostic, therapeutic, or crisis care.

## Architecture Highlights

| Component | Tech | Budget / Contract |
| :--- | :--- | :--- |
| `KerkenezMental.Core` | `.NET 10` | `mental-eval.v1` schema (13 domains, 11 patterns w/ `WIN` in `P:`), `8,000`-char head+tail windowing, Reflection bundle builder |
| `KerkenezMental.Crypto` | `.NET 10` + BouncyCastle | KEK-wrapped static `X25519` keypair (`dpapi` / `argon2id`), `KMD1` Drop-Box (`X25519` + `HKDF-SHA256` + `AES-256-GCM`), `KMS1` envelope |
| `KerkenezMental.Storage` | SQLite WAL | `secure_delete = ON`, `FULL` sync, encrypted `raw_entries`, `evaluations`, and `reflections` (zero plaintext telemetry or Reflection text on disk) |
| `KerkenezMental.Evaluation` | `.NET 10` | Strict single-dir `IQ4_XS` locator, native C# opt-in installer, ephemeral `--api-key`, Job Object kill-on-close, `60 s` warm keep-alive, poison-pill `failed` isolation |
| `KerkenezMental.exe` | Unified Native Win32 C++17 | Single standalone launcher: `--daemon` (**`<= 2 MB`** Private Bytes, optional tray icon, disableable for **`0 MB`** AHK mode), `--overlay` (lazy-loads Direct2D/BCrypt/SQLite, **`< 150 ms`** cold spawn), normal click starts daemon if enabled and always opens `app\KerkenezMental.App.exe` |
| `app\KerkenezMental.App.exe` | `.NET 10` WPF | Calm 3-zone plum/purple shell, anti-rumination canvas (`IsUndoEnabled="False"`), `EN`/`TR` i18n, gated `Settings -> Sensitive -> Raw Inputs`, `--status --json` |

## Documentation

- [`docs/security-model.md`](docs/security-model.md) — Drop-Box cryptography, `KMD1`/`KMS1` wire specs, Standard vs. OpSec threat models, RAM-zeroing boundaries, and Auto-Shred
- [`docs/macros-and-ahk.md`](docs/macros-and-ahk.md) — AutoHotkey v2 drop-in (`scripts/KerkenezMental.ahk`), `0 MB` idle daemon-free mode, and CLI reference
- [`docs/theme-tokens.md`](docs/theme-tokens.md) — Semantic theme token map and unified Kerkenez Theme Engine migration contract

## Local Development

```powershell
# Build native Win32 daemon & Direct2D overlay (MinGW-w64 or MSVC)
pwsh -File scripts/build-native.ps1

# Build & run all .NET 10 unit + native interop + live-engine tests
dotnet build KerkenezMental.sln -c Release
dotnet test KerkenezMental.sln -c Release --no-build --verbosity normal

# CLI status probe
native\build\bin\KerkenezMental.exe --status --json
```

## License

MIT License — see [`LICENSE`](LICENSE). The optional `KerkenezDev/evaluation-engine` `IQ4_XS` model bundle is licensed separately (code/runtime MIT, model weights Apache 2.0).
