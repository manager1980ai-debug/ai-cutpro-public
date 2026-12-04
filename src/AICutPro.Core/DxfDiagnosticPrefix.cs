using System.Globalization;
using System.Text;

namespace AICutPro.Core;

public sealed record DxfPairStop(int CodeLine, bool MissingValue)
{
    internal string DescribeRu() =>
        $"Строка {CodeLine}: " + (MissingValue
            ? "у кода группы нет строки значения."
            : "нечисловой код группы.") +
        " Текущий объект и всё после остановки не учитываются.";
}

/// <summary>Finds a verified ending boundary before a hard ENTITIES pair failure.</summary>
internal static class DxfDiagnosticPrefix
{
    internal sealed record Snapshot(string Text, DxfPairStop Stop);

    internal static Snapshot Capture(string text)
    {
        using var reader = new StringReader(text);
        var prefix = new StringBuilder();
        var section = "";
        var waitingName = false;
        var headerSeen = false;
        var headerClosed = false;
        var entitiesSeen = false;
        var activeEntity = "";
        var inPolyline = false;
        var safeEnd = -1;
        var groups = 0;
        bool inEntities() => section == "ENTITIES";
        static FormatException NotEligible() => new(
            "No confirmed diagnostic DXF prefix before a broken pair in ENTITIES.");

        string? rawCode;
        while ((rawCode = reader.ReadLine()) is not null)
        {
            if (++groups > 250_000) throw new ArgumentException("Too many DXF groups.");
            var rawValue = reader.ReadLine();
            if (rawValue is null || !int.TryParse(rawCode.Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var code))
            {
                if (!inEntities() || safeEnd < 0) throw NotEligible();
                prefix.Length = safeEnd;
                // Internal parser framing only. Nothing here is an exported
                // drawing; the public result retains blocking typed audit.
                prefix.Append("0\nENDSEC\n0\nEOF\n");
                return new(prefix.ToString(), new DxfPairStop(groups * 2 - 1, rawValue is null));
            }

            var value = rawValue.Trim().ToUpperInvariant();
            if (code != 999)
            {
                if (waitingName)
                {
                    if (code != 2 || value.Length == 0) throw NotEligible();
                    section = value;
                    waitingName = false;
                    if (section == "HEADER")
                    {
                        if (headerSeen || entitiesSeen) throw NotEligible();
                        headerSeen = true;
                    }
                    if (inEntities())
                    {
                        if (!headerClosed || entitiesSeen) throw NotEligible();
                        entitiesSeen = true;
                    }
                }
                else if (code == 0 && value == "SECTION")
                {
                    if (section.Length != 0) throw NotEligible();
                    waitingName = true;
                }
                else if (code == 0 && value == "ENDSEC")
                {
                    if (section.Length == 0 || inEntities()) throw NotEligible();
                    if (section == "HEADER") headerClosed = true;
                    section = "";
                }
                else if (code == 0 && value == "EOF")
                    throw NotEligible();
                else if (inEntities())
                {
                    if (code == 0)
                    {
                        if (inPolyline && value == "VERTEX" && activeEntity != "SEQEND")
                            activeEntity = value;
                        else if (inPolyline && value == "SEQEND" && activeEntity == "VERTEX")
                            activeEntity = value;
                        else
                        {
                            if (inPolyline && activeEntity != "SEQEND") throw NotEligible();
                            // Compound records other than legacy POLYLINE are
                            // intentionally outside this diagnostic subset.
                            if (value is not ("LINE" or "ARC" or "CIRCLE" or "LWPOLYLINE"
                                or "POLYLINE" or "TEXT" or "MTEXT" or "SPLINE" or "ELLIPSE" or "POINT"))
                                throw NotEligible();
                            if (activeEntity.Length != 0) safeEnd = prefix.Length;
                            activeEntity = value;
                            inPolyline = value == "POLYLINE";
                        }
                    }
                    else if (activeEntity.Length == 0)
                        throw NotEligible();
                }
                else if (section.Length == 0)
                    throw NotEligible();
            }
            prefix.Append(rawCode).Append('\n').Append(rawValue).Append('\n');
        }
        throw NotEligible();
    }
}
