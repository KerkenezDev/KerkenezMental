using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace KerkenezMental.Crypto;

/// <summary>
/// Write-only public-key Drop-Box sealing using static X25519 + ephemeral X25519 + HKDF-SHA256 + AES-256-GCM.
///
/// Binary wire format <c>KMD1</c> (66-byte fixed overhead, language-agnostic for native C++ overlay parity):
///   [0..4]   ASCII "KMD1"
///   [4]      Version byte (0x01)
///   [5]      Flags byte (0x00)
///   [6..38]  Ephemeral X25519 public key (32 bytes)
///   [38..50] AES-256-GCM nonce (12 bytes)
///   [50..66] AES-256-GCM tag (16 bytes)
///   [66..]   Ciphertext
///
/// Key derivation:
///   ikm  = X25519(ephemeral_priv, vault_pub) (reject all-zero shared secret)
///   salt = ephemeral_pub || vault_pub (64 bytes)
///   info = "KerkenezMental-DropBox-v1"
///   cek  = HKDF-SHA256(ikm, 32, salt, info)
///   AAD  = blob[0..50]
/// </summary>
public static class DropBoxCrypto
{
    public const int KeyLength = 32;
    public const int NonceLength = 12;
    public const int TagLength = 16;
    public const int HeaderLength = 50; // 4 magic + 1 ver + 1 flags + 32 ephPub + 12 nonce
    public const int OverheadLength = HeaderLength + TagLength; // 66 bytes

    private static readonly byte[] Magic = "KMD1"u8.ToArray();
    private const byte WireVersion = 0x01;
    private const byte WireFlags = 0x00;
    private static readonly byte[] HkdfInfo = Encoding.ASCII.GetBytes("KerkenezMental-DropBox-v1");

    public static (byte[] PublicKey32, SecretBytes PrivateKey32) GenerateKeyPair()
    {
        var random = new SecureRandom();
        var privateParams = new X25519PrivateKeyParameters(random);
        var publicParams = privateParams.GeneratePublicKey();

        byte[] privBytes = privateParams.GetEncoded();
        byte[] pubBytes = publicParams.GetEncoded();
        return (pubBytes, new SecretBytes(privBytes));
    }

    public static byte[] DerivePublicKey(ReadOnlySpan<byte> privateKey32)
    {
        ValidateKeyLength(privateKey32, nameof(privateKey32));
        byte[] privCopy = privateKey32.ToArray();
        try
        {
            var privateParams = new X25519PrivateKeyParameters(privCopy, 0);
            return privateParams.GeneratePublicKey().GetEncoded();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privCopy);
        }
    }

    public static byte[] Seal(ReadOnlySpan<byte> vaultPublicKey32, ReadOnlySpan<byte> plaintextUtf8)
    {
        ValidateKeyLength(vaultPublicKey32, nameof(vaultPublicKey32));

        var random = new SecureRandom();
        var ephemeralPriv = new X25519PrivateKeyParameters(random);
        byte[] ephemeralPrivBytes = ephemeralPriv.GetEncoded();
        byte[] ephemeralPubBytes = ephemeralPriv.GeneratePublicKey().GetEncoded();
        byte[] ikm = new byte[KeyLength];
        byte[] salt = new byte[KeyLength * 2];
        byte[] cek = new byte[KeyLength];

        try
        {
            var vaultPubParams = new X25519PublicKeyParameters(vaultPublicKey32.ToArray(), 0);
            ephemeralPriv.GenerateSecret(vaultPubParams, ikm, 0);
            if (IsAllZero(ikm))
                throw new CryptographicException("Invalid X25519 shared secret.");

            ephemeralPubBytes.CopyTo(salt, 0);
            vaultPublicKey32.CopyTo(salt.AsSpan(KeyLength));
            HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, cek, salt, HkdfInfo);

            byte[] blob = new byte[OverheadLength + plaintextUtf8.Length];
            Magic.CopyTo(blob, 0);
            blob[4] = WireVersion;
            blob[5] = WireFlags;
            ephemeralPubBytes.CopyTo(blob, 6);
            RandomNumberGenerator.Fill(blob.AsSpan(38, NonceLength));

            using var aes = new AesGcm(cek, TagLength);
            aes.Encrypt(
                nonce: blob.AsSpan(38, NonceLength),
                plaintext: plaintextUtf8,
                ciphertext: blob.AsSpan(OverheadLength, plaintextUtf8.Length),
                tag: blob.AsSpan(HeaderLength, TagLength),
                associatedData: blob.AsSpan(0, HeaderLength));

            return blob;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ephemeralPrivBytes);
            CryptographicOperations.ZeroMemory(ikm);
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(cek);
        }
    }

    public static SecretBytes Unseal(
        ReadOnlySpan<byte> vaultPrivateKey32,
        ReadOnlySpan<byte> vaultPublicKey32,
        ReadOnlySpan<byte> sealedBlob)
    {
        ValidateKeyLength(vaultPrivateKey32, nameof(vaultPrivateKey32));
        ValidateKeyLength(vaultPublicKey32, nameof(vaultPublicKey32));

        if (sealedBlob.Length < OverheadLength)
            throw new CryptographicException("Sealed Drop-Box blob is truncated.");

        if (!sealedBlob[..4].SequenceEqual(Magic))
            throw new CryptographicException("Invalid Drop-Box magic header.");

        if (sealedBlob[4] != WireVersion)
            throw new CryptographicException($"Unsupported Drop-Box wire version: {sealedBlob[4]}.");

        if (sealedBlob[5] != WireFlags)
            throw new CryptographicException($"Unsupported Drop-Box flags: {sealedBlob[5]}.");

        ReadOnlySpan<byte> ephemeralPubBytes = sealedBlob.Slice(6, KeyLength);
        ReadOnlySpan<byte> nonce = sealedBlob.Slice(38, NonceLength);
        ReadOnlySpan<byte> tag = sealedBlob.Slice(HeaderLength, TagLength);
        ReadOnlySpan<byte> ciphertext = sealedBlob[OverheadLength..];
        ReadOnlySpan<byte> aad = sealedBlob[..HeaderLength];

        byte[] privCopy = vaultPrivateKey32.ToArray();
        byte[] ikm = new byte[KeyLength];
        byte[] salt = new byte[KeyLength * 2];
        byte[] cek = new byte[KeyLength];
        byte[] plaintext = new byte[ciphertext.Length];

        try
        {
            var vaultPrivParams = new X25519PrivateKeyParameters(privCopy, 0);
            var ephPubParams = new X25519PublicKeyParameters(ephemeralPubBytes.ToArray(), 0);
            vaultPrivParams.GenerateSecret(ephPubParams, ikm, 0);
            if (IsAllZero(ikm))
                throw new CryptographicException("Invalid X25519 shared secret.");

            ephemeralPubBytes.CopyTo(salt.AsSpan(0, KeyLength));
            vaultPublicKey32.CopyTo(salt.AsSpan(KeyLength));
            HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, cek, salt, HkdfInfo);

            using var aes = new AesGcm(cek, TagLength);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
            return new SecretBytes(plaintext);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privCopy);
            CryptographicOperations.ZeroMemory(ikm);
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(cek);
        }
    }

    private static void ValidateKeyLength(ReadOnlySpan<byte> key, string paramName)
    {
        if (key.Length != KeyLength)
            throw new ArgumentException($"X25519 key must be exactly {KeyLength} bytes.", paramName);
    }

    private static bool IsAllZero(ReadOnlySpan<byte> data)
    {
        byte acc = 0;
        for (int i = 0; i < data.Length; i++)
            acc |= data[i];
        return acc == 0;
    }
}
