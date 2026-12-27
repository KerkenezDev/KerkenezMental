# Kerkenez Mental Security Model

This document describes the exact cryptographic formats, threat models, and honest runtime boundaries of **KerkenezMental** (`v1.0`).

## 1. Zero Plaintext at Rest (`vault.db`)

SQLite is opened with `PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA secure_delete = ON; PRAGMA foreign_keys = ON;`.

| Table | Sensitive Content | At-Rest Protection |
| :--- | :--- | :--- |
| `vault_keys` | Static `X25519` private key | Wrapped with Standard KEK (`DPAPI CurrentUser`, entropy-bound to `public_key`) or OpSec KEK (`Argon2id` + `KMS1`) |
| `raw_entries` | Raw journal prose + optional person link | `sealed_blob` sealed write-only with `KMD1` (ephemeral `X25519` + static public key + `HKDF-SHA256` + `AES-256-GCM`); optional `encrypted_meta` encrypted with `KMS1` under derived `VDK` (AAD `rawmeta:<entry_id>`); both set to `NULL` when Auto-Shredded |
| `people` | Display name, optional group, dedup UID, private notes | Encrypted inside `encrypted_profile` (`KMS1` under derived `VDK`, AAD `person:<handle>`); `handle` (`@P01`, `@P02`, …) is monotonic via `INTEGER PRIMARY KEY AUTOINCREMENT` and never reused; soft-delete sets `deleted_utc`, `include_in_reflection = 0`, and `encrypted_profile = NULL` (`PRAGMA secure_delete = ON`) |
| `evaluations` | Coded `mental-eval.v1` line + entry metadata + optional `person_handle` | Encrypted inside `encrypted_payload` (`KMS1` under derived `VDK`, AAD `eval:<entry_id>`) — **no plaintext `coded_line` column** |
| `reflections` | Markdown body, takeaway, continuity summary, bundle, follow-up thread, optional `scope_person_handle` | Encrypted inside `encrypted_payload` (`KMS1` under derived `VDK`, AAD `refl:<reflection_id>`) — only non-sensitive dates/source/provider label/`scope` (`global` or `person`) remain unencrypted for listing |

## 2. Wire Formats

### `KMD1` — Write-Only Drop-Box Sealing (66-byte overhead)
Implemented identically in C# ([`DropBoxCrypto.cs`](../src/KerkenezMental.Crypto/DropBoxCrypto.cs)) and native C++17 ([`dropbox_crypto.h`](../native/common/dropbox_crypto.h)):

```text
[0..4]   ASCII "KMD1"
[4]      Version (0x01)
[5]      Flags   (0x00)
[6..38]  Ephemeral X25519 public key (32 bytes, RFC 7748)
[38..50] AES-256-GCM nonce (12 bytes)
[50..66] AES-256-GCM authentication tag (16 bytes)
[66..]   Ciphertext

ikm  = X25519(ephemeral_priv, vault_pub)   # all-zero shared secret rejected
salt = ephemeral_pub || vault_pub          # 64 bytes
info = "KerkenezMental-DropBox-v1"
cek  = HKDF-SHA256(ikm, 32, salt, info)
AAD  = blob[0..50]
```

### `KMS1` — Vault Data Key (`VDK`) Envelope (33-byte overhead)
```text
VDK = HKDF-SHA256(ikm=vault_priv, salt=vault_pub, info="KerkenezMental-VaultDataKey-v1", len=32)

[0..4]   ASCII "KMS1"
[4]      Version (0x01)
[5..17]  AES-256-GCM nonce (12 bytes)
[17..33] AES-256-GCM tag (16 bytes)
[33..]   Ciphertext
AAD = blob[0..17] || UTF8(contextAad)
```

## 3. KEK-Wrapped Static Keypair & Dual Threat Models

One random static `X25519` keypair is generated once at vault creation (`vault.pub` holds only the 32-byte public key). Switching between **Standard** and **OpSec** mode or rotating the OpSec passphrase only **re-wraps** the private key — stored entries are never re-encrypted and the public key never changes.

- **Standard Mode (`dpapi`):**
  - Protects against offline disk theft and casual snooping.
  - Private key is wrapped with Windows `DPAPI` (`DataProtectionScope.CurrentUser`).
  - Opening `Settings -> Sensitive -> Raw Inputs` requires fresh interactive presence verification via `UserConsentVerifier` (Windows Hello / PIN). *(Note: `KeyCredentialManager` is an asymmetric signing API rather than a symmetric key wrapper, so Standard Mode honestly does **not** defend against determined same-user malware.)*
- **OpSec Mode (`argon2id`):**
  - Defends against same-user processes and offline extraction while locked.
  - Private key is wrapped strictly with an `Argon2id` passphrase-derived KEK (`64 MiB` memory, `3` iterations, `4` parallelism, random 16-byte salt, v1.3) and **never** stored in DPAPI or Windows credentials.
  - Quick capture remains completely passwordless via `vault.pub`; neither `KerkenezMental.exe --daemon` nor `KerkenezMental.exe --overlay` can decrypt entries they just wrote.

## 4. Localhost Evaluation Engine Isolation

- `KerkenezMental.exe --daemon` and `KerkenezMental.exe --overlay` **never** spawn `llama-server.exe`.
- Every `llama-server.exe` launch on `127.0.0.1:18788` generates a fresh cryptographically random **256-bit `--api-key`** passed via `Authorization: Bearer` (unauthenticated local requests receive `401 Unauthorized`).
- Launched with `-lv 0` and bound to a Windows Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) so parent crash/exit terminates the child immediately.
- Automatically shuts down after the `60 s` warm keep-alive timer expires.
- One-click installation runs strictly in native C# (`HttpClient` + `SHA256SUMS.txt` verification + safe `ZipFile` extraction) with zero PowerShell/cmd downloaders.

## 5. Honest RAM-Zeroing Boundaries

- **Native quick-capture (`KerkenezMental.exe --overlay`):** Uses `SecureZeroMemory` on ephemeral keys, HKDF intermediates, UTF-16/UTF-8 input buffers, and sealed blobs, plus clears the Win32 `EDIT` control with zeros and sends `EM_EMPTYUNDOBUFFER` on submit/`Esc`.
- **Managed `.NET 10` pipeline:** Wraps keys and unsealed entry bytes in `SecretBytes` (`CryptographicOperations.ZeroMemory` on dispose) and zeroes HTTP request/response byte arrays and temporary `char[]` buffers. The WPF writing `TextBox` sets `IsUndoEnabled="False"` and clears immediately on submit.
- **Limitation:** Standard `.NET` / WPF UI controls (`TextBox.Text`, `PasswordBox`, JSON parsing strings) still create immutable managed `string` objects whose lifetime is governed by the GC. This design guarantees **zero plaintext on disk** and minimizes in-memory retention, rather than claiming impossible managed-heap erasure.

## 6. Optional Auto-Shred (Crypto-Shredding)

When **Auto-Shred raw text after Evaluation** is enabled, committing an entry's encrypted `evaluations` row also sets `raw_entries.sealed_blob = NULL` and `eval_status = 'shredded'` inside the same SQLite transaction with `PRAGMA secure_delete = ON`. Residual SSD blocks hold only unrecoverable `AES-256-GCM` ciphertext noise.
