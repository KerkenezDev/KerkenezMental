using System.Globalization;
using System.Text.RegularExpressions;
using KerkenezMental.Core.Models;

namespace KerkenezMental.Core.Reflection;

public sealed record SanitizeNamesResult(
    string SanitizedText,
    IReadOnlyList<string> ReplacedHandles,
    IReadOnlyList<string> AmbiguousTokens);

public static partial class PersonHandleTranslator
{
    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");

    [GeneratedRegex(@"(?<![\p{L}\p{N}_])@P\d{2,}(?![\p{L}\p{N}_])", RegexOptions.CultureInvariant)]
    private static partial Regex HandleRegex();

    public static string FormatHandle(long sequenceNumber)
    {
        if (sequenceNumber < 1)
            throw new ArgumentOutOfRangeException(nameof(sequenceNumber), sequenceNumber, "Sequence number must be >= 1.");

        return string.Create(CultureInfo.InvariantCulture, $"@P{sequenceNumber:D2}");
    }

    public static IReadOnlyList<string> ExtractMentionedHandles(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>();
        foreach (Match match in HandleRegex().Matches(text))
        {
            if (seen.Add(match.Value))
                ordered.Add(match.Value);
        }
        return ordered;
    }

    public static string TranslateHandlesToNames(
        string? text,
        IReadOnlyDictionary<string, PersonRecord> peopleByHandle,
        bool showNames,
        string removedLabel = "removed")
    {
        if (string.IsNullOrEmpty(text) || !showNames)
            return text ?? string.Empty;

        ArgumentNullException.ThrowIfNull(peopleByHandle);

        return HandleRegex().Replace(text, match =>
        {
            string handle = match.Value;
            if (!peopleByHandle.TryGetValue(handle, out PersonRecord? person))
                return handle;

            if (person.IsDeleted)
                return $"{handle} ({removedLabel})";

            return person.Profile!.DisplayName;
        });
    }

    public static string BuildPeopleLegend(
        IEnumerable<string> handles,
        IReadOnlyDictionary<string, PersonRecord> peopleByHandle,
        bool showNames,
        string removedLabel = "removed")
    {
        ArgumentNullException.ThrowIfNull(handles);
        ArgumentNullException.ThrowIfNull(peopleByHandle);

        var parts = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string handle in handles)
        {
            if (string.IsNullOrWhiteSpace(handle) || !seen.Add(handle))
                continue;

            if (!peopleByHandle.TryGetValue(handle, out PersonRecord? person))
            {
                parts.Add(handle);
                continue;
            }

            if (person.IsDeleted)
            {
                parts.Add($"{handle} ({removedLabel})");
                continue;
            }

            string? group = PersonGroups.Normalize(person.Profile!.Group);
            if (showNames)
            {
                parts.Add(group is null
                    ? $"{handle} = {person.Profile.DisplayName}"
                    : $"{handle} = {person.Profile.DisplayName} ({group})");
            }
            else
            {
                parts.Add(group is null ? handle : $"{handle} ({group})");
            }
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Replaces known active real names in user-typed text with their pseudonymous @Pxx handles
    /// using Unicode word boundaries and locale-aware case folding (handles Turkish İ/i and I/ı).
    /// Ambiguous shared first names are never guessed — they are reported in AmbiguousTokens.
    /// </summary>
    public static SanitizeNamesResult SanitizeNamesToHandles(
        string text,
        IReadOnlyList<PersonRecord> activePeople,
        string language = "en")
    {
        if (string.IsNullOrEmpty(text) || activePeople.Count == 0)
            return new SanitizeNamesResult(text ?? string.Empty, [], []);

        CultureInfo culture = string.Equals(language, "tr", StringComparison.OrdinalIgnoreCase)
            ? TurkishCulture
            : CultureInfo.InvariantCulture;

        var active = activePeople
            .Where(static p => !p.IsDeleted && !string.IsNullOrWhiteSpace(p.Profile?.DisplayName))
            .ToList();

        if (active.Count == 0)
            return new SanitizeNamesResult(text, [], []);

        // Build full-name candidates (longest first) and detect shared first names.
        var fullNameMap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var firstNameMap = new Dictionary<string, List<(string Handle, string OriginalToken)>>(StringComparer.Ordinal);

        foreach (var person in active)
        {
            string displayName = person.Profile!.DisplayName.Trim();
            string foldFull = Fold(displayName, culture);
            AddUnique(fullNameMap, foldFull, person.Handle);

            string[] tokens = displayName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 2 && tokens[0].Length >= 3)
            {
                string firstToken = tokens[0];
                string foldFirst = Fold(firstToken, culture);
                if (!firstNameMap.TryGetValue(foldFirst, out var list))
                {
                    list = [];
                    firstNameMap[foldFirst] = list;
                }
                if (list.All(x => !string.Equals(x.Handle, person.Handle, StringComparison.Ordinal)))
                    list.Add((person.Handle, firstToken));
            }
        }

        string current = text;
        var replaced = new List<string>();
        var replacedSet = new HashSet<string>(StringComparer.Ordinal);
        var ambiguous = new List<string>();
        var ambiguousSet = new HashSet<string>(StringComparer.Ordinal);

        // Pass 1: Full display names (longest first).
        var orderedFullNames = active
            .Select(p => (Handle: p.Handle, Name: p.Profile!.DisplayName.Trim(), Folded: Fold(p.Profile.DisplayName.Trim(), culture)))
            .GroupBy(x => x.Folded, StringComparer.Ordinal)
            .OrderByDescending(g => g.First().Name.Length)
            .ToList();

        foreach (var group in orderedFullNames)
        {
            string canonicalName = group.First().Name;
            var handles = fullNameMap[group.Key];
            var pattern = BuildWordBoundaryRegex(canonicalName, culture);

            if (handles.Count > 1)
            {
                if (pattern.IsMatch(current) && ambiguousSet.Add(group.Key))
                    ambiguous.Add(canonicalName);
                continue;
            }

            string handle = handles[0];
            bool matched = false;
            current = pattern.Replace(current, _ =>
            {
                matched = true;
                return handle;
            });

            if (matched && replacedSet.Add(handle))
                replaced.Add(handle);
        }

        // Pass 2: First-name tokens (longest first). Ambiguous shared first names are reported, never guessed.
        var orderedFirstNames = firstNameMap
            .OrderByDescending(kv => kv.Value[0].OriginalToken.Length)
            .ToList();

        foreach (var (foldedFirst, owners) in orderedFirstNames)
        {
            // Skip if this first name is already an exact full-name entry handled in Pass 1.
            if (fullNameMap.TryGetValue(foldedFirst, out var fullOwners) && fullOwners.Count > 0)
                continue;

            string token = owners[0].OriginalToken;
            var pattern = BuildWordBoundaryRegex(token, culture);

            if (owners.Count > 1)
            {
                if (pattern.IsMatch(current) && ambiguousSet.Add(foldedFirst))
                    ambiguous.Add(token);
                continue;
            }

            string handle = owners[0].Handle;
            bool matched = false;
            current = pattern.Replace(current, _ =>
            {
                matched = true;
                return handle;
            });

            if (matched && replacedSet.Add(handle))
                replaced.Add(handle);
        }

        return new SanitizeNamesResult(current, replaced, ambiguous);
    }

    private static Regex BuildWordBoundaryRegex(string term, CultureInfo culture)
    {
        // Build explicit character class per letter to support Turkish İ/i and I/ı reliably
        // without depending on RegexOptions.CultureInvariant folding quirks.
        bool isTurkish = string.Equals(culture.TwoLetterISOLanguageName, "tr", StringComparison.OrdinalIgnoreCase);
        var pattern = new System.Text.StringBuilder();
        pattern.Append(@"(?<![\p{L}\p{N}])");

        foreach (char ch in term)
        {
            if (char.IsWhiteSpace(ch))
            {
                pattern.Append(@"\s+");
                continue;
            }

            if (isTurkish)
            {
                if (ch is 'i' or 'İ')
                {
                    pattern.Append("[iİ]");
                    continue;
                }
                if (ch is 'ı' or 'I')
                {
                    pattern.Append("[ıI]");
                    continue;
                }
            }

            string lower = culture.TextInfo.ToLower(ch).ToString();
            string upper = culture.TextInfo.ToUpper(ch).ToString();
            if (lower != upper && lower.Length == 1 && upper.Length == 1)
                pattern.Append('[').Append(Regex.Escape(lower)).Append(Regex.Escape(upper)).Append(']');
            else
                pattern.Append(Regex.Escape(ch.ToString()));
        }

        pattern.Append(@"(?![\p{L}\p{N}])");
        return new Regex(pattern.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }

    private static string Fold(string value, CultureInfo culture) =>
        value.ToLower(culture);

    private static void AddUnique(Dictionary<string, List<string>> map, string key, string handle)
    {
        if (!map.TryGetValue(key, out var list))
        {
            list = [];
            map[key] = list;
        }
        if (!list.Contains(handle, StringComparer.Ordinal))
            list.Add(handle);
    }
}
