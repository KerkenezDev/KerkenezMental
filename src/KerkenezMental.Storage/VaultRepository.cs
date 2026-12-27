using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KerkenezMental.Core.Config;
using KerkenezMental.Core.Models;
using KerkenezMental.Core.Reflection;
using KerkenezMental.Crypto;
using Microsoft.Data.Sqlite;

namespace KerkenezMental.Storage;

public sealed record StoredVaultKey(
    byte[] PublicKey32,
    byte[] WrappedPrivateKey,
    string KdfKind,
    string KdfParamsJson,
    DateTimeOffset UpdatedUtc);

public sealed record DecryptedRawEntry(
    string Id,
    DateTimeOffset CreatedUtc,
    string Text,
    int WordCount,
    int CharCount,
    EntryEvalStatus EvalStatus,
    int EvalAttempts,
    string? EvalError,
    DateTimeOffset? EvaluatedUtc,
    string? PersonHandle = null);

public sealed class VaultRepository
{
    private readonly VaultDatabase _db;

    public VaultRepository(MentalPaths paths)
        : this(new VaultDatabase(paths))
    {
    }

    public VaultRepository(VaultDatabase database)
    {
        _db = database ?? throw new ArgumentNullException(nameof(database));
        _db.EnsureSchema();
    }

    public VaultDatabase Database => _db;
    public MentalPaths Paths => _db.Paths;

    public bool IsInitialized()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM vault_keys WHERE id = 1;";
        long count = (long)(cmd.ExecuteScalar() ?? 0L);
        return count == 1;
    }

    public WrappedKeyRecord InitializeVaultStandard()
    {
        var (pub, priv) = DropBoxCrypto.GenerateKeyPair();
        using (priv)
        {
            var wrapped = VaultKeyWrapping.WrapStandard(priv.Span, pub);
            PersistInitialVaultKey(wrapped);
            return wrapped;
        }
    }

    public WrappedKeyRecord InitializeVaultOpSec(ReadOnlySpan<char> passphrase, Argon2Params? argon2 = null)
    {
        var (pub, priv) = DropBoxCrypto.GenerateKeyPair();
        using (priv)
        {
            var wrapped = VaultKeyWrapping.WrapOpSec(priv.Span, pub, passphrase, argon2);
            PersistInitialVaultKey(wrapped);
            return wrapped;
        }
    }

    public StoredVaultKey GetStoredVaultKey()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT public_key, wrapped_private_key, kdf_kind, kdf_params_json, updated_utc
            FROM vault_keys WHERE id = 1;
            """;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException("Vault has not been initialized.");

        return new StoredVaultKey(
            PublicKey32: (byte[])reader[0],
            WrappedPrivateKey: (byte[])reader[1],
            KdfKind: reader.GetString(2),
            KdfParamsJson: reader.GetString(3),
            UpdatedUtc: ParseUtc(reader.GetString(4)));
    }

    /// <summary>
    /// Reads the static 32-byte X25519 public key without requiring vault unlock.
    /// </summary>
    public byte[] GetPublicKey()
    {
        if (File.Exists(_db.Paths.VaultPublicKeyPath))
        {
            byte[] fileKey = File.ReadAllBytes(_db.Paths.VaultPublicKeyPath);
            if (fileKey.Length == DropBoxCrypto.KeyLength)
                return fileKey;
        }

        byte[] dbKey = GetStoredVaultKey().PublicKey32;
        WritePublicKeyFileAtomic(dbKey);
        return dbKey;
    }

    public void UpdateWrappedKey(WrappedKeyRecord wrapped)
    {
        ArgumentNullException.ThrowIfNull(wrapped);
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE vault_keys
            SET wrapped_private_key = $wrapped,
                kdf_kind = $kind,
                kdf_params_json = $params,
                updated_utc = $updated
            WHERE id = 1 AND public_key = $pub;
            """;
        cmd.Parameters.AddWithValue("$wrapped", wrapped.WrappedPrivateKey);
        cmd.Parameters.AddWithValue("$kind", wrapped.KdfKind);
        cmd.Parameters.AddWithValue("$params", wrapped.KdfParamsJson);
        cmd.Parameters.AddWithValue("$updated", FormatUtc(DateTimeOffset.UtcNow));
        cmd.Parameters.AddWithValue("$pub", wrapped.PublicKey32);

        int affected = cmd.ExecuteNonQuery();
        if (affected != 1)
            throw new InvalidOperationException("Vault key update failed (missing vault or mismatched public key).");

        tx.Commit();
    }

    /// <summary>
    /// Write-only Drop-Box append using ONLY the vault public key (works while locked in OpSec mode).
    /// </summary>
    public string AppendSealedEntry(
        ReadOnlySpan<byte> publicKey32,
        ReadOnlySpan<byte> plaintextUtf8,
        int captureDurationMs = 0,
        DateTimeOffset? createdUtc = null,
        byte[]? encryptedMeta = null,
        string? entryIdOverride = null)
    {
        string id = string.IsNullOrWhiteSpace(entryIdOverride) ? Guid.NewGuid().ToString("N") : entryIdOverride;
        DateTimeOffset stamp = (createdUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var (wordCount, charCount) = CountWordsAndChars(plaintextUtf8);
        byte[] sealedBlob = DropBoxCrypto.Seal(publicKey32, plaintextUtf8);

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO raw_entries
                (id, created_utc, sealed_blob, word_count, char_count, capture_duration_ms, eval_status, eval_attempts, eval_error, evaluated_utc, encrypted_meta)
            VALUES
                ($id, $created, $blob, $words, $chars, $dur, 'pending', 0, NULL, NULL, $meta);
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$created", FormatUtc(stamp));
        cmd.Parameters.AddWithValue("$blob", sealedBlob);
        cmd.Parameters.AddWithValue("$words", wordCount);
        cmd.Parameters.AddWithValue("$chars", charCount);
        cmd.Parameters.AddWithValue("$dur", Math.Max(0, captureDurationMs));
        cmd.Parameters.AddWithValue("$meta", encryptedMeta is null ? DBNull.Value : encryptedMeta);
        cmd.ExecuteNonQuery();

        return id;
    }

    public string AppendPersonSealedEntry(
        ReadOnlySpan<byte> publicKey32,
        ReadOnlySpan<byte> vaultDataKey32,
        ReadOnlySpan<byte> plaintextUtf8,
        string personHandle,
        int captureDurationMs = 0,
        DateTimeOffset? createdUtc = null)
    {
        if (string.IsNullOrWhiteSpace(personHandle))
            throw new ArgumentException("Person handle is required.", nameof(personHandle));

        string id = Guid.NewGuid().ToString("N");
        byte[] metaJson = JsonSerializer.SerializeToUtf8Bytes(new RawEntryMetaPayload(personHandle.Trim()));
        byte[] encryptedMeta;
        try
        {
            encryptedMeta = VaultEnvelopeCrypto.Encrypt(vaultDataKey32, metaJson, $"rawmeta:{id}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(metaJson);
        }

        return AppendSealedEntry(publicKey32, plaintextUtf8, captureDurationMs, createdUtc, encryptedMeta, entryIdOverride: id);
    }

    public RawEntryMetaPayload? DecryptRawEntryMeta(
        ReadOnlySpan<byte> vaultDataKey32,
        string entryId,
        byte[]? encryptedMeta)
    {
        if (encryptedMeta is null || encryptedMeta.Length == 0)
            return null;

        using SecretBytes plain = VaultEnvelopeCrypto.Decrypt(vaultDataKey32, encryptedMeta, $"rawmeta:{entryId}");
        return JsonSerializer.Deserialize<RawEntryMetaPayload>(plain.Span);
    }

    public RawEntryRecord? GetRawEntry(string entryId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, created_utc, sealed_blob, word_count, char_count, capture_duration_ms,
                   eval_status, eval_attempts, eval_error, evaluated_utc, encrypted_meta
            FROM raw_entries WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", entryId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadRawEntry(reader) : null;
    }

    public List<RawEntryRecord> GetPendingEntries() => GetEntriesByStatus(EntryEvalStatus.Pending);
    public List<RawEntryRecord> GetFailedEntries() => GetEntriesByStatus(EntryEvalStatus.Failed);

    public VaultEntryCounts GetCounts()
    {
        int pending = 0, done = 0, shredded = 0, failed = 0;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT eval_status, COUNT(*) FROM raw_entries GROUP BY eval_status;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string status = reader.GetString(0);
            int count = (int)reader.GetInt64(1);
            switch (status)
            {
                case "pending": pending = count; break;
                case "done": done = count; break;
                case "shredded": shredded = count; break;
                case "failed": failed = count; break;
            }
        }
        return new VaultEntryCounts(pending, done, shredded, failed);
    }

    /// <summary>
    /// Atomically inserts the encrypted evaluation record and marks the raw entry done (or shreds its sealed blob).
    /// </summary>
    public string CommitEvaluation(
        string entryId,
        ReadOnlySpan<byte> vaultDataKey32,
        DecryptedEvaluationPayload payload,
        string schemaVersion,
        string modelId,
        bool autoShred)
    {
        ArgumentNullException.ThrowIfNull(payload);
        string evalId = Guid.NewGuid().ToString("N");
        string nowText = FormatUtc(DateTimeOffset.UtcNow);
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        byte[] encryptedPayload;
        try
        {
            encryptedPayload = VaultEnvelopeCrypto.Encrypt(vaultDataKey32, jsonBytes, $"eval:{entryId}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(jsonBytes);
        }

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var insertCmd = conn.CreateCommand())
        {
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT INTO evaluations (id, entry_id, created_utc, schema_version, model_id, encrypted_payload)
                VALUES ($id, $entry_id, $created, $schema, $model, $payload);
                """;
            insertCmd.Parameters.AddWithValue("$id", evalId);
            insertCmd.Parameters.AddWithValue("$entry_id", entryId);
            insertCmd.Parameters.AddWithValue("$created", nowText);
            insertCmd.Parameters.AddWithValue("$schema", schemaVersion);
            insertCmd.Parameters.AddWithValue("$model", modelId);
            insertCmd.Parameters.AddWithValue("$payload", encryptedPayload);
            insertCmd.ExecuteNonQuery();
        }

        using (var updateCmd = conn.CreateCommand())
        {
            updateCmd.Transaction = tx;
            if (autoShred)
            {
                updateCmd.CommandText = """
                    UPDATE raw_entries
                    SET sealed_blob = NULL,
                        encrypted_meta = NULL,
                        eval_status = 'shredded',
                        eval_error = NULL,
                        evaluated_utc = $now
                    WHERE id = $entry_id AND eval_status = 'pending';
                    """;
            }
            else
            {
                updateCmd.CommandText = """
                    UPDATE raw_entries
                    SET eval_status = 'done',
                        eval_error = NULL,
                        evaluated_utc = $now
                    WHERE id = $entry_id AND eval_status = 'pending';
                    """;
            }
            updateCmd.Parameters.AddWithValue("$now", nowText);
            updateCmd.Parameters.AddWithValue("$entry_id", entryId);
            int affected = updateCmd.ExecuteNonQuery();
            if (affected != 1)
                throw new InvalidOperationException($"Entry '{entryId}' is not in pending state.");
        }

        tx.Commit();
        return evalId;
    }

    public EntryEvalStatus RecordEvaluationFailure(string entryId, string sanitizedError, int maxRetries)
    {
        if (maxRetries < 1)
            maxRetries = 1;

        string safeErr = TruncateError(sanitizedError);
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        long attempts;
        using (var incCmd = conn.CreateCommand())
        {
            incCmd.Transaction = tx;
            incCmd.CommandText = """
                UPDATE raw_entries
                SET eval_attempts = eval_attempts + 1,
                    eval_error = $err,
                    eval_status = CASE WHEN eval_attempts + 1 >= $max THEN 'failed' ELSE 'pending' END
                WHERE id = $id AND eval_status = 'pending'
                RETURNING eval_attempts;
                """;
            incCmd.Parameters.AddWithValue("$err", safeErr);
            incCmd.Parameters.AddWithValue("$max", maxRetries);
            incCmd.Parameters.AddWithValue("$id", entryId);
            object? result = incCmd.ExecuteScalar();
            if (result is null)
            {
                tx.Rollback();
                return EntryEvalStatus.Failed;
            }
            attempts = (long)result;
        }

        tx.Commit();
        return attempts >= maxRetries ? EntryEvalStatus.Failed : EntryEvalStatus.Pending;
    }

    public bool RetryFailedEntry(string entryId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE raw_entries
            SET eval_status = 'pending',
                eval_attempts = 0,
                eval_error = NULL
            WHERE id = $id AND eval_status = 'failed';
            """;
        cmd.Parameters.AddWithValue("$id", entryId);
        return cmd.ExecuteNonQuery() == 1;
    }

    public bool DeleteRawEntry(string entryId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM raw_entries WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", entryId);
        return cmd.ExecuteNonQuery() == 1;
    }

    public List<DecryptedRawEntry> GetDecryptedRawEntries(
        ReadOnlySpan<byte> privateKey32,
        ReadOnlySpan<byte> publicKey32)
    {
        return GetDecryptedRawEntriesInternal(privateKey32, publicKey32, ReadOnlySpan<byte>.Empty, hasVdk: false);
    }

    public List<DecryptedRawEntry> GetDecryptedRawEntries(
        ReadOnlySpan<byte> privateKey32,
        ReadOnlySpan<byte> publicKey32,
        ReadOnlySpan<byte> vaultDataKey32)
    {
        return GetDecryptedRawEntriesInternal(privateKey32, publicKey32, vaultDataKey32, hasVdk: true);
    }

    private List<DecryptedRawEntry> GetDecryptedRawEntriesInternal(
        ReadOnlySpan<byte> privateKey32,
        ReadOnlySpan<byte> publicKey32,
        ReadOnlySpan<byte> vaultDataKey32,
        bool hasVdk)
    {
        var results = new List<DecryptedRawEntry>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, created_utc, sealed_blob, word_count, char_count, capture_duration_ms,
                   eval_status, eval_attempts, eval_error, evaluated_utc, encrypted_meta
            FROM raw_entries
            WHERE sealed_blob IS NOT NULL
            ORDER BY created_utc DESC;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var row = ReadRawEntry(reader);
            if (row.SealedBlob is null)
                continue;

            using SecretBytes plain = DropBoxCrypto.Unseal(privateKey32, publicKey32, row.SealedBlob);
            string text = Encoding.UTF8.GetString(plain.Span);
            string? personHandle = hasVdk ? DecryptRawEntryMeta(vaultDataKey32, row.Id, row.EncryptedMeta)?.PersonHandle : null;
            results.Add(new DecryptedRawEntry(
                row.Id,
                row.CreatedUtc,
                text,
                row.WordCount,
                row.CharCount,
                row.EvalStatus,
                row.EvalAttempts,
                row.EvalError,
                row.EvaluatedUtc,
                personHandle));
        }
        return results;
    }

    public PersonRecord CreatePerson(
        ReadOnlySpan<byte> vaultDataKey32,
        DecryptedPersonProfile profile,
        bool includeInReflection = true)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(profile.DisplayName))
            throw new ArgumentException("Display name is required.", nameof(profile));

        var normalizedProfile = new DecryptedPersonProfile(
            DisplayName: profile.DisplayName.Trim(),
            Group: PersonGroups.Normalize(profile.Group),
            SourceUid: string.IsNullOrWhiteSpace(profile.SourceUid) ? null : profile.SourceUid.Trim(),
            Notes: string.IsNullOrWhiteSpace(profile.Notes) ? null : profile.Notes.Trim());

        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        string nowText = FormatUtc(nowUtc);
        string tempHandle = "__pending_" + Guid.NewGuid().ToString("N");

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        long seq;
        using (var insertCmd = conn.CreateCommand())
        {
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT INTO people (handle, created_utc, deleted_utc, include_in_reflection, encrypted_profile)
                VALUES ($handle, $created, NULL, $include, NULL);
                SELECT last_insert_rowid();
                """;
            insertCmd.Parameters.AddWithValue("$handle", tempHandle);
            insertCmd.Parameters.AddWithValue("$created", nowText);
            insertCmd.Parameters.AddWithValue("$include", includeInReflection ? 1 : 0);
            seq = (long)(insertCmd.ExecuteScalar() ?? throw new InvalidOperationException("Failed to allocate person sequence number."));
        }

        string handle = PersonHandleTranslator.FormatHandle(seq);
        byte[] encryptedProfile = EncryptPersonProfile(vaultDataKey32, handle, normalizedProfile);

        using (var updateCmd = conn.CreateCommand())
        {
            updateCmd.Transaction = tx;
            updateCmd.CommandText = """
                UPDATE people
                SET handle = $handle,
                    encrypted_profile = $profile
                WHERE seq = $seq;
                """;
            updateCmd.Parameters.AddWithValue("$handle", handle);
            updateCmd.Parameters.AddWithValue("$profile", encryptedProfile);
            updateCmd.Parameters.AddWithValue("$seq", seq);
            updateCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return new PersonRecord(handle, seq, nowUtc, DeletedUtc: null, includeInReflection, normalizedProfile);
    }

    public bool UpdatePerson(
        ReadOnlySpan<byte> vaultDataKey32,
        string handle,
        DecryptedPersonProfile profile,
        bool includeInReflection)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(handle))
            throw new ArgumentException("Handle is required.", nameof(handle));
        if (string.IsNullOrWhiteSpace(profile.DisplayName))
            throw new ArgumentException("Display name is required.", nameof(profile));

        string cleanHandle = handle.Trim();
        var normalizedProfile = new DecryptedPersonProfile(
            DisplayName: profile.DisplayName.Trim(),
            Group: PersonGroups.Normalize(profile.Group),
            SourceUid: string.IsNullOrWhiteSpace(profile.SourceUid) ? null : profile.SourceUid.Trim(),
            Notes: string.IsNullOrWhiteSpace(profile.Notes) ? null : profile.Notes.Trim());

        byte[] encryptedProfile = EncryptPersonProfile(vaultDataKey32, cleanHandle, normalizedProfile);

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE people
            SET encrypted_profile = $profile,
                include_in_reflection = $include
            WHERE handle = $handle AND deleted_utc IS NULL;
            """;
        cmd.Parameters.AddWithValue("$profile", encryptedProfile);
        cmd.Parameters.AddWithValue("$include", includeInReflection ? 1 : 0);
        cmd.Parameters.AddWithValue("$handle", cleanHandle);
        return cmd.ExecuteNonQuery() == 1;
    }

    public bool SetPersonIncludeInReflection(string handle, bool includeInReflection)
    {
        if (string.IsNullOrWhiteSpace(handle))
            return false;

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE people
            SET include_in_reflection = $include
            WHERE handle = $handle AND deleted_utc IS NULL;
            """;
        cmd.Parameters.AddWithValue("$include", includeInReflection ? 1 : 0);
        cmd.Parameters.AddWithValue("$handle", handle.Trim());
        return cmd.ExecuteNonQuery() == 1;
    }

    public bool SoftDeletePerson(string handle)
    {
        if (string.IsNullOrWhiteSpace(handle))
            return false;

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE people
            SET deleted_utc = $now,
                include_in_reflection = 0,
                encrypted_profile = NULL
            WHERE handle = $handle AND deleted_utc IS NULL;
            """;
        cmd.Parameters.AddWithValue("$now", FormatUtc(DateTimeOffset.UtcNow));
        cmd.Parameters.AddWithValue("$handle", handle.Trim());
        return cmd.ExecuteNonQuery() == 1;
    }

    public List<PersonRecord> GetPeople(ReadOnlySpan<byte> vaultDataKey32, bool includeDeleted = false)
    {
        var results = new List<PersonRecord>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = includeDeleted
            ? """
              SELECT seq, handle, created_utc, deleted_utc, include_in_reflection, encrypted_profile
              FROM people
              ORDER BY seq ASC;
              """
            : """
              SELECT seq, handle, created_utc, deleted_utc, include_in_reflection, encrypted_profile
              FROM people
              WHERE deleted_utc IS NULL
              ORDER BY seq ASC;
              """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long seq = reader.GetInt64(0);
            string handle = reader.GetString(1);
            DateTimeOffset createdUtc = ParseUtc(reader.GetString(2));
            DateTimeOffset? deletedUtc = reader.IsDBNull(3) ? null : ParseUtc(reader.GetString(3));
            bool include = reader.GetInt64(4) != 0;
            byte[]? encrypted = reader.IsDBNull(5) ? null : (byte[])reader[5];

            DecryptedPersonProfile? profile = null;
            if (deletedUtc is null && encrypted is not null)
            {
                using SecretBytes plain = VaultEnvelopeCrypto.Decrypt(vaultDataKey32, encrypted, $"person:{handle}");
                profile = JsonSerializer.Deserialize<DecryptedPersonProfile>(plain.Span)
                    ?? throw new CryptographicException($"Corrupted person profile for handle '{handle}'.");
            }

            results.Add(new PersonRecord(handle, seq, createdUtc, deletedUtc, include, profile));
        }

        return results;
    }

    public Dictionary<string, PersonRecord> GetPeopleMap(ReadOnlySpan<byte> vaultDataKey32)
    {
        var list = GetPeople(vaultDataKey32, includeDeleted: true);
        var map = new Dictionary<string, PersonRecord>(list.Count, StringComparer.Ordinal);
        foreach (var person in list)
            map[person.Handle] = person;
        return map;
    }

    private static byte[] EncryptPersonProfile(
        ReadOnlySpan<byte> vaultDataKey32,
        string handle,
        DecryptedPersonProfile profile)
    {
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(profile);
        try
        {
            return VaultEnvelopeCrypto.Encrypt(vaultDataKey32, jsonBytes, $"person:{handle}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(jsonBytes);
        }
    }

    public List<DecryptedEvaluationItem> GetDecryptedEvaluations(
        ReadOnlySpan<byte> vaultDataKey32,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null)
    {
        var results = new List<DecryptedEvaluationItem>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT e.id, e.entry_id, e.created_utc, e.schema_version, e.model_id, e.encrypted_payload, r.created_utc
            FROM evaluations e
            INNER JOIN raw_entries r ON r.id = e.entry_id
            WHERE ($from IS NULL OR r.created_utc >= $from)
              AND ($to IS NULL OR r.created_utc <= $to)
            ORDER BY r.created_utc ASC;
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc is null ? DBNull.Value : FormatUtc(fromUtc.Value));
        cmd.Parameters.AddWithValue("$to", toUtc is null ? DBNull.Value : FormatUtc(toUtc.Value));

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string evalId = reader.GetString(0);
            string entryId = reader.GetString(1);
            DateTimeOffset createdUtc = ParseUtc(reader.GetString(2));
            string schemaVersion = reader.GetString(3);
            string modelId = reader.GetString(4);
            byte[] encrypted = (byte[])reader[5];

            using SecretBytes plain = VaultEnvelopeCrypto.Decrypt(vaultDataKey32, encrypted, $"eval:{entryId}");
            var payload = JsonSerializer.Deserialize<DecryptedEvaluationPayload>(plain.Span)
                ?? throw new CryptographicException($"Corrupted evaluation payload for entry '{entryId}'.");

            results.Add(new DecryptedEvaluationItem(evalId, entryId, createdUtc, schemaVersion, modelId, payload));
        }
        return results;
    }

    public string SaveReflection(
        ReadOnlySpan<byte> vaultDataKey32,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        ReflectionSource source,
        string providerLabel,
        DecryptedReflectionPayload payload,
        string? existingId = null,
        string scope = "global")
    {
        ArgumentNullException.ThrowIfNull(payload);
        string id = string.IsNullOrWhiteSpace(existingId) ? Guid.NewGuid().ToString("N") : existingId;
        string sourceText = source == ReflectionSource.InApp ? "in_app" : "imported";
        string scopeText = string.Equals(scope, "person", StringComparison.OrdinalIgnoreCase) ? "person" : "global";
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        byte[] encrypted;
        try
        {
            encrypted = VaultEnvelopeCrypto.Encrypt(vaultDataKey32, jsonBytes, $"refl:{id}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(jsonBytes);
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO reflections (id, created_utc, period_start_utc, period_end_utc, source, provider_label, encrypted_payload, scope)
            VALUES ($id, $created, $start, $end, $source, $provider, $payload, $scope)
            ON CONFLICT(id) DO UPDATE SET
                period_start_utc = excluded.period_start_utc,
                period_end_utc = excluded.period_end_utc,
                source = excluded.source,
                provider_label = excluded.provider_label,
                encrypted_payload = excluded.encrypted_payload,
                scope = excluded.scope;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$created", FormatUtc(DateTimeOffset.UtcNow));
        cmd.Parameters.AddWithValue("$start", FormatUtc(periodStartUtc));
        cmd.Parameters.AddWithValue("$end", FormatUtc(periodEndUtc));
        cmd.Parameters.AddWithValue("$source", sourceText);
        cmd.Parameters.AddWithValue("$provider", providerLabel ?? string.Empty);
        cmd.Parameters.AddWithValue("$payload", encrypted);
        cmd.Parameters.AddWithValue("$scope", scopeText);
        cmd.ExecuteNonQuery();
        return id;
    }

    public List<ReflectionListItem> ListReflections()
    {
        var items = new List<ReflectionListItem>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, created_utc, period_start_utc, period_end_utc, source, provider_label, scope
            FROM reflections
            ORDER BY created_utc DESC;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new ReflectionListItem(
                Id: reader.GetString(0),
                CreatedUtc: ParseUtc(reader.GetString(1)),
                PeriodStartUtc: ParseUtc(reader.GetString(2)),
                PeriodEndUtc: ParseUtc(reader.GetString(3)),
                Source: reader.GetString(4) == "in_app" ? ReflectionSource.InApp : ReflectionSource.Imported,
                ProviderLabel: reader.GetString(5),
                Scope: reader.IsDBNull(6) ? "global" : reader.GetString(6)));
        }
        return items;
    }

    public DecryptedReflectionPayload? GetDecryptedReflection(string reflectionId, ReadOnlySpan<byte> vaultDataKey32)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT encrypted_payload FROM reflections WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", reflectionId);
        byte[]? encrypted = cmd.ExecuteScalar() as byte[];
        if (encrypted is null)
            return null;

        using SecretBytes plain = VaultEnvelopeCrypto.Decrypt(vaultDataKey32, encrypted, $"refl:{reflectionId}");
        return JsonSerializer.Deserialize<DecryptedReflectionPayload>(plain.Span);
    }

    public bool DeleteReflection(string reflectionId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM reflections WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", reflectionId);
        return cmd.ExecuteNonQuery() == 1;
    }

    private void PersistInitialVaultKey(WrappedKeyRecord wrapped)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO vault_keys (id, public_key, wrapped_private_key, kdf_kind, kdf_params_json, updated_utc)
            VALUES (1, $pub, $wrapped, $kind, $params, $updated);
            """;
        cmd.Parameters.AddWithValue("$pub", wrapped.PublicKey32);
        cmd.Parameters.AddWithValue("$wrapped", wrapped.WrappedPrivateKey);
        cmd.Parameters.AddWithValue("$kind", wrapped.KdfKind);
        cmd.Parameters.AddWithValue("$params", wrapped.KdfParamsJson);
        cmd.Parameters.AddWithValue("$updated", FormatUtc(DateTimeOffset.UtcNow));
        cmd.ExecuteNonQuery();
        tx.Commit();

        WritePublicKeyFileAtomic(wrapped.PublicKey32);
    }

    private void WritePublicKeyFileAtomic(byte[] publicKey32)
    {
        _db.Paths.EnsureDataDirectory();
        string tmp = _db.Paths.VaultPublicKeyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, publicKey32);
            File.Move(tmp, _db.Paths.VaultPublicKeyPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { /* best-effort cleanup */ }
            }
        }
    }

    private List<RawEntryRecord> GetEntriesByStatus(EntryEvalStatus status)
    {
        string text = status switch
        {
            EntryEvalStatus.Pending => "pending",
            EntryEvalStatus.Done => "done",
            EntryEvalStatus.Shredded => "shredded",
            EntryEvalStatus.Failed => "failed",
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };

        var list = new List<RawEntryRecord>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, created_utc, sealed_blob, word_count, char_count, capture_duration_ms,
                   eval_status, eval_attempts, eval_error, evaluated_utc, encrypted_meta
            FROM raw_entries
            WHERE eval_status = $status
            ORDER BY created_utc ASC;
            """;
        cmd.Parameters.AddWithValue("$status", text);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(ReadRawEntry(reader));
        return list;
    }

    private static RawEntryRecord ReadRawEntry(SqliteDataReader reader) => new(
        Id: reader.GetString(0),
        CreatedUtc: ParseUtc(reader.GetString(1)),
        SealedBlob: reader.IsDBNull(2) ? null : (byte[])reader[2],
        WordCount: reader.GetInt32(3),
        CharCount: reader.GetInt32(4),
        CaptureDurationMs: reader.GetInt32(5),
        EvalStatus: reader.GetString(6) switch
        {
            "pending" => EntryEvalStatus.Pending,
            "done" => EntryEvalStatus.Done,
            "shredded" => EntryEvalStatus.Shredded,
            "failed" => EntryEvalStatus.Failed,
            var s => throw new InvalidOperationException($"Unknown eval_status '{s}'.")
        },
        EvalAttempts: reader.GetInt32(7),
        EvalError: reader.IsDBNull(8) ? null : reader.GetString(8),
        EvaluatedUtc: reader.IsDBNull(9) ? null : ParseUtc(reader.GetString(9)),
        EncryptedMeta: reader.FieldCount > 10 && !reader.IsDBNull(10) ? (byte[])reader[10] : null);

    private static (int WordCount, int CharCount) CountWordsAndChars(ReadOnlySpan<byte> utf8)
    {
        int charCount = Encoding.UTF8.GetCharCount(utf8);
        if (charCount == 0)
            return (0, 0);

        int wordCount = 0;
        bool inWord = false;
        Span<char> chunk = charCount <= 2048 ? stackalloc char[charCount] : new char[charCount];
        Encoding.UTF8.GetChars(utf8, chunk);
        try
        {
            for (int i = 0; i < chunk.Length; i++)
            {
                bool ws = char.IsWhiteSpace(chunk[i]);
                if (!ws && !inWord)
                {
                    wordCount++;
                    inWord = true;
                }
                else if (ws)
                {
                    inWord = false;
                }
            }
        }
        finally
        {
            chunk.Clear();
        }
        return (wordCount, charCount);
    }

    private static string TruncateError(string error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return "Evaluation failed.";
        string clean = error.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Length <= 240 ? clean : clean[..240];
    }

    private static string FormatUtc(DateTimeOffset utc) =>
        utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseUtc(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
}
