using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace KerkenezMental.Crypto;

public sealed record Argon2Params(
    [property: JsonPropertyName("memory_kib")] int MemoryKiB = 65536,
    [property: JsonPropertyName("iterations")] int Iterations = 3,
    [property: JsonPropertyName("parallelism")] int Parallelism = 4,
    [property: JsonPropertyName("salt_length")] int SaltLength = 16)
{
    public static readonly Argon2Params Default = new();
}

public sealed record KdfParamsDocument(
    [property: JsonPropertyName("memory_kib")] int MemoryKiB = 0,
    [property: JsonPropertyName("iterations")] int Iterations = 0,
    [property: JsonPropertyName("parallelism")] int Parallelism = 0,
    [property: JsonPropertyName("salt_b64")] string? SaltBase64 = null);

public sealed record WrappedKeyRecord(
    byte[] PublicKey32,
    byte[] WrappedPrivateKey,
    string KdfKind,
    string KdfParamsJson);

/// <summary>
/// Wraps and unwraps the static X25519 vault private key under either:
/// - Standard Mode ("dpapi"): DPAPI CurrentUser entropy-bound to the public key.
/// - OpSec Mode ("argon2id"): Argon2id passphrase-derived KEK + KMS1 AES-256-GCM envelope.
/// Re-wrapping never modifies the static X25519 keypair or stored entries.
/// </summary>
public static class VaultKeyWrapping
{
    public const string KdfKindDpapi = "dpapi";
    public const string KdfKindArgon2Id = "argon2id";

    public static WrappedKeyRecord WrapStandard(ReadOnlySpan<byte> privateKey32, ReadOnlySpan<byte> publicKey32)
    {
        if (privateKey32.Length != DropBoxCrypto.KeyLength)
            throw new ArgumentException("Private key must be 32 bytes.", nameof(privateKey32));
        if (publicKey32.Length != DropBoxCrypto.KeyLength)
            throw new ArgumentException("Public key must be 32 bytes.", nameof(publicKey32));

        byte[] privCopy = privateKey32.ToArray();
        byte[] pubCopy = publicKey32.ToArray();
        try
        {
            byte[] wrapped = ProtectedData.Protect(privCopy, pubCopy, DataProtectionScope.CurrentUser);
            return new WrappedKeyRecord(pubCopy, wrapped, KdfKindDpapi, "{}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privCopy);
        }
    }

    public static SecretBytes UnwrapStandard(ReadOnlySpan<byte> wrapped, ReadOnlySpan<byte> publicKey32)
    {
        byte[] unprotected = ProtectedData.Unprotect(wrapped.ToArray(), publicKey32.ToArray(), DataProtectionScope.CurrentUser);
        if (unprotected.Length != DropBoxCrypto.KeyLength)
        {
            CryptographicOperations.ZeroMemory(unprotected);
            throw new CryptographicException("Unwrapped private key has invalid length.");
        }

        return new SecretBytes(unprotected);
    }

    public static WrappedKeyRecord WrapOpSec(
        ReadOnlySpan<byte> privateKey32,
        ReadOnlySpan<byte> publicKey32,
        ReadOnlySpan<char> passphrase,
        Argon2Params? argon2 = null)
    {
        if (privateKey32.Length != DropBoxCrypto.KeyLength)
            throw new ArgumentException("Private key must be 32 bytes.", nameof(privateKey32));
        if (publicKey32.Length != DropBoxCrypto.KeyLength)
            throw new ArgumentException("Public key must be 32 bytes.", nameof(publicKey32));
        if (passphrase.IsEmpty)
            throw new ArgumentException("OpSec passphrase cannot be empty.", nameof(passphrase));

        Argon2Params parameters = argon2 ?? Argon2Params.Default;
        byte[] salt = RandomNumberGenerator.GetBytes(parameters.SaltLength);
        using SecretBytes kek = DeriveArgon2IdKek(passphrase, salt, parameters);

        byte[] pubCopy = publicKey32.ToArray();
        string aad = BuildKeyWrapAad(pubCopy);
        byte[] wrapped = VaultEnvelopeCrypto.Encrypt(kek.Span, privateKey32, aad);

        string paramsJson = JsonSerializer.Serialize(new KdfParamsDocument(
            MemoryKiB: parameters.MemoryKiB,
            Iterations: parameters.Iterations,
            Parallelism: parameters.Parallelism,
            SaltBase64: Convert.ToBase64String(salt)));

        return new WrappedKeyRecord(pubCopy, wrapped, KdfKindArgon2Id, paramsJson);
    }

    public static SecretBytes UnwrapOpSec(
        ReadOnlySpan<byte> wrapped,
        ReadOnlySpan<byte> publicKey32,
        ReadOnlySpan<char> passphrase,
        Argon2Params argon2,
        byte[] salt)
    {
        ArgumentNullException.ThrowIfNull(argon2);
        ArgumentNullException.ThrowIfNull(salt);
        if (passphrase.IsEmpty)
            throw new CryptographicException("Passphrase is required to unlock OpSec vault.");

        using SecretBytes kek = DeriveArgon2IdKek(passphrase, salt, argon2);
        string aad = BuildKeyWrapAad(publicKey32);
        SecretBytes privateKey = VaultEnvelopeCrypto.Decrypt(kek.Span, wrapped, aad);
        if (privateKey.Length != DropBoxCrypto.KeyLength)
        {
            privateKey.Dispose();
            throw new CryptographicException("Unwrapped private key has invalid length.");
        }

        return privateKey;
    }

    public static SecretBytes UnwrapOpSec(
        ReadOnlySpan<byte> wrapped,
        ReadOnlySpan<byte> publicKey32,
        ReadOnlySpan<char> passphrase,
        string kdfParamsJson)
    {
        var doc = JsonSerializer.Deserialize<KdfParamsDocument>(kdfParamsJson)
            ?? throw new CryptographicException("Invalid Argon2id KDF parameters.");

        if (doc.MemoryKiB <= 0 || doc.Iterations <= 0 || doc.Parallelism <= 0 || string.IsNullOrWhiteSpace(doc.SaltBase64))
            throw new CryptographicException("Incomplete Argon2id KDF parameters.");

        byte[] salt = Convert.FromBase64String(doc.SaltBase64);
        var argon2 = new Argon2Params(doc.MemoryKiB, doc.Iterations, doc.Parallelism, salt.Length);
        return UnwrapOpSec(wrapped, publicKey32, passphrase, argon2, salt);
    }

    public static WrappedKeyRecord RewrapToOpSec(
        SecretBytes unlockedPrivateKey,
        ReadOnlySpan<byte> publicKey32,
        ReadOnlySpan<char> newPassphrase,
        Argon2Params? argon2 = null)
        => WrapOpSec(unlockedPrivateKey.Span, publicKey32, newPassphrase, argon2);

    public static WrappedKeyRecord RewrapToStandard(
        SecretBytes unlockedPrivateKey,
        ReadOnlySpan<byte> publicKey32)
        => WrapStandard(unlockedPrivateKey.Span, publicKey32);

    public static WrappedKeyRecord RotateOpSecPassphrase(
        SecretBytes unlockedPrivateKey,
        ReadOnlySpan<byte> publicKey32,
        ReadOnlySpan<char> newPassphrase,
        Argon2Params? argon2 = null)
        => WrapOpSec(unlockedPrivateKey.Span, publicKey32, newPassphrase, argon2);

    private static SecretBytes DeriveArgon2IdKek(ReadOnlySpan<char> passphrase, byte[] salt, Argon2Params argon2)
    {
        int byteCount = Encoding.UTF8.GetByteCount(passphrase);
        byte[] passwordBytes = new byte[byteCount];
        byte[] kek = new byte[VaultEnvelopeCrypto.KeyLength];
        try
        {
            Encoding.UTF8.GetBytes(passphrase, passwordBytes);
            var builder = new Argon2Parameters.Builder(Argon2Parameters.Argon2id)
                .WithSalt(salt)
                .WithMemoryAsKB(argon2.MemoryKiB)
                .WithIterations(argon2.Iterations)
                .WithParallelism(argon2.Parallelism)
                .WithVersion(Argon2Parameters.Version13);

            var generator = new Argon2BytesGenerator();
            generator.Init(builder.Build());
            generator.GenerateBytes(passwordBytes, kek, 0, kek.Length);
            return new SecretBytes(kek);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(kek);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    private static string BuildKeyWrapAad(ReadOnlySpan<byte> publicKey32)
        => "keywrap:v1:" + Convert.ToHexString(publicKey32);
}
