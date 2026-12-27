#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>

#include <cstdint>
#include <cstdio>
#include <cwctype>
#include <fstream>
#include <string>
#include <vector>

#include "dropbox_crypto.h"
#include "mental_config_reader.h"

namespace kmental::storage {

struct sqlite3;
struct sqlite3_stmt;

class SqliteApi {
public:
    using fn_open_v2 = int (*)(const char*, sqlite3**, int, const char*);
    using fn_close_v2 = int (*)(sqlite3*);
    using fn_exec = int (*)(sqlite3*, const char*, int (*)(void*, int, char**, char**), void*, char**);
    using fn_free = void (*)(void*);
    using fn_prepare_v2 = int (*)(sqlite3*, const char*, int, sqlite3_stmt**, const char**);
    using fn_finalize = int (*)(sqlite3_stmt*);
    using fn_step = int (*)(sqlite3_stmt*);
    using fn_bind_text = int (*)(sqlite3_stmt*, int, const char*, int, void (*)(void*));
    using fn_bind_blob = int (*)(sqlite3_stmt*, int, const void*, int, void (*)(void*));
    using fn_bind_int = int (*)(sqlite3_stmt*, int, int);
    using fn_column_blob = const void* (*)(sqlite3_stmt*, int);
    using fn_column_bytes = int (*)(sqlite3_stmt*, int);

    static constexpr int SQLITE_OK_CODE = 0;
    static constexpr int SQLITE_ROW_CODE = 100;
    static constexpr int SQLITE_DONE_CODE = 101;
    static constexpr int SQLITE_OPEN_READWRITE_CODE = 0x00000002;
    static constexpr int SQLITE_OPEN_READONLY_CODE = 0x00000001;

    HMODULE module = nullptr;
    fn_open_v2 open_v2 = nullptr;
    fn_close_v2 close_v2 = nullptr;
    fn_exec exec = nullptr;
    fn_free free_mem = nullptr;
    fn_prepare_v2 prepare_v2 = nullptr;
    fn_finalize finalize = nullptr;
    fn_step step = nullptr;
    fn_bind_text bind_text = nullptr;
    fn_bind_blob bind_blob = nullptr;
    fn_bind_int bind_int = nullptr;
    fn_column_blob column_blob = nullptr;
    fn_column_bytes column_bytes = nullptr;

    ~SqliteApi() {
        if (module) FreeLibrary(module);
    }

    bool Load() {
        std::wstring exeDir = config::GetExecutableDirectory();
        std::wstring bundled = config::JoinPath(exeDir, L"e_sqlite3.dll");
        module = LoadLibraryW(bundled.c_str());
        if (!module) {
            module = LoadLibraryW(L"winsqlite3.dll");
        }
        if (!module) return false;

        open_v2 = reinterpret_cast<fn_open_v2>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_open_v2")));
        close_v2 = reinterpret_cast<fn_close_v2>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_close_v2")));
        exec = reinterpret_cast<fn_exec>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_exec")));
        free_mem = reinterpret_cast<fn_free>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_free")));
        prepare_v2 = reinterpret_cast<fn_prepare_v2>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_prepare_v2")));
        finalize = reinterpret_cast<fn_finalize>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_finalize")));
        step = reinterpret_cast<fn_step>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_step")));
        bind_text = reinterpret_cast<fn_bind_text>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_bind_text")));
        bind_blob = reinterpret_cast<fn_bind_blob>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_bind_blob")));
        bind_int = reinterpret_cast<fn_bind_int>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_bind_int")));
        column_blob = reinterpret_cast<fn_column_blob>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_column_blob")));
        column_bytes = reinterpret_cast<fn_column_bytes>(reinterpret_cast<void*>(GetProcAddress(module, "sqlite3_column_bytes")));

        return open_v2 && close_v2 && exec && free_mem && prepare_v2 &&
               finalize && step && bind_text && bind_blob && bind_int &&
               column_blob && column_bytes;
    }
};

inline std::string FormatCurrentUtcIso8601() {
    FILETIME ft = {};
    GetSystemTimePreciseAsFileTime(&ft);
    ULARGE_INTEGER uli = {};
    uli.LowPart = ft.dwLowDateTime;
    uli.HighPart = ft.dwHighDateTime;

    uint64_t ticks100ns = uli.QuadPart;
    uint64_t frac = ticks100ns % 10000000ULL;

    SYSTEMTIME st = {};
    FileTimeToSystemTime(&ft, &st);

    char buf[40] = {};
    std::snprintf(
        buf, sizeof(buf),
        "%04u-%02u-%02uT%02u:%02u:%02u.%07lluZ",
        st.wYear, st.wMonth, st.wDay,
        st.wHour, st.wMinute, st.wSecond,
        static_cast<unsigned long long>(frac));
    return std::string(buf);
}

inline std::string GenerateHexId32() {
    uint8_t bytes[16] = {};
    crypto::BcryptRandomBytes(bytes, sizeof(bytes));
    static constexpr char kHex[] = "0123456789abcdef";
    std::string out(32, '0');
    for (size_t i = 0; i < 16; ++i) {
        out[i * 2] = kHex[(bytes[i] >> 4) & 0x0F];
        out[i * 2 + 1] = kHex[bytes[i] & 0x0F];
    }
    return out;
}

inline void CountWordsAndChars(const std::wstring& wideText, int& outWords, int& outChars) {
    outChars = static_cast<int>(wideText.size());
    outWords = 0;
    bool inWord = false;
    for (wchar_t ch : wideText) {
        bool ws = std::iswspace(ch) != 0;
        if (!ws && !inWord) {
            ++outWords;
            inWord = true;
        } else if (ws) {
            inWord = false;
        }
    }
}

inline bool ReadPublicKey(const std::wstring& dataDir, SqliteApi& api, sqlite3* db, uint8_t outPub[32]) {
    std::wstring pubPath = config::JoinPath(dataDir, L"vault.pub");
    std::ifstream ifs(pubPath.c_str(), std::ios::binary);
    if (ifs.is_open()) {
        ifs.read(reinterpret_cast<char*>(outPub), 32);
        if (ifs.gcount() == 32) return true;
    }

    // Fallback: query vault_keys.public_key (public key only; never reads wrapped_private_key).
    sqlite3_stmt* stmt = nullptr;
    const char* sql = "SELECT public_key FROM vault_keys WHERE id = 1;";
    if (api.prepare_v2(db, sql, -1, &stmt, nullptr) != SqliteApi::SQLITE_OK_CODE)
        return false;

    bool ok = false;
    if (api.step(stmt) == SqliteApi::SQLITE_ROW_CODE) {
        int len = api.column_bytes(stmt, 0);
        const void* ptr = api.column_blob(stmt, 0);
        if (len == 32 && ptr != nullptr) {
            std::memcpy(outPub, ptr, 32);
            ok = true;
        }
    }
    api.finalize(stmt);
    return ok;
}

/// Write-only Drop-Box append into vault.db using ONLY the static X25519 public key.
/// Never touches the private key or spawns llama-server.exe.
inline bool AppendSealedEntryToVault(
    const std::wstring& dataDir,
    const std::string& utf8Plaintext,
    int captureDurationMs,
    std::string& outEntryId,
    std::string& outError) {
    SqliteApi api;
    if (!api.Load()) {
        outError = "Failed to load e_sqlite3.dll or winsqlite3.dll.";
        return false;
    }

    std::wstring dbPathW = config::JoinPath(dataDir, L"vault.db");
    std::string dbPathUtf8 = config::WideToUtf8(dbPathW.data(), dbPathW.size());

    sqlite3* db = nullptr;
    if (api.open_v2(dbPathUtf8.c_str(), &db, SqliteApi::SQLITE_OPEN_READWRITE_CODE, nullptr) != SqliteApi::SQLITE_OK_CODE || !db) {
        if (db) api.close_v2(db);
        outError = "Failed to open vault.db.";
        return false;
    }

    bool ok = false;
    std::vector<uint8_t> sealedBlob;
    char* errMsg = nullptr;

    if (api.exec(db,
                 "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA secure_delete = ON; PRAGMA busy_timeout = 5000;",
                 nullptr, nullptr, &errMsg) != SqliteApi::SQLITE_OK_CODE) {
        outError = errMsg ? errMsg : "Failed to apply SQLite PRAGMAs.";
        if (errMsg) api.free_mem(errMsg);
        api.close_v2(db);
        return false;
    }

    uint8_t pubKey[32] = {};
    if (!ReadPublicKey(dataDir, api, db, pubKey)) {
        outError = "Vault public key not found (vault.pub or vault_keys).";
        api.close_v2(db);
        return false;
    }

    if (!crypto::DropBoxSealKmd1(
            pubKey,
            reinterpret_cast<const uint8_t*>(utf8Plaintext.data()),
            utf8Plaintext.size(),
            sealedBlob)) {
        outError = "Drop-Box KMD1 encryption failed.";
        api.close_v2(db);
        return false;
    }

    std::wstring wideForCount = config::Utf8ToWide(utf8Plaintext.data(), utf8Plaintext.size());
    int wordCount = 0;
    int charCount = 0;
    CountWordsAndChars(wideForCount, wordCount, charCount);
    if (!wideForCount.empty()) {
        SecureZeroMemory(wideForCount.data(), wideForCount.size() * sizeof(wchar_t));
    }

    std::string entryId = GenerateHexId32();
    std::string createdUtc = FormatCurrentUtcIso8601();

    sqlite3_stmt* stmt = nullptr;
    const char* insertSql =
        "INSERT INTO raw_entries "
        "(id, created_utc, sealed_blob, word_count, char_count, capture_duration_ms, eval_status, eval_attempts, eval_error, evaluated_utc) "
        "VALUES (?, ?, ?, ?, ?, ?, 'pending', 0, NULL, NULL);";

    if (api.prepare_v2(db, insertSql, -1, &stmt, nullptr) == SqliteApi::SQLITE_OK_CODE) {
        auto staticDtor = reinterpret_cast<void (*)(void*)>(0); // SQLITE_STATIC
        api.bind_text(stmt, 1, entryId.c_str(), static_cast<int>(entryId.size()), staticDtor);
        api.bind_text(stmt, 2, createdUtc.c_str(), static_cast<int>(createdUtc.size()), staticDtor);
        api.bind_blob(stmt, 3, sealedBlob.data(), static_cast<int>(sealedBlob.size()), staticDtor);
        api.bind_int(stmt, 4, wordCount);
        api.bind_int(stmt, 5, charCount);
        api.bind_int(stmt, 6, captureDurationMs < 0 ? 0 : captureDurationMs);

        int stepRes = api.step(stmt);
        if (stepRes == SqliteApi::SQLITE_DONE_CODE) {
            outEntryId = entryId;
            ok = true;
        } else {
            outError = "SQLite INSERT into raw_entries failed.";
        }
        api.finalize(stmt);
    } else {
        outError = "Failed to prepare INSERT statement.";
    }

    if (!sealedBlob.empty()) {
        SecureZeroMemory(sealedBlob.data(), sealedBlob.size());
    }
    api.close_v2(db);
    return ok;
}

} // namespace kmental::storage
