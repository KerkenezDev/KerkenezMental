using KerkenezMental.Core.Models;
using KerkenezMental.Crypto;

namespace KerkenezMental.Storage;

/// <summary>
/// Holds the unlocked static X25519 private key and derived Vault Data Key (VDK) in zeroable RAM buffers.
/// Locking or disposing immediately wipes both buffers with CryptographicOperations.ZeroMemory.
/// </summary>
public sealed class VaultSession : IDisposable
{
    private readonly VaultRepository _repository;
    private readonly object _gate = new();
    private SecretBytes? _privateKey;
    private SecretBytes? _vaultDataKey;
    private byte[]? _publicKey;
    private SecurityMode? _activeMode;

    public VaultSession(VaultRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public VaultRepository Repository => _repository;

    public bool IsUnlocked
    {
        get
        {
            lock (_gate)
                return _privateKey is not null && _vaultDataKey is not null;
        }
    }

    public SecurityMode? ActiveMode
    {
        get
        {
            lock (_gate)
                return _activeMode;
        }
    }

    public byte[] PublicKey32 => _repository.GetPublicKey();

    public void UnlockStandard()
    {
        StoredVaultKey key = _repository.GetStoredVaultKey();
        if (key.KdfKind != VaultKeyWrapping.KdfKindDpapi)
            throw new InvalidOperationException("Vault is in OpSec mode; passphrase unlock is required.");

        SecretBytes priv = VaultKeyWrapping.UnwrapStandard(key.WrappedPrivateKey, key.PublicKey32);
        SetUnlocked(priv, key.PublicKey32, SecurityMode.Standard);
    }

    public void UnlockOpSec(ReadOnlySpan<char> passphrase)
    {
        StoredVaultKey key = _repository.GetStoredVaultKey();
        if (key.KdfKind != VaultKeyWrapping.KdfKindArgon2Id)
            throw new InvalidOperationException("Vault is in Standard mode; use UnlockStandard().");

        SecretBytes priv = VaultKeyWrapping.UnwrapOpSec(key.WrappedPrivateKey, key.PublicKey32, passphrase, key.KdfParamsJson);
        SetUnlocked(priv, key.PublicKey32, SecurityMode.OpSec);
    }

    public void SwitchToOpSec(ReadOnlySpan<char> newPassphrase, Argon2Params? argon2 = null)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            WrappedKeyRecord rewrapped = VaultKeyWrapping.RewrapToOpSec(_privateKey!, _publicKey!, newPassphrase, argon2);
            _repository.UpdateWrappedKey(rewrapped);
            _activeMode = SecurityMode.OpSec;
        }
    }

    public void SwitchToStandard()
    {
        lock (_gate)
        {
            EnsureUnlocked();
            WrappedKeyRecord rewrapped = VaultKeyWrapping.RewrapToStandard(_privateKey!, _publicKey!);
            _repository.UpdateWrappedKey(rewrapped);
            _activeMode = SecurityMode.Standard;
        }
    }

    public void ChangePassphrase(ReadOnlySpan<char> newPassphrase, Argon2Params? argon2 = null)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            if (_activeMode != SecurityMode.OpSec)
                throw new InvalidOperationException("Passphrase rotation applies only in OpSec mode.");

            WrappedKeyRecord rewrapped = VaultKeyWrapping.RotateOpSecPassphrase(_privateKey!, _publicKey!, newPassphrase, argon2);
            _repository.UpdateWrappedKey(rewrapped);
        }
    }

    public T UseUnlockedKeys<T>(Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, ReadOnlySpan<byte>, T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            EnsureUnlocked();
            return action(_privateKey!.Span, _publicKey!, _vaultDataKey!.Span);
        }
    }

    public SecretBytes UnsealEntry(ReadOnlySpan<byte> sealedBlob)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return DropBoxCrypto.Unseal(_privateKey!.Span, _publicKey!, sealedBlob);
        }
    }

    public string CommitEvaluation(
        string entryId,
        DecryptedEvaluationPayload payload,
        string schemaVersion,
        string modelId,
        bool autoShred)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _repository.CommitEvaluation(entryId, _vaultDataKey!.Span, payload, schemaVersion, modelId, autoShred);
        }
    }

    public List<DecryptedEvaluationItem> GetDecryptedEvaluations(DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _repository.GetDecryptedEvaluations(_vaultDataKey!.Span, fromUtc, toUtc);
        }
    }

    public List<DecryptedRawEntry> GetDecryptedRawEntries()
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _repository.GetDecryptedRawEntries(_privateKey!.Span, _publicKey!, _vaultDataKey!.Span);
        }
    }

    public string AppendPersonEntry(
        ReadOnlySpan<byte> plaintextUtf8,
        string personHandle,
        int captureDurationMs = 0,
        DateTimeOffset? createdUtc = null)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _repository.AppendPersonSealedEntry(_publicKey!, _vaultDataKey!.Span, plaintextUtf8, personHandle, captureDurationMs, createdUtc);
        }
    }

    public RawEntryMetaPayload? DecryptRawEntryMeta(string entryId, byte[]? encryptedMeta)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _repository.DecryptRawEntryMeta(_vaultDataKey!.Span, entryId, encryptedMeta);
        }
    }

    public PersonRecord CreatePerson(DecryptedPersonProfile profile, bool includeInReflection = true)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _repository.CreatePerson(_vaultDataKey!.Span, profile, includeInReflection);
        }
    }

    public bool UpdatePerson(string handle, DecryptedPersonProfile profile, bool includeInReflection)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _repository.UpdatePerson(_vaultDataKey!.Span, handle, profile, includeInReflection);
        }
    }

    public bool SetPersonIncludeInReflection(string handle, bool includeInReflection) =>
        _repository.SetPersonIncludeInReflection(handle, includeInReflection);

    public bool SoftDeletePerson(string handle) =>
        _repository.SoftDeletePerson(handle);

    public List<PersonRecord> GetPeople(bool includeDeleted = false)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _repository.GetPeople(_vaultDataKey!.Span, includeDeleted);
        }
    }

    public Dictionary<string, PersonRecord> GetPeopleMap()
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _repository.GetPeopleMap(_vaultDataKey!.Span);
        }
    }

    public string SaveReflection(
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        ReflectionSource source,
        string providerLabel,
        DecryptedReflectionPayload payload,
        string? existingId = null,
        string scope = "global")
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _repository.SaveReflection(_vaultDataKey!.Span, periodStartUtc, periodEndUtc, source, providerLabel, payload, existingId, scope);
        }
    }

    public DecryptedReflectionPayload? GetDecryptedReflection(string reflectionId)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _repository.GetDecryptedReflection(reflectionId, _vaultDataKey!.Span);
        }
    }

    public void Lock()
    {
        lock (_gate)
        {
            _privateKey?.Dispose();
            _vaultDataKey?.Dispose();
            _privateKey = null;
            _vaultDataKey = null;
            _publicKey = null;
            _activeMode = null;
        }
    }

    public void Dispose() => Lock();

    private void SetUnlocked(SecretBytes privateKey, byte[] publicKey32, SecurityMode mode)
    {
        SecretBytes vdk;
        try
        {
            vdk = VaultEnvelopeCrypto.DeriveVaultDataKey(privateKey.Span, publicKey32);
        }
        catch
        {
            privateKey.Dispose();
            throw;
        }

        lock (_gate)
        {
            _privateKey?.Dispose();
            _vaultDataKey?.Dispose();
            _privateKey = privateKey;
            _vaultDataKey = vdk;
            _publicKey = publicKey32.ToArray();
            _activeMode = mode;
        }
    }

    private void EnsureUnlocked()
    {
        if (_privateKey is null || _vaultDataKey is null || _publicKey is null)
            throw new InvalidOperationException("Vault is locked.");
    }
}
