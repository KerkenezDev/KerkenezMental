using System.Security.Cryptography;
using System.Text;

namespace KerkenezMental.Crypto;

/// <summary>
/// Symmetric AES-256-GCM envelope for encrypting telemetry payloads, Reflection records,
/// and Argon2id-wrapped vault private keys.
///
/// Binary wire format <c>KMS1</c> (33-byte overhead):
///   [0..4]   ASCII "KMS1"
///   [4]      Version byte (0x01)
///   [5..17]  AES-256-GCM nonce (12 bytes)
///   [17..33] AES-256-GCM tag (16 bytes)
///   [33..]   Ciphertext
///
/// AAD = blob[0..17] || UTF8(contextAad)
/// </summary>
public static class VaultEnvelopeCrypto
{
    public const int KeyLength = 32;
    public const int NonceLength = 12;
    public const int TagLength = 16;
    public const int HeaderLength = 17; // 4 magic + 1 ver + 12 nonce
    public const int OverheadLength = HeaderLength + TagLength; // 33 bytes

    private static readonly byte[] Magic = "KMS1"u8.ToArray();
    private const byte WireVersion = 0x01;
    private static readonly byte[] VdkInfo = Encoding.ASCII.GetBytes("KerkenezMental-VaultDataKey-v1");

    public static SecretBytes DeriveVaultDataKey(ReadOnlySpan<byte> vaultPrivateKey32, ReadOnlySpan<byte> vaultPublicKey32)
    {
        if (vaultPrivateKey32.Length != KeyLength)
            throw new ArgumentException($"Private key must be {KeyLength} bytes.", nameof(vaultPrivateKey32));
        if (vaultPublicKey32.Length != KeyLength)
            throw new ArgumentException($"Public key must be {KeyLength} bytes.", nameof(vaultPublicKey32));

        byte[] vdk = new byte[KeyLength];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, vaultPrivateKey32, vdk, vaultPublicKey32, VdkInfo);
        return new SecretBytes(vdk);
    }

    public static byte[] Encrypt(ReadOnlySpan<byte> key32, ReadOnlySpan<byte> plaintext, string contextAad)
    {
        if (key32.Length != KeyLength)
            throw new ArgumentException($"Key must be {KeyLength} bytes.", nameof(key32));

        byte[] blob = new byte[OverheadLength + plaintext.Length];
        Magic.CopyTo(blob, 0);
        blob[4] = WireVersion;
        RandomNumberGenerator.Fill(blob.AsSpan(5, NonceLength));

        byte[] aad = BuildAad(blob.AsSpan(0, HeaderLength), contextAad);
        using var aes = new AesGcm(key32, TagLength);
        aes.Encrypt(
            nonce: blob.AsSpan(5, NonceLength),
            plaintext: plaintext,
            ciphertext: blob.AsSpan(OverheadLength, plaintext.Length),
            tag: blob.AsSpan(HeaderLength, TagLength),
            associatedData: aad);

        return blob;
    }

    public static SecretBytes Decrypt(ReadOnlySpan<byte> key32, ReadOnlySpan<byte> blob, string contextAad)
    {
        if (key32.Length != KeyLength)
            throw new ArgumentException($"Key must be {KeyLength} bytes.", nameof(key32));

        if (blob.Length < OverheadLength)
            throw new CryptographicException("Encrypted envelope is truncated.");

        if (!blob[..4].SequenceEqual(Magic))
            throw new CryptographicException("Invalid envelope magic header.");

        if (blob[4] != WireVersion)
            throw new CryptographicException($"Unsupported envelope wire version: {blob[4]}.");

        ReadOnlySpan<byte> nonce = blob.Slice(5, NonceLength);
        ReadOnlySpan<byte> tag = blob.Slice(HeaderLength, TagLength);
        ReadOnlySpan<byte> ciphertext = blob[OverheadLength..];
        byte[] aad = BuildAad(blob[..HeaderLength], contextAad);

        byte[] plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key32, TagLength);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
            return new SecretBytes(plaintext);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    private static byte[] BuildAad(ReadOnlySpan<byte> header, string contextAad)
    {
        byte[] contextBytes = Encoding.UTF8.GetBytes(contextAad ?? string.Empty);
        byte[] aad = new byte[header.Length + contextBytes.Length];
        header.CopyTo(aad);
        contextBytes.CopyTo(aad.AsSpan(header.Length));
        return aad;
    }
}
