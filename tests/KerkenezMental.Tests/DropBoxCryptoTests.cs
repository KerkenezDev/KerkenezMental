using System.Security.Cryptography;
using System.Text;
using KerkenezMental.Crypto;

namespace KerkenezMental.Tests;

public sealed class DropBoxCryptoTests
{
    private static readonly Argon2Params FastArgon2 = new(MemoryKiB: 8192, Iterations: 1, Parallelism: 1, SaltLength: 16);

    [Fact]
    public void SealWithPublicKeyOnly_UnsealsWithPrivateKey()
    {
        var (pub, priv) = DropBoxCrypto.GenerateKeyPair();
        using (priv)
        {
            byte[] plain = Encoding.UTF8.GetBytes("İçini dökme: gece 02:30, çok yorgunum.");
            byte[] sealedBlob = DropBoxCrypto.Seal(pub, plain);

            Assert.Equal("KMD1"u8.ToArray(), sealedBlob[..4]);
            Assert.Equal(DropBoxCrypto.OverheadLength + plain.Length, sealedBlob.Length);

            using SecretBytes unsealed = DropBoxCrypto.Unseal(priv.Span, pub, sealedBlob);
            Assert.Equal(plain, unsealed.Span.ToArray());
        }
    }

    [Fact]
    public void Unseal_RejectsWrongPrivateKeyAndTampering()
    {
        var (pub, priv) = DropBoxCrypto.GenerateKeyPair();
        var (otherPub, otherPriv) = DropBoxCrypto.GenerateKeyPair();
        using (priv)
        using (otherPriv)
        {
            byte[] sealedBlob = DropBoxCrypto.Seal(pub, "Secret entry"u8);

            Assert.ThrowsAny<CryptographicException>(() => DropBoxCrypto.Unseal(otherPriv.Span, otherPub, sealedBlob));

            byte[] badMagic = sealedBlob.ToArray();
            badMagic[0] ^= 0xFF;
            Assert.ThrowsAny<CryptographicException>(() => DropBoxCrypto.Unseal(priv.Span, pub, badMagic));

            byte[] badHeader = sealedBlob.ToArray();
            badHeader[10] ^= 0x01;
            Assert.ThrowsAny<CryptographicException>(() => DropBoxCrypto.Unseal(priv.Span, pub, badHeader));

            byte[] badNonce = sealedBlob.ToArray();
            badNonce[40] ^= 0x01;
            Assert.ThrowsAny<CryptographicException>(() => DropBoxCrypto.Unseal(priv.Span, pub, badNonce));

            byte[] badTag = sealedBlob.ToArray();
            badTag[55] ^= 0x01;
            Assert.ThrowsAny<CryptographicException>(() => DropBoxCrypto.Unseal(priv.Span, pub, badTag));

            byte[] badCiphertext = sealedBlob.ToArray();
            badCiphertext[^1] ^= 0x01;
            Assert.ThrowsAny<CryptographicException>(() => DropBoxCrypto.Unseal(priv.Span, pub, badCiphertext));
        }
    }

    [Fact]
    public void KekRewrapping_SwitchesStandardAndOpSecAndRotatesPassphraseWithoutChangingEntries()
    {
        var (pub, priv) = DropBoxCrypto.GenerateKeyPair();
        using (priv)
        {
            byte[] sealedEntry = DropBoxCrypto.Seal(pub, "Persistent encrypted thought"u8);

            // Standard wrap -> unwrap
            var stdWrap = VaultKeyWrapping.WrapStandard(priv.Span, pub);
            Assert.Equal(VaultKeyWrapping.KdfKindDpapi, stdWrap.KdfKind);
            using var privFromStd = VaultKeyWrapping.UnwrapStandard(stdWrap.WrappedPrivateKey, pub);
            Assert.Equal(priv.Span.ToArray(), privFromStd.Span.ToArray());

            // Re-wrap Standard -> OpSec
            var opsecWrap1 = VaultKeyWrapping.RewrapToOpSec(privFromStd, pub, "first-passphrase", FastArgon2);
            Assert.Equal(VaultKeyWrapping.KdfKindArgon2Id, opsecWrap1.KdfKind);
            Assert.Equal(pub, opsecWrap1.PublicKey32);
            Assert.ThrowsAny<CryptographicException>(() =>
                VaultKeyWrapping.UnwrapOpSec(opsecWrap1.WrappedPrivateKey, pub, "wrong-passphrase", opsecWrap1.KdfParamsJson));

            using var privFromOpSec1 = VaultKeyWrapping.UnwrapOpSec(opsecWrap1.WrappedPrivateKey, pub, "first-passphrase", opsecWrap1.KdfParamsJson);
            using var unsealed1 = DropBoxCrypto.Unseal(privFromOpSec1.Span, pub, sealedEntry);
            Assert.Equal("Persistent encrypted thought", Encoding.UTF8.GetString(unsealed1.Span));

            // Rotate passphrase
            var opsecWrap2 = VaultKeyWrapping.RotateOpSecPassphrase(privFromOpSec1, pub, "second-passphrase", FastArgon2);
            Assert.ThrowsAny<CryptographicException>(() =>
                VaultKeyWrapping.UnwrapOpSec(opsecWrap2.WrappedPrivateKey, pub, "first-passphrase", opsecWrap2.KdfParamsJson));

            using var privFromOpSec2 = VaultKeyWrapping.UnwrapOpSec(opsecWrap2.WrappedPrivateKey, pub, "second-passphrase", opsecWrap2.KdfParamsJson);
            using var unsealed2 = DropBoxCrypto.Unseal(privFromOpSec2.Span, pub, sealedEntry);
            Assert.Equal("Persistent encrypted thought", Encoding.UTF8.GetString(unsealed2.Span));

            // Re-wrap back to Standard
            var stdWrap2 = VaultKeyWrapping.RewrapToStandard(privFromOpSec2, pub);
            using var privFromStd2 = VaultKeyWrapping.UnwrapStandard(stdWrap2.WrappedPrivateKey, pub);
            using var unsealed3 = DropBoxCrypto.Unseal(privFromStd2.Span, pub, sealedEntry);
            Assert.Equal("Persistent encrypted thought", Encoding.UTF8.GetString(unsealed3.Span));
        }
    }

    [Fact]
    public void SecretBytes_ZeroesBufferOnDispose()
    {
        byte[] raw = [1, 2, 3, 4, 5, 6, 7, 8];
        var secret = new SecretBytes(raw);
        secret.Dispose();
        Assert.All(raw, b => Assert.Equal(0, b));
        Assert.Throws<ObjectDisposedException>(() => _ = secret.Length);
    }
}
