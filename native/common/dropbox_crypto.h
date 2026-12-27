#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <bcrypt.h>

#include <cstddef>
#include <cstdint>
#include <cstring>
#include <vector>

#include "x25519.h"

namespace kmental::crypto {

/// Lazy-loads bcrypt.dll strictly when Drop-Box sealing is invoked (--overlay mode)
/// so --daemon mode never maps bcrypt.dll into memory.
struct BcryptApi {
    using fn_GenRandom = NTSTATUS(WINAPI*)(BCRYPT_ALG_HANDLE, PUCHAR, ULONG, ULONG);
    using fn_OpenAlg = NTSTATUS(WINAPI*)(BCRYPT_ALG_HANDLE*, LPCWSTR, LPCWSTR, ULONG);
    using fn_CloseAlg = NTSTATUS(WINAPI*)(BCRYPT_ALG_HANDLE, ULONG);
    using fn_SetProp = NTSTATUS(WINAPI*)(BCRYPT_HANDLE, LPCWSTR, PUCHAR, ULONG, ULONG);
    using fn_CreateHash = NTSTATUS(WINAPI*)(BCRYPT_ALG_HANDLE, BCRYPT_HASH_HANDLE*, PUCHAR, ULONG, PUCHAR, ULONG, ULONG);
    using fn_HashData = NTSTATUS(WINAPI*)(BCRYPT_HASH_HANDLE, PUCHAR, ULONG, ULONG);
    using fn_FinishHash = NTSTATUS(WINAPI*)(BCRYPT_HASH_HANDLE, PUCHAR, ULONG, ULONG);
    using fn_DestroyHash = NTSTATUS(WINAPI*)(BCRYPT_HASH_HANDLE);
    using fn_GenSymKey = NTSTATUS(WINAPI*)(BCRYPT_ALG_HANDLE, BCRYPT_KEY_HANDLE*, PUCHAR, ULONG, PUCHAR, ULONG, ULONG);
    using fn_DestroyKey = NTSTATUS(WINAPI*)(BCRYPT_KEY_HANDLE);
    using fn_Encrypt = NTSTATUS(WINAPI*)(BCRYPT_KEY_HANDLE, PUCHAR, ULONG, VOID*, PUCHAR, ULONG, PUCHAR, ULONG, ULONG*, ULONG);

    HMODULE module = nullptr;
    fn_GenRandom GenRandom = nullptr;
    fn_OpenAlg OpenAlg = nullptr;
    fn_CloseAlg CloseAlg = nullptr;
    fn_SetProp SetProp = nullptr;
    fn_CreateHash CreateHash = nullptr;
    fn_HashData HashData = nullptr;
    fn_FinishHash FinishHash = nullptr;
    fn_DestroyHash DestroyHash = nullptr;
    fn_GenSymKey GenSymKey = nullptr;
    fn_DestroyKey DestroyKey = nullptr;
    fn_Encrypt Encrypt = nullptr;

    static BcryptApi& Instance() {
        static BcryptApi api;
        return api;
    }

    bool EnsureLoaded() {
        if (module) return GenRandom != nullptr;
        module = LoadLibraryW(L"bcrypt.dll");
        if (!module) return false;

        GenRandom = reinterpret_cast<fn_GenRandom>(reinterpret_cast<void*>(GetProcAddress(module, "BCryptGenRandom")));
        OpenAlg = reinterpret_cast<fn_OpenAlg>(reinterpret_cast<void*>(GetProcAddress(module, "BCryptOpenAlgorithmProvider")));
        CloseAlg = reinterpret_cast<fn_CloseAlg>(reinterpret_cast<void*>(GetProcAddress(module, "BCryptCloseAlgorithmProvider")));
        SetProp = reinterpret_cast<fn_SetProp>(reinterpret_cast<void*>(GetProcAddress(module, "BCryptSetProperty")));
        CreateHash = reinterpret_cast<fn_CreateHash>(reinterpret_cast<void*>(GetProcAddress(module, "BCryptCreateHash")));
        HashData = reinterpret_cast<fn_HashData>(reinterpret_cast<void*>(GetProcAddress(module, "BCryptHashData")));
        FinishHash = reinterpret_cast<fn_FinishHash>(reinterpret_cast<void*>(GetProcAddress(module, "BCryptFinishHash")));
        DestroyHash = reinterpret_cast<fn_DestroyHash>(reinterpret_cast<void*>(GetProcAddress(module, "BCryptDestroyHash")));
        GenSymKey = reinterpret_cast<fn_GenSymKey>(reinterpret_cast<void*>(GetProcAddress(module, "BCryptGenerateSymmetricKey")));
        DestroyKey = reinterpret_cast<fn_DestroyKey>(reinterpret_cast<void*>(GetProcAddress(module, "BCryptDestroyKey")));
        Encrypt = reinterpret_cast<fn_Encrypt>(reinterpret_cast<void*>(GetProcAddress(module, "BCryptEncrypt")));

        return GenRandom && OpenAlg && CloseAlg && SetProp && CreateHash &&
               HashData && FinishHash && DestroyHash && GenSymKey && DestroyKey && Encrypt;
    }
};

inline bool BcryptRandomBytes(uint8_t* out, size_t len) {
    auto& api = BcryptApi::Instance();
    if (!api.EnsureLoaded()) return false;
    return api.GenRandom(nullptr, out, static_cast<ULONG>(len), BCRYPT_USE_SYSTEM_PREFERRED_RNG) == 0;
}

inline bool HmacSha256(
    const uint8_t* key, size_t keyLen,
    const uint8_t* data, size_t dataLen,
    uint8_t outDigest[32]) {
    auto& api = BcryptApi::Instance();
    if (!api.EnsureLoaded()) return false;

    BCRYPT_ALG_HANDLE hAlg = nullptr;
    BCRYPT_HASH_HANDLE hHash = nullptr;
    bool ok = false;

    if (api.OpenAlg(&hAlg, BCRYPT_SHA256_ALGORITHM, nullptr, BCRYPT_ALG_HANDLE_HMAC_FLAG) != 0)
        return false;

    if (api.CreateHash(hAlg, &hHash, nullptr, 0,
                       const_cast<PUCHAR>(key), static_cast<ULONG>(keyLen), 0) == 0) {
        if (api.HashData(hHash, const_cast<PUCHAR>(data), static_cast<ULONG>(dataLen), 0) == 0 &&
            api.FinishHash(hHash, outDigest, 32, 0) == 0) {
            ok = true;
        }
        api.DestroyHash(hHash);
    }

    api.CloseAlg(hAlg, 0);
    return ok;
}

inline bool HkdfSha256OneBlock(
    const uint8_t* ikm, size_t ikmLen,
    const uint8_t* salt, size_t saltLen,
    const uint8_t* info, size_t infoLen,
    uint8_t outOkm[32]) {
    uint8_t prk[32] = {};
    if (!HmacSha256(salt, saltLen, ikm, ikmLen, prk))
        return false;

    std::vector<uint8_t> expandInput;
    expandInput.reserve(infoLen + 1);
    expandInput.insert(expandInput.end(), info, info + infoLen);
    expandInput.push_back(0x01);

    bool ok = HmacSha256(prk, sizeof(prk), expandInput.data(), expandInput.size(), outOkm);
    SecureZeroMemory(prk, sizeof(prk));
    SecureZeroMemory(expandInput.data(), expandInput.size());
    return ok;
}

inline bool Aes256GcmEncrypt(
    const uint8_t key[32],
    const uint8_t nonce[12],
    const uint8_t* aad, size_t aadLen,
    const uint8_t* plaintext, size_t plaintextLen,
    uint8_t* outCiphertext,
    uint8_t outTag[16]) {
    auto& api = BcryptApi::Instance();
    if (!api.EnsureLoaded()) return false;

    BCRYPT_ALG_HANDLE hAlg = nullptr;
    BCRYPT_KEY_HANDLE hKey = nullptr;
    bool ok = false;

    if (api.OpenAlg(&hAlg, BCRYPT_AES_ALGORITHM, nullptr, 0) != 0)
        return false;

    if (api.SetProp(
            hAlg,
            BCRYPT_CHAINING_MODE,
            reinterpret_cast<PUCHAR>(const_cast<wchar_t*>(BCRYPT_CHAIN_MODE_GCM)),
            static_cast<ULONG>(sizeof(BCRYPT_CHAIN_MODE_GCM)),
            0) == 0) {
        if (api.GenSymKey(
                hAlg, &hKey, nullptr, 0,
                const_cast<PUCHAR>(key), 32, 0) == 0) {
            BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO authInfo;
            BCRYPT_INIT_AUTH_MODE_INFO(authInfo);
            authInfo.pbNonce = const_cast<PUCHAR>(nonce);
            authInfo.cbNonce = 12;
            authInfo.pbAuthData = aadLen > 0 ? const_cast<PUCHAR>(aad) : nullptr;
            authInfo.cbAuthData = static_cast<ULONG>(aadLen);
            authInfo.pbTag = outTag;
            authInfo.cbTag = 16;

            ULONG bytesDone = 0;
            uint8_t dummy = 0;
            PUCHAR ptPtr = plaintextLen > 0 ? const_cast<PUCHAR>(plaintext) : &dummy;
            PUCHAR ctPtr = plaintextLen > 0 ? outCiphertext : &dummy;

            NTSTATUS status = api.Encrypt(
                hKey,
                ptPtr, static_cast<ULONG>(plaintextLen),
                &authInfo,
                nullptr, 0,
                ctPtr, static_cast<ULONG>(plaintextLen),
                &bytesDone,
                0);
            ok = (status == 0 && bytesDone == static_cast<ULONG>(plaintextLen));
            api.DestroyKey(hKey);
        }
    }

    api.CloseAlg(hAlg, 0);
    return ok;
}

/// Seals UTF-8 plaintext into the exact KMD1 wire format matching KerkenezMental.Crypto.DropBoxCrypto:
///   [0..4]   "KMD1"
///   [4]      0x01
///   [5]      0x00
///   [6..38]  Ephemeral X25519 public key (32 bytes)
///   [38..50] AES-256-GCM nonce (12 bytes)
///   [50..66] AES-256-GCM tag (16 bytes)
///   [66..]   Ciphertext
inline bool DropBoxSealKmd1(
    const uint8_t vaultPub[32],
    const uint8_t* plaintext,
    size_t plaintextLen,
    std::vector<uint8_t>& outBlob) {
    static constexpr uint8_t kMagic[4] = {'K', 'M', 'D', '1'};
    static constexpr uint8_t kVersion = 0x01;
    static constexpr uint8_t kFlags = 0x00;
    static constexpr size_t kHeaderLen = 50;
    static constexpr size_t kOverheadLen = 66;
    static constexpr const char kInfo[] = "KerkenezMental-DropBox-v1";

    uint8_t ephPriv[32] = {};
    uint8_t ephPub[32] = {};
    uint8_t ikm[32] = {};
    uint8_t salt[64] = {};
    uint8_t cek[32] = {};
    uint8_t nonce[12] = {};
    bool ok = false;

    if (!BcryptRandomBytes(ephPriv, sizeof(ephPriv)))
        goto cleanup;

    x25519_scalarmult_base(ephPub, ephPriv);
    x25519_scalarmult(ikm, ephPriv, vaultPub);
    if (x25519_is_all_zero(ikm))
        goto cleanup;

    std::memcpy(salt, ephPub, 32);
    std::memcpy(salt + 32, vaultPub, 32);

    if (!HkdfSha256OneBlock(
            ikm, sizeof(ikm),
            salt, sizeof(salt),
            reinterpret_cast<const uint8_t*>(kInfo), sizeof(kInfo) - 1,
            cek)) {
        goto cleanup;
    }

    if (!BcryptRandomBytes(nonce, sizeof(nonce)))
        goto cleanup;

    outBlob.assign(kOverheadLen + plaintextLen, 0);
    std::memcpy(outBlob.data(), kMagic, 4);
    outBlob[4] = kVersion;
    outBlob[5] = kFlags;
    std::memcpy(outBlob.data() + 6, ephPub, 32);
    std::memcpy(outBlob.data() + 38, nonce, 12);

    ok = Aes256GcmEncrypt(
        cek,
        nonce,
        outBlob.data(), kHeaderLen,
        plaintext, plaintextLen,
        outBlob.data() + kOverheadLen,
        outBlob.data() + kHeaderLen);

    if (!ok) {
        SecureZeroMemory(outBlob.data(), outBlob.size());
        outBlob.clear();
    }

cleanup:
    SecureZeroMemory(ephPriv, sizeof(ephPriv));
    SecureZeroMemory(ikm, sizeof(ikm));
    SecureZeroMemory(salt, sizeof(salt));
    SecureZeroMemory(cek, sizeof(cek));
    SecureZeroMemory(nonce, sizeof(nonce));
    return ok;
}

} // namespace kmental::crypto
