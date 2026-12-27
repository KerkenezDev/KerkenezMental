using System.Text;
using KerkenezMental.Core.Models;
using KerkenezMental.Core.Telemetry;

namespace KerkenezMental.Core.Reflection;

public static class ReflectionBundleBuilder
{
    public static string BuildBundle(
        IReadOnlyList<DecryptedEvaluationItem> evaluations,
        string language = "en",
        string? previousContinuitySummary = null,
        DateTimeOffset? periodStartUtc = null,
        DateTimeOffset? periodEndUtc = null,
        IReadOnlyDictionary<string, PersonRecord>? peopleByHandle = null,
        string? scopePersonHandle = null)
    {
        ArgumentNullException.ThrowIfNull(evaluations);
        bool isTurkish = string.Equals(language, "tr", StringComparison.OrdinalIgnoreCase);

        var filtered = evaluations.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(scopePersonHandle))
        {
            string scope = scopePersonHandle.Trim();
            filtered = filtered.Where(e => string.Equals(e.Payload.PersonHandle, scope, StringComparison.Ordinal));
        }
        else if (peopleByHandle is not null)
        {
            filtered = filtered.Where(e =>
            {
                string? handle = e.Payload.PersonHandle;
                if (string.IsNullOrWhiteSpace(handle))
                    return true;
                return !peopleByHandle.TryGetValue(handle, out PersonRecord? person) || person.IncludeInReflection;
            });
        }

        var ordered = filtered
            .OrderBy(static e => e.Payload.EntryCreatedUtc)
            .ToList();

        bool hasPeopleHandles = !string.IsNullOrWhiteSpace(scopePersonHandle) ||
            ordered.Any(static e => !string.IsNullOrWhiteSpace(e.Payload.PersonHandle));

        var sb = new StringBuilder();
        sb.AppendLine(isTurkish
            ? "Sen empatik, yargılamayan ve tıbbi teşhis koymayan bir kişisel yansıma (Reflection) rehberisin."
            : "You are an empathetic, non-judgmental, non-clinical personal reflection guide.");
        sb.AppendLine(isTurkish
            ? "Aşağıda hiçbir ham günlük metni yoktur — yalnızca mental-eval.v1 şemasıyla yerel olarak kodlanmış telemetri satırları vardır. Türkçe yanıt ver."
            : "Below contains zero raw journal text — only locally encoded mental-eval.v1 telemetry lines. Respond in English.");

        if (hasPeopleHandles)
        {
            sb.AppendLine();
            AppendPeopleContract(sb, isTurkish, scopePersonHandle);
        }

        sb.AppendLine();
        AppendLegend(sb, isTurkish, hasPeopleHandles);

        if (!string.IsNullOrWhiteSpace(previousContinuitySummary))
        {
            sb.AppendLine();
            sb.AppendLine(isTurkish
                ? "## Önceki Ay Süreklilik Özeti"
                : "## Previous Reflection Continuity Summary");
            sb.AppendLine(previousContinuitySummary.Trim());
        }

        if (periodStartUtc is not null || periodEndUtc is not null)
        {
            sb.AppendLine();
            sb.AppendLine(isTurkish
                ? $"Dönem: {periodStartUtc?.ToString("yyyy-MM-dd") ?? "?"} — {periodEndUtc?.ToString("yyyy-MM-dd") ?? "?"} ({ordered.Count} kayıt)"
                : $"Period: {periodStartUtc?.ToString("yyyy-MM-dd") ?? "?"} — {periodEndUtc?.ToString("yyyy-MM-dd") ?? "?"} ({ordered.Count} entries)");
        }

        sb.AppendLine();
        sb.AppendLine(isTurkish ? "## Telemetri Kayıtları" : "## Telemetry Entries");
        DateTimeOffset? previousTime = null;
        foreach (var item in ordered)
        {
            TimeSpan? gap = previousTime is null
                ? null
                : item.Payload.EntryCreatedUtc - previousTime.Value;
            string? whoToken = FormatWhoToken(item.Payload.PersonHandle, peopleByHandle);
            sb.AppendLine(MentalEvalFormatter.FormatExportWireLine(
                item.Payload.EntryCreatedUtc.ToLocalTime(),
                item.Payload.EvalRecord,
                item.Payload.CharCount,
                gap,
                whoToken));
            previousTime = item.Payload.EntryCreatedUtc;
        }

        sb.AppendLine();
        sb.AppendLine(isTurkish ? "## İstenen Çıktı Yapısı" : "## Requested Output Format");
        sb.AppendLine(isTurkish
            ? """
              1. Dönem içindeki belirgin örüntüleri, zaman/alan ilişkilerini ve toparlanma/rahatlama faktörlerini (`R`, `REC`, `COP`, `CON`, `WIN`) somut olarak özetle.
              2. Klinik tanı koyma; sıcak, dürüst ve pratik bir ton kullan.
              3. Yanıtın sonuna tam olarak şu iki bloğu ekle:

              ### Takeaway
              <2-3 cümlelik ana çıkarım>

              ### Continuity Summary
              <Gelecek ayın karşılaştırması için 3-4 satırlık kompakt özet>
              """
            : """
              1. Highlight concrete patterns, timing/domain correlations, and recovery/protective factors (`R`, `REC`, `COP`, `CON`, `WIN`).
              2. Do not diagnose; stay warm, honest, and practical.
              3. End your response with exactly these two blocks:

              ### Takeaway
              <2-3 concise sentences>

              ### Continuity Summary
              <3-4 line compact summary for next month's longitudinal comparison>
              """);

        return sb.ToString();
    }

    private static string? FormatWhoToken(
        string? personHandle,
        IReadOnlyDictionary<string, PersonRecord>? peopleByHandle)
    {
        if (string.IsNullOrWhiteSpace(personHandle))
            return null;

        string handle = personHandle.Trim();
        if (peopleByHandle is not null &&
            peopleByHandle.TryGetValue(handle, out PersonRecord? person) &&
            !person.IsDeleted)
        {
            string? group = PersonGroups.Normalize(person.Profile?.Group);
            if (!string.IsNullOrEmpty(group))
                return $"{handle}({group})";
        }

        return handle;
    }

    private static void AppendPeopleContract(StringBuilder sb, bool isTurkish, string? scopePersonHandle)
    {
        sb.AppendLine(isTurkish ? "## Kişi Etiketi Sözleşmesi" : "## Pseudonymous Handle Contract");
        if (isTurkish)
        {
            sb.AppendLine("- Kişilerden **tüm yanıtta** (`### Takeaway` ve `### Continuity Summary` dahil) yalnızca tam etiketleriyle (`@P01`, `@P02`, …) bahset; asla isim uydurma veya `@` işaretini kaldırma.");
            sb.AppendLine("- Yerel isim yerleştirmesinde ses uyumu ve kesme işareti uyumsuzluğunu önlemek için ekli yazım yerine **`@P01 ile`**, **`@P01 kişisi`**, **`@P01 hakkında`** gibi yalın kalıpları tercih et.");
            if (!string.IsNullOrWhiteSpace(scopePersonHandle))
                sb.AppendLine($"- Bu yansıma yalnızca `{scopePersonHandle.Trim()}` ile ilgili etkileşim örüntülerine odaklanır. Karşı tarafı puanlamak veya etiketlemek yerine kullanıcının kendi sınırlarına, tetikleyicilerine ve eylem alanına odaklanan sakin, anti-ruminasyon bir dil kullan.");
        }
        else
        {
            sb.AppendLine("- Refer to people **strictly by their exact handle** (`@P01`, `@P02`, …) throughout the entire response, including `### Takeaway` and `### Continuity Summary`. Never invent names or drop the `@` prefix.");
            if (!string.IsNullOrWhiteSpace(scopePersonHandle))
                sb.AppendLine($"- This reflection focuses on patterns involving `{scopePersonHandle.Trim()}`. Keep a calm, non-judgmental, anti-rumination lens centered on personal boundaries, triggers, and agency — never score or label the other person.");
        }
    }

    private static void AppendLegend(StringBuilder sb, bool isTurkish, bool includeWho)
    {
        sb.AppendLine(isTurkish ? "## mental-eval.v1 Çözümleme Anahtarı" : "## mental-eval.v1 Decoding Legend");
        sb.AppendLine(includeWho
            ? "Format: `YYMMDDTHHMM | M<0-9> E<0-9> T<0-9> I<0-9> O<0-9> F<0-9> R<0-9> | D:<1-3> | P:<1-3> | L:<chars> G:<gap> [| WHO:@Pxx(group)]`"
            : "Format: `YYMMDDTHHMM | M<0-9> E<0-9> T<0-9> I<0-9> O<0-9> F<0-9> R<0-9> | D:<1-3> | P:<1-3> | L:<chars> G:<gap>`");
        sb.AppendLine("- **Axes (0-9):** `M` Mood/Valence, `E` Energy/Vitality, `T` Tension/Anxiety, `I` Irritability/Friction, `O` Overwhelm/Load, `F` Fog/Detachment, `R` Relief/Agency/Positivity.");
        sb.AppendLine("- **Domains (`D:`, 1-3 sorted; `NON` only alone):** `BD` body/health, `CRT` art/music/hobbies, `ENV` environment/home/weather, `FN` finances, `ISO` isolation, `NON` none/mundane, `OVR` overload/burnout, `REC` rest/recovery, `RL` relationships/social, `SL` sleep/exhaustion, `SLF` self-worth/shame, `ST` study/exams, `WK` work/career.");
        sb.AppendLine("- **Patterns (`P:`, 1-3 sorted; `NEU` only alone):** `AVD` avoidance, `CAT` catastrophizing, `CON` reaching out/connection, `COP` healthy coping, `DEN` denial/masking, `NEU` neutral check-in, `PHY` physical symptom, `RUM` rumination, `SLB` self-blame, `VNT` emotional release/vent, `WIN` small win/relief/gratitude.");
        sb.AppendLine("- **Metadata:** `L:` character length, `G:` time gap since previous entry (`-` first entry, `Nm`/`Nh`/`Nd`).");
        if (includeWho)
            sb.AppendLine("- **Person Tag (`WHO:`, optional):** Pseudonymous handle (`@P01`, `@P02`, …) with optional broad group (`family`, `friend`, `partner`, `work`, `other`).");
    }
}
