using System.Globalization;
using System.Text;

namespace AICutPro.Core;

/// <summary>Information about decoding an ASCII DXF file; does not imply CAM compatibility.</summary>
public sealed record DxfFileReadResult(DxfImportResult Document, string EncodingName, string? AcadVersion);

internal sealed class DxfHeaderMetadataException(string message) : FormatException(message);

internal sealed class DxfForeignFormatException(string format)
    : FormatException("Recognized " + format + " file signature; this file is not a DXF drawing.");

/// <summary>
/// Byte-oriented import for ASCII DXF of different AutoCAD generations.
/// Unknown code pages, malformed bytes, binary DXF and uncertain formats fail closed.
/// </summary>
public static class DxfFileReader
{
    private static readonly HashSet<string> KnownVersions =
    [
        "AC1009", "AC1012", "AC1014", "AC1015", "AC1018", "AC1021",
        "AC1024", "AC1027", "AC1032"
    ];

    public static DxfFileReadResult Read(byte[] bytes) => ReadDecoded(bytes, diagnosticPrefix: false);

    /// <summary>
    /// Explicit fallback for a broken group pair inside ENTITIES. Never repairs
    /// the source or returns a document eligible for edits, export or CAM.
    /// </summary>
    public static DxfFileReadResult ReadConfirmedDiagnosticPrefix(byte[] bytes) =>
        ReadDecoded(bytes, diagnosticPrefix: true);

    private static DxfFileReadResult ReadDecoded(byte[] bytes, bool diagnosticPrefix)
    {
        try { return ReadCore(bytes, diagnosticPrefix); }
        catch (DecoderFallbackException ex)
        {
            throw new FormatException("DXF contains malformed text bytes for the declared encoding.", ex);
        }
    }

    private static DxfFileReadResult ReadCore(byte[] bytes, bool diagnosticPrefix)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length == 0 || bytes.Length > 8_000_000)
            throw new FormatException("DXF file must contain 1..8000000 bytes.");
        if (bytes.AsSpan().StartsWith("AutoCAD Binary DXF"u8))
            throw new FormatException("Binary DXF is not supported; export as ASCII DXF.");
        // A filename extension is not a content type. Recognize only exact,
        // known headers here; unknown data remains subject to strict DXF parsing.
        var signature = bytes.AsSpan();
        if (signature.StartsWith("%PDF-"u8))
            throw new DxfForeignFormatException("PDF");
        if (signature.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new DxfForeignFormatException("PNG");
        if (signature.StartsWith(new byte[] { 255, 216, 255 }))
            throw new DxfForeignFormatException("JPEG");
        if (signature.StartsWith(new byte[] { 80, 75, 3, 4 }) ||
            signature.StartsWith(new byte[] { 80, 75, 5, 6 }))
            throw new DxfForeignFormatException("ZIP");
        if (bytes.AsSpan().IndexOf((byte)0) >= 0 &&
            !(bytes.Length >= 2 &&
              ((bytes[0] == 0xff && bytes[1] == 0xfe) || (bytes[0] == 0xfe && bytes[1] == 0xff))))
            throw new FormatException("Unexpected NUL bytes; binary or malformed DXF rejected.");

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string text;
        string used;
        HeaderMetadata? asciiMetadata = null;
        DxfPairStop? asciiStop = null;
        if (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
        {
            text = new UTF8Encoding(true, true).GetString(bytes, 3, bytes.Length - 3);
            used = "UTF-8 BOM";
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe)
        {
            text = new UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2);
            used = "UTF-16 LE BOM";
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff)
        {
            text = new UnicodeEncoding(true, true, true).GetString(bytes, 2, bytes.Length - 2);
            used = "UTF-16 BE BOM";
        }
        else
        {
            // DXF group codes and HEADER variable names are ASCII, even in legacy code pages.
            var asciiView = Encoding.Latin1.GetString(bytes);
            var asciiPrefix = diagnosticPrefix ? DxfDiagnosticPrefix.Capture(asciiView) : null;
            asciiStop = asciiPrefix?.Stop;
            asciiMetadata = ReadHeaderMetadata(asciiPrefix?.Text ?? asciiView);
            var (versionHint, codePage) = asciiMetadata.Value;
            // R2007+ stores text as UTF-8. DWGCODEPAGE may still say ANSI_1252
            // because it describes drawing metadata, not the physical file encoding.
            if (IsModernUtf8Version(versionHint))
            {
                text = new UTF8Encoding(false, true).GetString(bytes);
                used = "UTF-8 (DXF R2007+)";
            }
            else
            {
                text = ResolveEncoding(codePage).GetString(bytes);
                used = codePage is null ? "UTF-8 (strict, no declared codepage)" : codePage;
            }
        }
        if (text.IndexOf('\0') >= 0)
            throw new FormatException("DXF text contains NUL characters.");
        var prefix = diagnosticPrefix ? DxfDiagnosticPrefix.Capture(text) : null;
        var parserInput = prefix?.Text ?? text;
        var (version, declaredPage) = ReadHeaderMetadata(parserInput);
        if (asciiMetadata is { } scanned &&
            (scanned != new HeaderMetadata(version, declaredPage) || asciiStop != prefix?.Stop))
            throw new DxfHeaderMetadataException("DXF HEADER metadata differs after decoding.");
        var metadataWarnings = new Dictionary<string, DxfMetadataIssue>(StringComparer.Ordinal);
        if (version is not null && !KnownVersions.Contains(version.ToUpperInvariant()))
            metadataWarnings.Add($"Unknown $ACADVER={version}; DXF version requires verification.",
                DxfMetadataIssue.UnknownRevision);
        if (declaredPage is not null && (used.Contains("BOM", StringComparison.Ordinal) ||
            used.StartsWith("UTF-8 (", StringComparison.Ordinal)))
        {
            var isStandardMetadata = IsModernUtf8Version(version) &&
                used.StartsWith("UTF-8", StringComparison.Ordinal) &&
                TryLegacyCodePage(declaredPage, out _);
            // A BOM remains authoritative; mismatched headers outside the
            // standard modern+legacy-metadata case still block verified export.
            if (!isStandardMetadata && !CodePageMatchesUnicode(declaredPage, used))
                metadataWarnings.Add($"DXF encoding declaration {declaredPage} differs from {used}; manual verification required.",
                    DxfMetadataIssue.EncodingDeclarationMismatch);
        }
        var parsed = DxfReader.Parse(parserInput);
        if (prefix is not null)
        {
            if (version is null || metadataWarnings.Count != 0 ||
                parsed.InsUnits is not (1 or 2 or 4 or 5 or 6) ||
                parsed.Shapes.Count == 0 || parsed.ReadAudit is not { StructureUncertain: false } audit)
                throw new FormatException("No diagnostic DXF prefix with confirmed header, units and readable entities.");
            parsed = parsed with
            {
                ReadAudit = audit with { StructureUncertain = true, PairStop = prefix.Stop },
                Warnings = [.. parsed.Warnings, "DXF pair stream stopped in ENTITIES; remaining geometry is unknown."]
            };
        }
        if (metadataWarnings.Count != 0)
        {
            parsed = parsed with
            {
                Warnings = [.. parsed.Warnings, .. metadataWarnings.Keys],
                MetadataIssues = new System.Collections.ObjectModel.ReadOnlyDictionary<string, DxfMetadataIssue>(metadataWarnings),
                ReadAudit = parsed.ReadAudit is { } audit
                    ? audit with { MetadataReviewRequired = true }
                    : new(parsed.Shapes.Count, 0, true) { MetadataReviewRequired = true }
            };
        }
        return new(parsed, used, version);
    }

    private static bool IsModernUtf8Version(string? version) =>
        version?.ToUpperInvariant() is "AC1021" or "AC1024" or "AC1027" or "AC1032";

    private static bool CodePageMatchesUnicode(string declared, string used) =>
        used.StartsWith("UTF-8", StringComparison.Ordinal) &&
        (declared.Equals("UTF-8", StringComparison.OrdinalIgnoreCase) ||
         declared.Equals("UTF8", StringComparison.OrdinalIgnoreCase)) ||
        used.StartsWith("UTF-16", StringComparison.Ordinal) &&
        (declared.Equals("UTF-16", StringComparison.OrdinalIgnoreCase) ||
         declared.Equals("UTF16", StringComparison.OrdinalIgnoreCase));

    private static Encoding ResolveEncoding(string? codePage)
    {
        if (codePage is null || codePage.Equals("UTF-8", StringComparison.OrdinalIgnoreCase) ||
            codePage.Equals("UTF8", StringComparison.OrdinalIgnoreCase))
            return new UTF8Encoding(false, true);
        if (!TryLegacyCodePage(codePage, out var page))
            throw new FormatException($"Unsupported DXF $DWGCODEPAGE={codePage}; choose an explicitly supported encoding.");
        return Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private static bool TryLegacyCodePage(string codePage, out int page)
    {
        var upper = codePage.ToUpperInvariant();
        var digits = upper.StartsWith("ANSI_", StringComparison.Ordinal) ? upper[5..] :
                     upper.StartsWith("DOS", StringComparison.Ordinal) ? upper[3..] : "";
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out page) &&
            page is 1250 or 1251 or 1252 or 1253 or 1254 or 1255 or 1256 or
                1257 or 1258 or 932 or 936 or 949 or 950 or 437 or 850 or 866;
    }

    private readonly record struct HeaderMetadata(string? Version, string? CodePage);

    internal static void RequireEditableEmbeddedHeader(string text)
    {
        var metadata = ReadHeaderMetadata(text);
        // Embedded text has already lost its byte encoding marker. Refuse an
        // unsupported revision rather than treating JSON embedding as repair.
        if (metadata.Version is { } version && !KnownVersions.Contains(version.ToUpperInvariant()))
            throw new FormatException("Embedded DXF revision is not verified: " + version);
    }

    private static HeaderMetadata ReadHeaderMetadata(string text)
    {
        using var reader = new StringReader(text);
        var section = "";
        var sectionPending = false;
        var sawHeader = false;
        var nestedSectionPending = false;
        var malformedNamePosition = false;
        string? version = null, page = null;
        string? scalar = null;
        var valueRead = false;
        string? rawCode;
        var count = 0;
        while ((rawCode = reader.ReadLine()) is not null)
        {
            var rawValue = reader.ReadLine() ?? throw new FormatException("Truncated DXF group pair.");
            if (++count > 250_000)
                throw new ArgumentException("Too many DXF groups.");
            if (!int.TryParse(rawCode.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                throw new FormatException($"Invalid DXF group code: {rawCode}");
            if (code == 999) continue; // DXF comments never carry metadata.
            var value = rawValue.Trim();

            if (sectionPending && code == 2)
            {
                if (value.Equals("HEADER", StringComparison.OrdinalIgnoreCase))
                {
                    if (sawHeader || nestedSectionPending || malformedNamePosition)
                        throw new DxfHeaderMetadataException("DXF has a duplicate, nested, or malformed HEADER section.");
                    sawHeader = true;
                    section = "HEADER";
                }
                else
                    section = value.ToUpperInvariant();
                sectionPending = false;
                nestedSectionPending = false;
                continue;
            }

            if (sectionPending) malformedNamePosition = true;
            var inHeader = section == "HEADER";
            if (inHeader && scalar is not null)
            {
                if (!valueRead)
                {
                    var expectedCode = scalar == "$ACADVER" ? 1 : 3;
                    if (code != expectedCode || value.Length is < 1 or > 64 ||
                        value.Any(c => c < 33 || c > 126))
                        throw new DxfHeaderMetadataException($"DXF HEADER {scalar} requires one ASCII value (group {expectedCode}).");
                    if (scalar == "$ACADVER") version = value;
                    else page = value;
                    valueRead = true;
                    continue;
                }
                if (code is not (0 or 9))
                    throw new DxfHeaderMetadataException($"DXF HEADER {scalar} has multiple values.");
                scalar = null;
            }

            if (code == 0 && value.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
            {
                if (inHeader)
                    throw new DxfHeaderMetadataException("DXF HEADER was not closed before another SECTION.");
                nestedSectionPending = section.Length > 0 || sectionPending;
                sectionPending = true;
                malformedNamePosition = false;
                section = "";
                continue;
            }
            if (code == 0 && value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
            {
                section = "";
                sectionPending = false;
                continue;
            }
            if (code == 0 && value.Equals("EOF", StringComparison.OrdinalIgnoreCase))
            {
                if (inHeader)
                    throw new DxfHeaderMetadataException("DXF HEADER was not closed before EOF.");
                break; // The geometry parser still reports unexpected data after EOF.
            }
            if (inHeader && code == 0)
                throw new DxfHeaderMetadataException("DXF HEADER contains an unexpected structural group.");
            if (inHeader && code == 9)
            {
                var key = value.ToUpperInvariant();
                if (key == "$ACADVER" || key == "$DWGCODEPAGE")
                {
                    if (key == "$ACADVER" ? version is not null : page is not null)
                        throw new DxfHeaderMetadataException($"Duplicate DXF HEADER declaration {key}.");
                    scalar = key;
                    valueRead = false;
                }
            }
        }
        if (section == "HEADER")
            throw new DxfHeaderMetadataException("DXF HEADER is not closed.");
        return new(version, page);
    }
}
