using System.Text;
using KerkenezMental.Core.Config;
using KerkenezMental.Core.Contacts;
using KerkenezMental.Core.Models;
using KerkenezMental.Core.Reflection;
using KerkenezMental.Core.Telemetry;
using KerkenezMental.Crypto;
using KerkenezMental.Evaluation;
using KerkenezMental.Evaluation.Contacts;
using KerkenezMental.Evaluation.Reflection;
using KerkenezMental.Storage;
using Microsoft.Data.Sqlite;

namespace KerkenezMental.Tests;

public sealed class RelationshipsAndContactsTests : IDisposable
{
    private static readonly Argon2Params FastArgon2 = new(MemoryKiB: 8192, Iterations: 1, Parallelism: 1, SaltLength: 16);
    private readonly string _tempDir;
    private readonly MentalPaths _paths;

    public RelationshipsAndContactsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "KerkenezMentalRelTests_" + Guid.NewGuid().ToString("N"));
        _paths = new MentalPaths(dataRoot: _tempDir, engineRoot: Path.Combine(_tempDir, "engine"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { /* best-effort */ }
    }

    [Fact]
    public void PeopleCrud_MonotonicHandles_NeverReusedAndZeroPlaintextAtRest()
    {
        var repo = new VaultRepository(_paths);
        repo.InitializeVaultOpSec("rel-pass-1", FastArgon2);

        using var session = new VaultSession(repo);
        session.UnlockOpSec("rel-pass-1");

        var p1 = session.CreatePerson(new DecryptedPersonProfile("Ahmet SecretName", "work", "connect:dev1:42", "Private Note Alpha"));
        var p2 = session.CreatePerson(new DecryptedPersonProfile("Ece HiddenName", "friend"));
        Assert.Equal("@P01", p1.Handle);
        Assert.Equal("@P02", p2.Handle);

        // Rename p1
        Assert.True(session.UpdatePerson(p1.Handle, new DecryptedPersonProfile("Ahmet Renamed", "work", "connect:dev1:42", "Updated Note"), includeInReflection: true));

        // Soft-delete newest handle (@P02); next created must be @P03, never @P02
        Assert.True(session.SoftDeletePerson(p2.Handle));
        var p3 = session.CreatePerson(new DecryptedPersonProfile("Deniz Third", "partner"));
        Assert.Equal("@P03", p3.Handle);

        var active = session.GetPeople(includeDeleted: false);
        Assert.Equal(2, active.Count);
        Assert.Equal("Ahmet Renamed", active[0].Profile!.DisplayName);
        Assert.Equal("Deniz Third", active[1].Profile!.DisplayName);

        var map = session.GetPeopleMap();
        Assert.True(map["@P02"].IsDeleted);
        Assert.Null(map["@P02"].Profile);

        session.Lock();
        repo.Database.CheckpointTruncate();
        string rawDb = Encoding.UTF8.GetString(File.ReadAllBytes(_paths.VaultDbPath));
        Assert.DoesNotContain("Ahmet", rawDb);
        Assert.DoesNotContain("Ece", rawDb);
        Assert.DoesNotContain("Deniz", rawDb);
        Assert.DoesNotContain("Private Note Alpha", rawDb);
        Assert.DoesNotContain("Updated Note", rawDb);
        Assert.DoesNotContain("connect:dev1:42", rawDb);
    }

    [Fact]
    public void VaultDatabase_MigratesLegacyV1Schema_AddingPeopleEncryptedMetaAndScope()
    {
        _paths.EnsureDataDirectory();
        string connStr = new SqliteConnectionStringBuilder { DataSource = _paths.VaultDbPath, Pooling = false }.ToString();
        using (var conn = new SqliteConnection(connStr))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE vault_keys (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    public_key BLOB NOT NULL,
                    wrapped_private_key BLOB NOT NULL,
                    kdf_kind TEXT NOT NULL,
                    kdf_params_json TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );
                CREATE TABLE raw_entries (
                    id TEXT PRIMARY KEY,
                    created_utc TEXT NOT NULL,
                    sealed_blob BLOB,
                    word_count INTEGER NOT NULL,
                    char_count INTEGER NOT NULL,
                    capture_duration_ms INTEGER NOT NULL,
                    eval_status TEXT NOT NULL,
                    eval_attempts INTEGER NOT NULL DEFAULT 0,
                    eval_error TEXT,
                    evaluated_utc TEXT
                );
                CREATE TABLE evaluations (
                    id TEXT PRIMARY KEY,
                    entry_id TEXT NOT NULL UNIQUE,
                    created_utc TEXT NOT NULL,
                    schema_version TEXT NOT NULL,
                    model_id TEXT NOT NULL,
                    encrypted_payload BLOB NOT NULL
                );
                CREATE TABLE reflections (
                    id TEXT PRIMARY KEY,
                    created_utc TEXT NOT NULL,
                    period_start_utc TEXT NOT NULL,
                    period_end_utc TEXT NOT NULL,
                    source TEXT NOT NULL,
                    provider_label TEXT NOT NULL,
                    encrypted_payload BLOB NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }

        // Opening VaultRepository runs idempotent schema migration.
        var repo = new VaultRepository(_paths);
        repo.InitializeVaultStandard();

        using var session = new VaultSession(repo);
        session.UnlockStandard();

        var person = session.CreatePerson(new DecryptedPersonProfile("Migrated Friend", "friend"));
        Assert.Equal("@P01", person.Handle);

        string entryId = session.AppendPersonEntry("Hello after migration"u8, person.Handle);
        var raw = repo.GetRawEntry(entryId)!;
        Assert.NotNull(raw.EncryptedMeta);

        string reflId = session.SaveReflection(
            DateTimeOffset.UtcNow.AddDays(-7),
            DateTimeOffset.UtcNow,
            ReflectionSource.Imported,
            "Test",
            new DecryptedReflectionPayload("body", null, null, null, [], "@P01"),
            scope: "person");

        var list = repo.ListReflections();
        Assert.Single(list);
        Assert.Equal(reflId, list[0].Id);
        Assert.Equal("person", list[0].Scope);
    }

    [Fact]
    public async Task BatchEvaluationRunner_PreservesPersonHandle_AndAutoShredsBothBlobs()
    {
        var repo = new VaultRepository(_paths);
        repo.InitializeVaultOpSec("eval-pass", FastArgon2);

        using var session = new VaultSession(repo);
        session.UnlockOpSec("eval-pass");

        var ahmet = session.CreatePerson(new DecryptedPersonProfile("Ahmet Secret", "work"));
        const string entryText = "Ahmet Secret criticized my work in front of the team.";
        string entryId = session.AppendPersonEntry(Encoding.UTF8.GetBytes(entryText), ahmet.Handle);

        var fakeClient = new FakeEvalClient("M3 E4 T8 I5 O7 F3 R2 | D:RL,WK | P:RUM,VNT");
        var runner = new BatchEvaluationRunner();
        var result = await runner.RunPendingAsync(session, fakeClient, autoShredAfterEval: true);

        Assert.Equal(1, result.Succeeded);
        Assert.DoesNotContain("@P01", fakeClient.LastPrompt);

        var raw = repo.GetRawEntry(entryId)!;
        Assert.Equal(EntryEvalStatus.Shredded, raw.EvalStatus);
        Assert.Null(raw.SealedBlob);
        Assert.Null(raw.EncryptedMeta);

        var evals = session.GetDecryptedEvaluations();
        Assert.Single(evals);
        Assert.Equal("@P01", evals[0].Payload.PersonHandle);

        session.Lock();
        repo.Database.CheckpointTruncate();
        string rawDb = Encoding.UTF8.GetString(File.ReadAllBytes(_paths.VaultDbPath));
        Assert.DoesNotContain("Ahmet Secret", rawDb);
        Assert.DoesNotContain("criticized", rawDb);
    }

    [Fact]
    public async Task ReflectionPipeline_WhoToken_Exclusion_TurkishContract_AndScopedIsolation()
    {
        var store = new MentalConfigStore(_paths);
        var config = new MentalConfig { Language = "tr", LastEvaluatedUtc = DateTimeOffset.UtcNow.AddDays(-10) };
        var originalLastEval = config.LastEvaluatedUtc;
        store.Save(config);

        var repo = new VaultRepository(_paths);
        repo.InitializeVaultOpSec("refl-pass", FastArgon2);

        using var session = new VaultSession(repo);
        session.UnlockOpSec("refl-pass");

        var ahmet = session.CreatePerson(new DecryptedPersonProfile("Ahmet Yılmaz", "work"), includeInReflection: true);
        var privatePerson = session.CreatePerson(new DecryptedPersonProfile("Gizli Kişi", "family"), includeInReflection: false);

        var t0 = DateTimeOffset.UtcNow.AddDays(-3);
        string e1 = session.AppendPersonEntry("Ahmet ile toplantı"u8, ahmet.Handle, createdUtc: t0);
        string e2 = session.AppendPersonEntry("Gizli not"u8, privatePerson.Handle, createdUtc: t0.AddHours(2));
        string e3 = repo.AppendSealedEntry(repo.GetPublicKey(), "Genel günlük"u8, createdUtc: t0.AddHours(4));

        var rec = new MentalEvalRecord(4, 5, 7, 4, 6, 2, 3, ["RL", "WK"], ["RUM"]);
        session.CommitEvaluation(e1, new DecryptedEvaluationPayload(MentalEvalFormatter.FormatRawLine(rec), t0, 3, 18, false, rec, ahmet.Handle), MentalEvalV1.SchemaVersion, "test-model", false);
        session.CommitEvaluation(e2, new DecryptedEvaluationPayload(MentalEvalFormatter.FormatRawLine(rec), t0.AddHours(2), 2, 9, false, rec, privatePerson.Handle), MentalEvalV1.SchemaVersion, "test-model", false);
        session.CommitEvaluation(e3, new DecryptedEvaluationPayload(MentalEvalFormatter.FormatRawLine(rec), t0.AddHours(4), 2, 12, false, rec, null), MentalEvalV1.SchemaVersion, "test-model", false);

        var service = new ReflectionService();
        var preview = service.ComputePeriodPreview(session, DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal(2, preview.EvaluatedCount);
        Assert.Equal(1, preview.ExcludedCount);

        var bundle = service.BuildExportBundle(session, store, config, DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(1), markEvaluated: false);
        Assert.Equal(2, bundle.IncludedCount);
        Assert.Contains("| L:18 G:- | WHO:@P01(work)", bundle.BundleText);
        Assert.DoesNotContain("WHO:@P02", bundle.BundleText);
        Assert.DoesNotContain("Gizli not", bundle.BundleText);
        Assert.DoesNotContain("Ahmet", bundle.BundleText);
        Assert.DoesNotContain("Gizli Kişi", bundle.BundleText);
        Assert.Contains("@P01 ile", bundle.BundleText);
        Assert.Contains("@P01 kişisi", bundle.BundleText);
        Assert.Equal(["@P01"], bundle.MentionedHandles!);

        // Save global reflection
        var globalSaved = service.ImportExternalReflection(
            session, store, config,
            "### Genel\n@P01 ile gerginlik.\n\n### Takeaway\nGLOBAL_TAKEAWAY @P01\n\n### Continuity Summary\nGLOBAL_CONTINUITY @P01",
            bundle.PeriodStartUtc, bundle.PeriodEndUtc, bundle.BundleText);
        var afterGlobalEvalUtc = config.LastEvaluatedUtc;
        Assert.NotEqual(originalLastEval, afterGlobalEvalUtc);

        // Single-person reflection must NOT overwrite global LastEvaluatedUtc or global Takeaway/Continuity
        var provider = new ReflectionProviderConfig("p1", "Mock", "https://example.test", "mock-1");
        var fakeLlm = new FakeReflectionLlm(
            "### Odaklı\n@P01 ile sınır.\n\n### Takeaway\nPERSON_TAKEAWAY @P01\n\n### Continuity Summary\nPERSON_CONTINUITY @P01",
            "Yanıt @P01 hakkında.");

        var scoped = await service.RunInAppReflectionAsync(
            session, store, config, provider,
            DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(1),
            fakeLlm, scopePersonHandle: ahmet.Handle);

        Assert.Equal("person", scoped.Scope);
        Assert.Equal(afterGlobalEvalUtc, config.LastEvaluatedUtc);
        Assert.Equal("GLOBAL_TAKEAWAY @P01", service.GetLatestTakeaway(session));
        Assert.Equal("GLOBAL_CONTINUITY @P01", service.GetLatestContinuitySummary(session));
        Assert.Equal("PERSON_CONTINUITY @P01", service.GetLatestContinuitySummary(session, ahmet.Handle));
        Assert.DoesNotContain("GLOBAL_CONTINUITY", fakeLlm.LastBundle!);

        // Follow-up sanitizes real Turkish name before sending & persisting
        var updated = await service.AskFollowUpAsync(
            session, scoped.ReflectionId, provider,
            "Ahmet'le konuşurken neden geriliyorum?", fakeLlm, language: "tr");
        Assert.Equal("@P01'le konuşurken neden geriliyorum?", fakeLlm.LastFollowUpQuestion);
        Assert.DoesNotContain("Ahmet", fakeLlm.LastFollowUpQuestion!);
        Assert.Equal("@P01'le konuşurken neden geriliyorum?", updated.FollowUp![0].Content);

        // Raw DB stays zero-PII
        session.Lock();
        repo.Database.CheckpointTruncate();
        string rawDb = Encoding.UTF8.GetString(File.ReadAllBytes(_paths.VaultDbPath));
        Assert.DoesNotContain("Ahmet", rawDb);
        Assert.DoesNotContain("Gizli", rawDb);
        Assert.DoesNotContain("GLOBAL_TAKEAWAY", rawDb);
    }

    [Fact]
    public void PersonHandleTranslator_TranslatesLegendDeletedAndTurkishSanitization()
    {
        var active1 = new PersonRecord("@P01", 1, DateTimeOffset.UtcNow, null, true, new DecryptedPersonProfile("Ahmet Yılmaz", "work"));
        var deleted2 = new PersonRecord("@P02", 2, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, false, null);
        var active3 = new PersonRecord("@P03", 3, DateTimeOffset.UtcNow, null, true, new DecryptedPersonProfile("Can", "friend"));
        var active4 = new PersonRecord("@P04", 4, DateTimeOffset.UtcNow, null, true, new DecryptedPersonProfile("İsmail Kaya", "family"));
        var active5 = new PersonRecord("@P05", 5, DateTimeOffset.UtcNow, null, true, new DecryptedPersonProfile("Deniz Arslan", "other"));
        var active6 = new PersonRecord("@P06", 6, DateTimeOffset.UtcNow, null, true, new DecryptedPersonProfile("Deniz Tekin", "work"));

        var map = new Dictionary<string, PersonRecord>(StringComparer.Ordinal)
        {
            ["@P01"] = active1,
            ["@P02"] = deleted2,
            ["@P03"] = active3,
            ["@P04"] = active4,
            ["@P05"] = active5,
            ["@P06"] = active6
        };

        string translated = PersonHandleTranslator.TranslateHandlesToNames(
            "@P01 ile konuşma, @P02 ve bilinmeyen @P99. P:RUM etkilenmez.",
            map, showNames: true, removedLabel: "removed");
        Assert.Equal("Ahmet Yılmaz ile konuşma, @P02 (removed) ve bilinmeyen @P99. P:RUM etkilenmez.", translated);

        string hidden = PersonHandleTranslator.TranslateHandlesToNames("@P01 ile konuşma", map, showNames: false);
        Assert.Equal("@P01 ile konuşma", hidden);

        string legendShown = PersonHandleTranslator.BuildPeopleLegend(["@P01", "@P02", "@P99"], map, showNames: true);
        Assert.Equal("@P01 = Ahmet Yılmaz (work) · @P02 (removed) · @P99", legendShown);

        string legendHidden = PersonHandleTranslator.BuildPeopleLegend(["@P01", "@P02"], map, showNames: false);
        Assert.Equal("@P01 (work) · @P02 (removed)", legendHidden);

        var activeList = new List<PersonRecord> { active1, active3, active4, active5, active6 };

        // Turkish word boundary protection: "Can" must NOT corrupt "canım"
        var sanitized = PersonHandleTranslator.SanitizeNamesToHandles(
            "Bugün canım sıkıldı ama Ahmet'le ve ismail ile konuştum; Deniz aradı.",
            activeList,
            language: "tr");

        Assert.Contains("canım", sanitized.SanitizedText);
        Assert.Contains("@P01'le", sanitized.SanitizedText);
        Assert.Contains("@P04 ile", sanitized.SanitizedText);
        Assert.Contains("Deniz aradı", sanitized.SanitizedText); // ambiguous, NOT guessed
        Assert.Contains("@P01", sanitized.ReplacedHandles);
        Assert.Contains("@P04", sanitized.ReplacedHandles);
        Assert.Single(sanitized.AmbiguousTokens);
        Assert.Equal("Deniz", sanitized.AmbiguousTokens[0], ignoreCase: true);

        // Full name disambiguates shared first name
        var disambiguated = PersonHandleTranslator.SanitizeNamesToHandles(
            "Deniz Arslan ile görüştüm.",
            activeList,
            language: "tr");
        Assert.Equal("@P05 ile görüştüm.", disambiguated.SanitizedText);
        Assert.Empty(disambiguated.AmbiguousTokens);
    }

    [Fact]
    public void ContactImportParser_ParsesVCard21_30_40_Csv_AndConnectJson_StrippingPhoneEmail()
    {
        string vcard = """
            BEGIN:VCARD
            VERSION:2.1
            N;CHARSET=UTF-8;ENCODING=QUOTED-PRINTABLE:=C3=96zdemir;=C4=B0smail;;;
            FN;CHARSET=UTF-8;ENCODING=QUOTED-PRINTABLE:=C4=B0smail=20=
            =C3=96zdemir
            TEL;CELL:+905551112233
            EMAIL:secret@example.com
            UID:abc-21
            END:VCARD
            BEGIN:VCARD
            VERSION:3.0
            FN:Ahmet\, Yılmaz
              (Work)
            TEL:+905550009999
            ADR:;;123 Secret St;;;;
            UID:abc-30
            END:VCARD
            BEGIN:VCARD
            VERSION:4.0
            FN:Ece Kaya
            EMAIL:ece@example.com
            END:VCARD
            """;

        var vcardContacts = ContactImportParser.ParseVCard(vcard);
        Assert.Equal(3, vcardContacts.Count);
        Assert.Equal("İsmail Özdemir", vcardContacts[0].DisplayName);
        Assert.Equal("vcard:abc-21", vcardContacts[0].SourceUid);
        Assert.Equal("Ahmet, Yılmaz (Work)", vcardContacts[1].DisplayName);
        Assert.Equal("vcard:abc-30", vcardContacts[1].SourceUid);
        Assert.Equal("Ece Kaya", vcardContacts[2].DisplayName);
        Assert.Null(vcardContacts[2].SourceUid);

        string csv = "\uFEFFFirst Name;Last Name;Phone;Email\r\nAhmet;Demir;+905551234567;a@b.com\r\n\"Ayşe, Nur\";Kaya;555;n@b.com\r\n";
        var csvContacts = ContactImportParser.ParseCsv(csv);
        Assert.Equal(2, csvContacts.Count);
        Assert.Equal("Ahmet Demir", csvContacts[0].DisplayName);
        Assert.Equal("Ayşe, Nur Kaya", csvContacts[1].DisplayName);

        string connectJson = """
            {
              "schema": "kerkenez.connect.mental-contacts.v1",
              "exportedAtUtc": "2026-12-27T20:00:00Z",
              "sourceDeviceId": "pixel9",
              "sourceDeviceName": "Galaxy A55",
              "contacts": [
                { "uid": "42", "displayName": "Ahmet Yılmaz" }
              ]
            }
            """;
        var payload = ContactImportParser.ParseConnectMentalContactsJson(connectJson);
        Assert.Equal("Galaxy A55", payload.SourceDeviceName);
        var candidates = payload.ToCandidates();
        Assert.Single(candidates);
        Assert.Equal("Ahmet Yılmaz", candidates[0].DisplayName);
        Assert.Equal("connect:pixel9:42", candidates[0].SourceUid);

        Assert.Throws<InvalidDataException>(() =>
            ContactImportParser.ParseConnectMentalContactsJson("""{"schema":"wrong.v1","contacts":[]}"""));
    }

    [Fact]
    public async Task KerkenezConnectBridgeService_HandlesExitCodesAndFallbackTempCleanup()
    {
        string validJson = """{"schema":"kerkenez.connect.mental-contacts.v1","sourceDeviceId":"dev1","sourceDeviceName":"Phone","contacts":[{"uid":"7","displayName":"Ece"}]}""";

        // Not installed
        var notInstalled = new KerkenezConnectBridgeService(new FakeConnectRunner([]), () => null);
        Assert.Equal(ConnectBridgeStatus.NotInstalled, (await notInstalled.ImportAsync()).Status);

        // Exit 0 (--stdout)
        var okRunner = new FakeConnectRunner([new ConnectProcessResult(0, validJson, "")]);
        var okService = new KerkenezConnectBridgeService(okRunner, () => "C:\\Connect\\KerkenezConnect.exe");
        var okResult = await okService.ImportAsync();
        Assert.Equal(ConnectBridgeStatus.Success, okResult.Status);
        Assert.Single(okResult.Payload!.Contacts);
        Assert.Contains("--stdout", okRunner.Calls[0]);

        // Exit 1 (Cancelled)
        var cancelService = new KerkenezConnectBridgeService(new FakeConnectRunner([new ConnectProcessResult(1, "", "")]), () => "C:\\Connect\\KerkenezConnect.exe");
        Assert.Equal(ConnectBridgeStatus.Cancelled, (await cancelService.ImportAsync()).Status);

        // Exit 4 (Busy)
        var busyService = new KerkenezConnectBridgeService(new FakeConnectRunner([new ConnectProcessResult(4, "", "")]), () => "C:\\Connect\\KerkenezConnect.exe");
        Assert.Equal(ConnectBridgeStatus.Busy, (await busyService.ImportAsync()).Status);

        // Exit 3 (Error)
        var errService = new KerkenezConnectBridgeService(new FakeConnectRunner([new ConnectProcessResult(3, "", "IPC timeout")]), () => "C:\\Connect\\KerkenezConnect.exe");
        var errResult = await errService.ImportAsync();
        Assert.Equal(ConnectBridgeStatus.Error, errResult.Status);
        Assert.Equal("IPC timeout", errResult.ErrorMessage);

        // Exit 2 -> automatic --out fallback + temp file shredded/deleted
        string? observedTempPath = null;
        var fallbackRunner = new CallbackConnectRunner((args) =>
        {
            if (args.Contains("--stdout"))
                return new ConnectProcessResult(2, "", "unsupported flag");
            int outIdx = args.ToList().IndexOf("--out");
            observedTempPath = args[outIdx + 1];
            File.WriteAllText(observedTempPath, validJson, Encoding.UTF8);
            return new ConnectProcessResult(0, "", "");
        });
        var fallbackService = new KerkenezConnectBridgeService(fallbackRunner, () => "C:\\Connect\\KerkenezConnect.exe");
        var fbResult = await fallbackService.ImportAsync();
        Assert.Equal(ConnectBridgeStatus.Success, fbResult.Status);
        Assert.NotNull(observedTempPath);
        Assert.False(File.Exists(observedTempPath));
    }

    private sealed class FakeEvalClient(string output) : IEvaluationInferenceClient
    {
        public string ModelId => "fake-eval-model";
        public int MaxEntryChars => 8000;
        public string LastPrompt { get; private set; } = string.Empty;

        public Task<string> EvaluateAsync(string entryText, CancellationToken cancellationToken = default)
        {
            LastPrompt = entryText;
            return Task.FromResult(output);
        }
    }

    private sealed class FakeReflectionLlm(string reflectionReply, string followUpReply) : IReflectionLlmClient
    {
        public string? LastBundle { get; private set; }
        public string? LastFollowUpQuestion { get; private set; }

        public Task<string> StreamReflectionAsync(ReflectionProviderConfig provider, string bundleText, Action<string>? onDelta = null, CancellationToken cancellationToken = default)
        {
            LastBundle = bundleText;
            return Task.FromResult(reflectionReply);
        }

        public Task<string> StreamFollowUpAsync(ReflectionProviderConfig provider, string bundleText, string reflectionMarkdown, IReadOnlyList<FollowUpTurn> history, string userQuestion, Action<string>? onDelta = null, CancellationToken cancellationToken = default)
        {
            LastFollowUpQuestion = userQuestion;
            return Task.FromResult(followUpReply);
        }
    }

    private sealed class FakeConnectRunner(Queue<ConnectProcessResult> responses) : IConnectProcessRunner
    {
        public FakeConnectRunner(IEnumerable<ConnectProcessResult> items) : this(new Queue<ConnectProcessResult>(items)) { }
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public Task<ConnectProcessResult> RunAsync(string exePath, IReadOnlyList<string> args, CancellationToken cancellationToken)
        {
            Calls.Add(args);
            return Task.FromResult(responses.Dequeue());
        }
    }

    private sealed class CallbackConnectRunner(Func<IReadOnlyList<string>, ConnectProcessResult> handler) : IConnectProcessRunner
    {
        public Task<ConnectProcessResult> RunAsync(string exePath, IReadOnlyList<string> args, CancellationToken cancellationToken) =>
            Task.FromResult(handler(args));
    }
}
