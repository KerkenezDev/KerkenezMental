using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KerkenezMental.Core.Models;

namespace KerkenezMental.Core.Contacts;

public sealed record ConnectMentalContactItem(
    [property: JsonPropertyName("uid")] string Uid,
    [property: JsonPropertyName("displayName")] string DisplayName);

public sealed record ConnectMentalContactsPayload(
    [property: JsonPropertyName("schema")] string Schema,
    [property: JsonPropertyName("exportedAtUtc")] string? ExportedAtUtc,
    [property: JsonPropertyName("sourceDeviceId")] string? SourceDeviceId,
    [property: JsonPropertyName("sourceDeviceName")] string? SourceDeviceName,
    [property: JsonPropertyName("contacts")] List<ConnectMentalContactItem> Contacts)
{
    public IReadOnlyList<ImportedContactCandidate> ToCandidates()
    {
        var result = new List<ImportedContactCandidate>();
        string deviceId = SourceDeviceId?.Trim() ?? string.Empty;

        foreach (var contact in Contacts ?? [])
        {
            string name = contact.DisplayName?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(name))
                continue;

            string uid = contact.Uid?.Trim() ?? string.Empty;
            string? sourceUid = (!string.IsNullOrEmpty(deviceId) && !string.IsNullOrEmpty(uid))
                ? $"connect:{deviceId}:{uid}"
                : (!string.IsNullOrEmpty(uid) ? $"connect:{uid}" : null);

            result.Add(new ImportedContactCandidate(name, sourceUid));
        }

        return result;
    }
}

public static class ContactImportParser
{
    public const string ConnectSchemaV1 = "kerkenez.connect.mental-contacts.v1";

    private static readonly Lazy<Encoding> TurkishLegacyEncoding = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1254);
    });

    /// <summary>
    /// Parses vCard 2.1 / 3.0 / 4.0 files (Samsung, Google, iCloud, KDE Connect).
    /// Intentionally strips TEL, EMAIL, ADR, ORG, PHOTO, and NOTE fields.
    /// </summary>
    public static List<ImportedContactCandidate> ParseVCard(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return [];

        string text = StripUtf8Bom(content);
        List<string> unfoldedLines = UnfoldVCardLines(text);

        var results = new List<ImportedContactCandidate>();
        bool inCard = false;
        string? fn = null;
        string? structuredN = null;
        string? uid = null;

        foreach (string rawLine in unfoldedLines)
        {
            string line = rawLine.TrimEnd('\r', '\n');
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (line.Equals("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                inCard = true;
                fn = null;
                structuredN = null;
                uid = null;
                continue;
            }

            if (line.Equals("END:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                if (inCard)
                {
                    string? name = !string.IsNullOrWhiteSpace(fn) ? fn.Trim() : structuredN?.Trim();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        string? scopedUid = string.IsNullOrWhiteSpace(uid) ? null : $"vcard:{uid.Trim()}";
                        results.Add(new ImportedContactCandidate(name, scopedUid));
                    }
                }
                inCard = false;
                continue;
            }

            if (!inCard)
                continue;

            int colonIdx = line.IndexOf(':');
            if (colonIdx <= 0)
                continue;

            string left = line[..colonIdx];
            string value = line[(colonIdx + 1)..];

            // Strip optional property group prefix (e.g. "item1.FN")
            string[] segments = left.Split(';');
            string propName = segments[0];
            int dotIdx = propName.LastIndexOf('.');
            if (dotIdx >= 0 && dotIdx + 1 < propName.Length)
                propName = propName[(dotIdx + 1)..];

            // Explicitly ignore sensitive/unused fields
            if (!propName.Equals("FN", StringComparison.OrdinalIgnoreCase) &&
                !propName.Equals("N", StringComparison.OrdinalIgnoreCase) &&
                !propName.Equals("UID", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool isQuotedPrintable = false;
            string? charset = null;
            for (int i = 1; i < segments.Length; i++)
            {
                string param = segments[i].Trim();
                if (param.Equals("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase) ||
                    param.Equals("ENCODING=QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase))
                {
                    isQuotedPrintable = true;
                }
                else if (param.StartsWith("CHARSET=", StringComparison.OrdinalIgnoreCase))
                {
                    charset = param["CHARSET=".Length..].Trim();
                }
            }

            string decoded = isQuotedPrintable
                ? DecodeQuotedPrintable(value, charset)
                : UnescapeVCardValue(value);

            if (propName.Equals("FN", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(fn) && !string.IsNullOrWhiteSpace(decoded))
                    fn = decoded;
            }
            else if (propName.Equals("N", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(structuredN))
                    structuredN = AssembleStructuredName(value, isQuotedPrintable, charset);
            }
            else if (propName.Equals("UID", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(uid) && !string.IsNullOrWhiteSpace(decoded))
                    uid = decoded;
            }
        }

        return results;
    }

    /// <summary>
    /// Parses RFC 4180 CSV contact exports (comma or semicolon delimited, optional UTF-8 BOM).
    /// Extracts only display name (no phone numbers, emails, addresses, or notes).
    /// </summary>
    public static List<ImportedContactCandidate> ParseCsv(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return [];

        string text = StripUtf8Bom(content);
        char delimiter = DetectCsvDelimiter(text);
        List<List<string>> rows = ParseCsvRows(text, delimiter);
        if (rows.Count < 2)
            return [];

        List<string> headers = rows[0].Select(static h => h.Trim()).ToList();

        int displayIdx = FindHeaderIndex(headers, "display name", "full name", "name", "ad soyad", "isim", "fn");
        int firstIdx = FindHeaderIndex(headers, "first name", "given name", "ad", "adı");
        int middleIdx = FindHeaderIndex(headers, "middle name", "additional name", "ikinci ad");
        int lastIdx = FindHeaderIndex(headers, "last name", "family name", "soyad", "soyadı");
        int nicknameIdx = FindHeaderIndex(headers, "nickname", "takma ad");

        if (displayIdx < 0 && firstIdx < 0 && lastIdx < 0 && nicknameIdx < 0)
            return [];

        var results = new List<ImportedContactCandidate>();
        for (int r = 1; r < rows.Count; r++)
        {
            List<string> row = rows[r];
            string name = GetCell(row, displayIdx);

            if (string.IsNullOrWhiteSpace(name))
            {
                var parts = new List<string>();
                string first = GetCell(row, firstIdx);
                string middle = GetCell(row, middleIdx);
                string last = GetCell(row, lastIdx);
                if (!string.IsNullOrWhiteSpace(first)) parts.Add(first);
                if (!string.IsNullOrWhiteSpace(middle)) parts.Add(middle);
                if (!string.IsNullOrWhiteSpace(last)) parts.Add(last);
                name = string.Join(' ', parts);
            }

            if (string.IsNullOrWhiteSpace(name))
                name = GetCell(row, nicknameIdx);

            if (!string.IsNullOrWhiteSpace(name))
                results.Add(new ImportedContactCandidate(name.Trim(), SourceUid: null));
        }

        return results;
    }

    public static ConnectMentalContactsPayload ParseConnectMentalContactsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("KerkenezConnect contacts payload is empty.");

        var payload = JsonSerializer.Deserialize<ConnectMentalContactsPayload>(StripUtf8Bom(json))
            ?? throw new InvalidDataException("Could not parse KerkenezConnect contacts JSON.");

        if (!string.Equals(payload.Schema, ConnectSchemaV1, StringComparison.Ordinal))
            throw new InvalidDataException($"Unsupported KerkenezConnect schema '{payload.Schema}'. Expected '{ConnectSchemaV1}'.");

        return payload;
    }

    private static List<string> UnfoldVCardLines(string content)
    {
        string[] rawLines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var unfolded = new List<string>(rawLines.Length);
        bool previousQuotedPrintableSoftBreak = false;

        foreach (string line in rawLines)
        {
            if (unfolded.Count > 0 && previousQuotedPrintableSoftBreak)
            {
                unfolded[^1] = unfolded[^1][..^1] + line;
                previousQuotedPrintableSoftBreak = IsQuotedPrintableSoftBreak(unfolded[^1]);
                continue;
            }

            if (unfolded.Count > 0 && line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
            {
                unfolded[^1] += line[1..];
                previousQuotedPrintableSoftBreak = IsQuotedPrintableSoftBreak(unfolded[^1]);
                continue;
            }

            unfolded.Add(line);
            previousQuotedPrintableSoftBreak = IsQuotedPrintableSoftBreak(line);
        }

        return unfolded;
    }

    private static bool IsQuotedPrintableSoftBreak(string line)
    {
        if (!line.EndsWith('='))
            return false;

        int colonIdx = line.IndexOf(':');
        if (colonIdx <= 0)
            return false;

        return line[..colonIdx].Contains("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase);
    }

    private static string AssembleStructuredName(string rawValue, bool isQuotedPrintable, string? charset)
    {
        string[] parts = rawValue.Split(';');
        string family = parts.Length > 0 ? DecodePart(parts[0], isQuotedPrintable, charset) : string.Empty;
        string given = parts.Length > 1 ? DecodePart(parts[1], isQuotedPrintable, charset) : string.Empty;
        string middle = parts.Length > 2 ? DecodePart(parts[2], isQuotedPrintable, charset) : string.Empty;

        var tokens = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(given)) tokens.Add(given.Trim());
        if (!string.IsNullOrWhiteSpace(middle)) tokens.Add(middle.Trim());
        if (!string.IsNullOrWhiteSpace(family)) tokens.Add(family.Trim());
        return string.Join(' ', tokens);
    }

    private static string DecodePart(string part, bool isQuotedPrintable, string? charset) =>
        isQuotedPrintable ? DecodeQuotedPrintable(part, charset) : UnescapeVCardValue(part);

    private static string DecodeQuotedPrintable(string input, string? charset)
    {
        var bytes = new List<byte>(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '=')
            {
                if (i + 2 < input.Length &&
                    TryParseHexByte(input[i + 1], input[i + 2], out byte b))
                {
                    bytes.Add(b);
                    i += 2;
                    continue;
                }
                if (i + 1 < input.Length && input[i + 1] == '\r')
                {
                    i += (i + 2 < input.Length && input[i + 2] == '\n') ? 2 : 1;
                    continue;
                }
                if (i + 1 < input.Length && input[i + 1] == '\n')
                {
                    i++;
                    continue;
                }
            }
            bytes.Add((byte)c);
        }

        byte[] raw = bytes.ToArray();
        Encoding encoding = ResolveCharset(charset);
        try
        {
            if (encoding == Encoding.UTF8)
            {
                return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(raw);
            }
            return encoding.GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            return TurkishLegacyEncoding.Value.GetString(raw);
        }
    }

    private static Encoding ResolveCharset(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
            return Encoding.UTF8;

        string norm = charset.Trim().ToUpperInvariant();
        if (norm is "UTF-8" or "UTF8")
            return Encoding.UTF8;
        if (norm is "ISO-8859-9" or "LATIN5" or "WINDOWS-1254" or "CP1254")
            return TurkishLegacyEncoding.Value;
        if (norm is "ISO-8859-1" or "LATIN1")
            return Encoding.Latin1;

        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(charset.Trim());
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    private static bool TryParseHexByte(char hi, char lo, out byte result)
    {
        result = 0;
        int h = HexVal(hi);
        int l = HexVal(lo);
        if (h < 0 || l < 0)
            return false;
        result = (byte)((h << 4) | l);
        return true;
    }

    private static int HexVal(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'A' and <= 'F' => c - 'A' + 10,
        >= 'a' and <= 'f' => c - 'a' + 10,
        _ => -1
    };

    private static string UnescapeVCardValue(string value)
    {
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\\' && i + 1 < value.Length)
            {
                char next = value[i + 1];
                switch (next)
                {
                    case ',': sb.Append(','); i++; continue;
                    case ';': sb.Append(';'); i++; continue;
                    case '\\': sb.Append('\\'); i++; continue;
                    case 'n':
                    case 'N': sb.Append(' '); i++; continue;
                }
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static char DetectCsvDelimiter(string content)
    {
        int newlineIdx = content.IndexOfAny(['\r', '\n']);
        string firstLine = newlineIdx >= 0 ? content[..newlineIdx] : content;
        int commas = CountOutsideQuotes(firstLine, ',');
        int semicolons = CountOutsideQuotes(firstLine, ';');
        return semicolons > commas ? ';' : ',';
    }

    private static int CountOutsideQuotes(string line, char target)
    {
        bool inQuotes = false;
        int count = 0;
        foreach (char c in line)
        {
            if (c == '"')
                inQuotes = !inQuotes;
            else if (!inQuotes && c == target)
                count++;
        }
        return count;
    }

    private static List<List<string>> ParseCsvRows(string content, char delimiter)
    {
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < content.Length; i++)
        {
            char c = content[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
                continue;
            }

            if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == delimiter)
            {
                currentRow.Add(field.ToString().Trim());
                field.Clear();
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                    i++;
                currentRow.Add(field.ToString().Trim());
                field.Clear();
                if (currentRow.Any(static cell => cell.Length > 0))
                    rows.Add(currentRow);
                currentRow = [];
            }
            else
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString().Trim());
            if (currentRow.Any(static cell => cell.Length > 0))
                rows.Add(currentRow);
        }

        return rows;
    }

    private static int FindHeaderIndex(IReadOnlyList<string> headers, params string[] candidates)
    {
        for (int i = 0; i < headers.Count; i++)
        {
            string h = headers[i].ToLower(CultureInfo.GetCultureInfo("tr-TR")).Trim();
            string hInv = headers[i].ToLowerInvariant().Trim();
            foreach (string candidate in candidates)
            {
                if (h == candidate || hInv == candidate)
                    return i;
            }
        }
        return -1;
    }

    private static string GetCell(IReadOnlyList<string> row, int index) =>
        (index >= 0 && index < row.Count) ? row[index].Trim() : string.Empty;

    private static string StripUtf8Bom(string content) =>
        content.Length > 0 && content[0] == '\uFEFF' ? content[1..] : content;
}
