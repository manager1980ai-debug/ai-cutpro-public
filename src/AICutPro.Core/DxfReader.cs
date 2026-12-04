using System.Globalization;

namespace AICutPro.Core;

public readonly record struct Point2(double X, double Y);
public abstract record DxfShape(string Layer);
public sealed record DxfLine(string Layer, Point2 Start, Point2 End) : DxfShape(Layer);
public sealed record DxfCircle(string Layer, Point2 Center, double Radius) : DxfShape(Layer);
public sealed record DxfArc(string Layer, Point2 Center, double Radius, double StartDeg, double EndDeg) : DxfShape(Layer);
public sealed record DxfPolyline(string Layer, IReadOnlyList<Point2> Vertices, bool Closed) : DxfShape(Layer);
internal enum DxfReadIssueKind { UnsupportedEntity, InvalidNumericGroup, UnsupportedSpatialGeometry, UnsupportedPolylineWidth }

internal sealed record DxfReadIssue(DxfReadIssueKind Kind, int FirstEntityRecordLine);

internal enum DxfMetadataIssue { UnknownRevision, EncodingDeclarationMismatch }

public sealed record DxfImportResult(IReadOnlyList<DxfShape> Shapes, IReadOnlyList<string> Warnings, int? InsUnits)
{
    public DxfReadAudit? ReadAudit { get; init; }
    // Typed provenance keyed by the exact parser warning, not by substrings
    // of layer names or file-controlled values. Read-only across snapshots.
    internal IReadOnlyDictionary<string, DxfReadIssue>? ReadIssues { get; init; }
    internal IReadOnlyDictionary<string, DxfMetadataIssue>? MetadataIssues { get; init; }
}

/// <summary>Counts observed in the scanned portion only; no repair or inferred entities.</summary>
public sealed record DxfReadAudit(int PreviewEntities, int SkippedEntities, bool StructureUncertain)
{
    public DxfPairStop? PairStop { get; init; }
    public bool MetadataReviewRequired { get; init; }
    public bool HasGeometryOmissions => SkippedEntities > 0 || StructureUncertain || PairStop is not null;
    public bool DiagnosticOnly => HasGeometryOmissions || MetadataReviewRequired;
    public string DiagnosticBlockRu => MetadataReviewRequired && !HasGeometryOmissions
        ? "Метаданные DXF не подтверждены; доступна только диагностика."
        : "Неполный DXF доступен только для диагностики.";

    public string DescribeRu() =>
        $"Объектов для просмотра: {PreviewEntities}; пропущено: {SkippedEntities}. " +
        (StructureUncertain ? "Структура файла не подтверждена; число отсутствующих объектов неизвестно. " : "") +
        (PairStop is null ? "" : PairStop.DescribeRu() + " ") +
        (MetadataReviewRequired ? "Версия или кодировка DXF требует подтверждения исходным файлом. " : "") +
        "Только диагностика. Редактирование, экспорт и резка запрещены.";
}

internal sealed class DxfUnitMetadataException(string message) : FormatException(message);

/// <summary>
/// Strict, read-only ASCII DXF entity preview parser. No CAM toolpaths, nesting, or machine commands.
/// Accepts LINE, CIRCLE, ARC and straight LWPOLYLINE in ENTITIES only.
/// </summary>
public static class DxfReader
{
    private readonly record struct Pair(int Code, string Value);
    private sealed class EntityNumericGroupException(string message) : FormatException(message);
    private static double Number(Pair pair)
    {
        if (!double.TryParse(pair.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            throw new EntityNumericGroupException($"Invalid DXF number for group {pair.Code}: {pair.Value}");
        return value;
    }
    private static double Required(IReadOnlyList<Pair> fields, int code)
    {
        // Scalar entity coordinates and radii must not silently choose the
        // first of two conflicting DXF groups. Repeated vertex codes in
        // LWPOLYLINE are parsed separately and are unaffected.
        var found = false;
        var value = 0d;
        foreach (var p in fields)
            if (p.Code == code)
            {
                if (found)
                    throw new EntityNumericGroupException($"Duplicate DXF scalar group {code}");
                value = Number(p);
                found = true;
            }
        if (!found) throw new EntityNumericGroupException($"Missing required DXF group {code}");
        return value;
    }
    private static int Integer(IReadOnlyList<Pair> fields, int code, int fallback = 0)
    {
        var found = false;
        var result = fallback;
        foreach (var p in fields)
            if (p.Code == code)
            {
                if (found)
                    throw new EntityNumericGroupException($"Duplicate DXF integer group {code}");
                if (!int.TryParse(p.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
                    throw new EntityNumericGroupException($"Invalid DXF integer group {code}");
                found = true;
            }
        return result;
    }

    // DXF group 67: omitted/0 means model space; 1 means paper space.
    // 410, when present, names the layout. Refuse conflicting or duplicate
    // metadata rather than interpreting paper geometry as a model part.
    private static bool IsPaperSpace(IReadOnlyList<Pair> fields)
    {
        var flag = Integer(fields, 67, -1);
        var hasFlag = fields.Any(p => p.Code == 67);
        if (hasFlag && flag is not (0 or 1))
            throw new FormatException("Invalid DXF layout flag (group 67).");
        string? layout = null;
        foreach (var p in fields)
        {
            if (p.Code != 410) continue;
            if (layout is not null || p.Value.Length == 0)
                throw new FormatException("Duplicate or empty DXF layout name (group 410).");
            layout = p.Value;
        }
        if (layout is null) return flag == 1;
        var paper = !layout.Equals("Model", StringComparison.OrdinalIgnoreCase);
        if (hasFlag && paper != (flag == 1))
            throw new FormatException("Conflicting DXF layout metadata (groups 67 and 410).");
        return paper;
    }

    public static DxfImportResult Parse(string asciiDxf)
    {
        ArgumentNullException.ThrowIfNull(asciiDxf);
        if (asciiDxf.Length > 8_000_000) throw new ArgumentException("DXF input exceeds preview size limit.");
        using var reader = new StringReader(asciiDxf);
        var pairs = new List<Pair>();
        string? codeLine;
        while ((codeLine = reader.ReadLine()) != null)
        {
            var valueLine = reader.ReadLine() ?? throw new FormatException("Truncated DXF pair");
            if (!int.TryParse(codeLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int code))
                throw new FormatException($"Invalid DXF group code: {codeLine}");
            pairs.Add(new Pair(code, valueLine.Trim()));
            if (pairs.Count > 250_000) throw new ArgumentException("Too many DXF groups.");
        }

        var shapes = new List<DxfShape>();
        var warnings = new List<string>();
        var readIssues = new Dictionary<string, DxfReadIssue>(StringComparer.Ordinal);
        void WarnAboutReadIssue(DxfReadIssueKind kind, string message, int entityRecordLine)
        {
            warnings.Add(message);
            readIssues.TryAdd(message, new DxfReadIssue(kind, entityRecordLine));
        }
        string section = "";
        string? pendingSection = null;
        int? units = null;
        var sawEof = false;
        var entitiesSectionCount = 0;
        var encounteredEntities = 0;
        bool structureUncertain = false;
        bool orphanReported = false;
        void StructureWarning(string message)
        {
            warnings.Add(message);
            structureUncertain = true;
        }
        for (int i = 0; i < pairs.Count;)
        {
            var p = pairs[i];
            if (sawEof)
            {
                StructureWarning("DXF contains data after EOF.");
                break;
            }
            if (p.Code == 0 && p.Value.Equals("EOF", StringComparison.OrdinalIgnoreCase))
            {
                sawEof = true;
                if (section.Length > 0 || pendingSection is not null)
                    StructureWarning("DXF EOF occurs before ENDSEC.");
                i++;
                continue;
            }
            if (p.Code == 0 && p.Value.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
            {
                if (section.Length > 0 || pendingSection is not null)
                    StructureWarning("DXF contains a nested or malformed SECTION.");
                pendingSection = "yes";
                section = "";
                i++;
                continue;
            }
            if (pendingSection != null && p.Code == 2)
            {
                section = p.Value.ToUpperInvariant();
                pendingSection = null;
                if (section == "ENTITIES" && ++entitiesSectionCount > 1)
                    StructureWarning("DXF contains multiple ENTITIES sections.");
                i++;
                continue;
            }
            if (p.Code == 0 && p.Value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
            {
                if (section.Length == 0 || pendingSection is not null)
                    StructureWarning("DXF ENDSEC has no matching SECTION.");
                section = "";
                pendingSection = null;
                i++;
                continue;
            }
            if (section == "HEADER" && p.Code == 9 && p.Value.Equals("$INSUNITS", StringComparison.OrdinalIgnoreCase))
            {
                if (units.HasValue)
                    throw new DxfUnitMetadataException("Duplicate DXF $INSUNITS declaration; the drawing scale cannot be verified.");
                int valueIndex = i + 1;
                while (valueIndex < pairs.Count && pairs[valueIndex].Code == 999)
                    valueIndex++;
                if (valueIndex >= pairs.Count || pairs[valueIndex].Code != 70 ||
                    !short.TryParse(pairs[valueIndex].Value, NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var unitValue) || unitValue < 0)
                    throw new DxfUnitMetadataException("DXF $INSUNITS must contain exactly one nonnegative integer (group 70).");
                int afterValue = valueIndex + 1;
                while (afterValue < pairs.Count && pairs[afterValue].Code == 999)
                    afterValue++;
                if (afterValue < pairs.Count && pairs[afterValue].Code is not (0 or 9))
                    throw new DxfUnitMetadataException("DXF $INSUNITS has an unexpected extra value or group.");
                units = unitValue;
                i = afterValue;
                continue;
            }
            if (section != "ENTITIES" || p.Code != 0) { i++; continue; }
            var type = p.Value.ToUpperInvariant();
            int entityRecordLine = i * 2 + 1; // physical line of group 0, not a coordinate or guessed bad field
            i++;
            var fields = new List<Pair>();
            while (i < pairs.Count && pairs[i].Code != 0) fields.Add(pairs[i++]);
            if (type is "ENDSEC" or "EOF") continue;
            if (type is "VERTEX" or "SEQEND")
            {
                // Legacy subrecords already consumed by their parent are not
                // independent entities. Orphan ones make the inventory uncertain.
                if (!orphanReported)
                {
                    StructureWarning("DXF contains orphan POLYLINE subrecords.");
                    orphanReported = true;
                }
                continue;
            }
            encounteredEntities++;
            bool excludeFromModel;
            try
            {
                excludeFromModel = IsPaperSpace(fields);
                if (excludeFromModel && warnings.Count < 100)
                    warnings.Add($"Paper-space entity {type} excluded from DXF model geometry.");
            }
            catch (FormatException ex)
            {
                excludeFromModel = true;
                StructureWarning($"Entity {type} skipped: {ex.Message}");
            }
            if (excludeFromModel)
            {
                // Consume paper-space POLYLINE children as part of the one
                // skipped parent, never expose them as model-space vertices.
                if (type == "POLYLINE")
                {
                    bool ended = false;
                    while (i < pairs.Count && pairs[i].Code == 0)
                    {
                        var child = pairs[i].Value.ToUpperInvariant();
                        if (child is not ("VERTEX" or "SEQEND")) break;
                        i++;
                        while (i < pairs.Count && pairs[i].Code != 0) i++;
                        if (child == "SEQEND") { ended = true; break; }
                    }
                    if (!ended)
                        StructureWarning("Excluded DXF POLYLINE has no SEQEND terminator.");
                }
                continue;
            }
            // Legacy R12 POLYLINE consists of a header followed by VERTEX
            // entities and a mandatory SEQEND terminator. Fail closed on
            // 3D, fitted, mesh and polyface variants.
            if (type == "POLYLINE")
            {
                try
                {
                    var flags=Integer(fields,70);
                    if ((flags & ~1)!=0 ||
                        fields.Any(x=>x.Code is 38 or 39 or 30 or 40 or 41 &&
                                      Math.Abs(Number(x))>1e-12) ||
                        fields.Any(x=>x.Code is 210 or 220 or 230))
                        throw new FormatException("Unsupported legacy POLYLINE flags, width, or 3D geometry.");
                    var legacyLayer=fields.FirstOrDefault(x=>x.Code==8).Value ?? "0";
                    var vertices=new List<Point2>();
                    var bulges=new List<double>();
                    var terminated=false;
                    while (i<pairs.Count && pairs[i].Code==0)
                    {
                        var itemType=pairs[i].Value.ToUpperInvariant();
                        if (itemType=="SEQEND")
                        {
                            i++;
                            var terminatorFields = new List<Pair>();
                            while(i<pairs.Count && pairs[i].Code!=0)
                                terminatorFields.Add(pairs[i++]);
                            if (IsPaperSpace(terminatorFields))
                                throw new FormatException("Model-space POLYLINE has a paper-space SEQEND.");
                            terminated=true;
                            break;
                        }
                        if (itemType!="VERTEX") break;
                        i++;
                        var vertexFields=new List<Pair>();
                        while(i<pairs.Count && pairs[i].Code!=0)
                            vertexFields.Add(pairs[i++]);
                        if (IsPaperSpace(vertexFields))
                            throw new FormatException("Model-space POLYLINE has a paper-space VERTEX.");
                        if (vertexFields.Any(x=>x.Code is 30 or 39 or 40 or 41 &&
                                                Math.Abs(Number(x))>1e-12) ||
                            vertexFields.Any(x=>x.Code is 210 or 220 or 230) ||
                            Integer(vertexFields,70)!=0)
                            throw new FormatException("Unsupported legacy 3D, width, or fitted VERTEX.");
                        vertices.Add(new Point2(
                            Required(vertexFields,10),Required(vertexFields,20)));
                        // A legacy vertex has one scalar bulge: never silently
                        // choose the first of two conflicting curvature values.
                        var vertexBulges=vertexFields.Where(x=>x.Code==42).ToArray();
                        if(vertexBulges.Length>1)
                            throw new FormatException("Duplicate legacy VERTEX bulge.");
                        bulges.Add(vertexBulges.Length==0?0:Number(vertexBulges[0]));
                        if(vertices.Count>10000)
                            throw new FormatException("Too many legacy POLYLINE vertices.");
                    }
                    if(!terminated||vertices.Count<2)
                        throw new FormatException("Unterminated or degenerate legacy POLYLINE.");
                    var closed=(flags&1)!=0;
                    if(bulges.Any(b=>Math.Abs(b)>1e-12))
                    {
                        var curved=new DxfBulgedPolyline(legacyLayer,vertices,bulges,closed);
                        DxfBulgePreview.Build(curved);
                        shapes.Add(curved);
                        warnings.Add("Legacy bulged POLYLINE is preview-only: CAD/CAM not certified.");
                    }
                    else shapes.Add(new DxfPolyline(legacyLayer,vertices,closed));
                }
                catch(Exception ex) when (ex is FormatException or ArgumentException)
                {
                    string warning = $"Legacy POLYLINE skipped: {ex.Message}";
                    if (ex is EntityNumericGroupException)
                        WarnAboutReadIssue(DxfReadIssueKind.InvalidNumericGroup, warning, entityRecordLine);
                    else
                        warnings.Add(warning);
                }
                continue;
            }

            if (type is not ("LINE" or "CIRCLE" or "ARC" or "LWPOLYLINE"))
            {
                if (warnings.Count < 100)
                    WarnAboutReadIssue(DxfReadIssueKind.UnsupportedEntity, $"Unsupported entity {type} skipped", entityRecordLine);
                continue;
            }

            var layer = fields.FirstOrDefault(x => x.Code == 8).Value ?? "0";
            try
            {
                // Autodesk's arbitrary axis algorithm gives OCS axes (-X,+Y,-Z)
                // for normal (0,0,-1). An unparameterized flat CIRCLE needs only
                // its centre reflected in X. ARC still needs direction/source
                // endpoint semantics and remains unsupported for -Z.
                var hasExtrusion = fields.Any(x => x.Code is 210 or 220 or 230);
                bool identityPlanarOcs = false, reflectedCircleOcs = false;
                if (hasExtrusion)
                {
                    var normalX = Required(fields, 210);
                    var normalY = Required(fields, 220);
                    var normalZ = Required(fields, 230);
                    identityPlanarOcs = normalX == 0 && normalY == 0 && normalZ == 1;
                    reflectedCircleOcs = type == "CIRCLE" && normalX == 0 && normalY == 0 && normalZ == -1;
                }
                // A flat LINE already stores WCS endpoints; for a +Z
                // LWPOLYLINE, OCS coordinates equal WCS. Admit these newly
                // supported explicit forms only when they lose no Z or width.
                var identityLineOrPolyline = identityPlanarOcs && (type is "LINE" or "LWPOLYLINE");
                var strictPlanar = reflectedCircleOcs || identityLineOrPolyline;
                if (strictPlanar)
                    foreach (var group in new[] { 30, 31, 38, 39, 43 })
                        if (fields.Any(x => x.Code == group))
                            _ = Required(fields, group); // validate uniqueness before accepting
                var spatialTolerance = strictPlanar ? 0 : 1e-12;
                if (fields.Any(x => x.Code is 38 or 39 or 30 or 31 &&
                                     Math.Abs(Number(x)) > spatialTolerance) ||
                    (hasExtrusion && !identityPlanarOcs && !reflectedCircleOcs))
                {
                    WarnAboutReadIssue(DxfReadIssueKind.UnsupportedSpatialGeometry,
                        $"Entity {type} with elevation/extrusion is unsupported", entityRecordLine);
                    continue;
                }
                if (type == "LWPOLYLINE" && fields.Any(x =>
                    x.Code is 40 or 41 or 43 && Math.Abs(Number(x)) > (identityLineOrPolyline ? 0 : 1e-12)))
                {
                    WarnAboutReadIssue(DxfReadIssueKind.UnsupportedPolylineWidth,
                        "Entity LWPOLYLINE with nonzero width is unsupported", entityRecordLine);
                    continue;
                }
                switch (type)
                {
                    case "LINE":
                        shapes.Add(new DxfLine(layer,
                            new Point2(Required(fields, 10), Required(fields, 20)),
                            new Point2(Required(fields, 11), Required(fields, 21))));
                        break;
                    case "CIRCLE":
                        var r = Required(fields, 40);
                        if (r <= 0) throw new FormatException("Circle radius must be positive");
                        var centerX = Required(fields, 10);
                        shapes.Add(new DxfCircle(layer, new Point2(reflectedCircleOcs ? -centerX : centerX, Required(fields, 20)), r));
                        break;
                    case "ARC":
                        var arcRadius = Required(fields, 40);
                        var startDeg = Required(fields, 50);
                        var endDeg = Required(fields, 51);
                        if (arcRadius <= 0 || Math.Abs(startDeg) > 1_000_000 || Math.Abs(endDeg) > 1_000_000)
                            throw new FormatException("ARC radius/angles out of range");
                        if (Math.Abs(startDeg - endDeg) < 1e-9)
                            throw new FormatException("Zero-sweep ARC must be verified");
                        shapes.Add(new DxfArc(layer, new Point2(Required(fields, 10), Required(fields, 20)), arcRadius, startDeg, endDeg));
                        break;
                    case "LWPOLYLINE":
                        var vertices = new List<Point2>();
                        var bulges = new List<double>();
                        double? x = null;
                        double? y = null;
                        double bulge = 0;
                        bool bulgeSeen = false;
                        void FinishVertex()
                        {
                            if (x is null || y is null) throw new FormatException("Polyline vertex missing coordinate");
                            vertices.Add(new Point2(x.Value, y.Value));
                            bulges.Add(bulge);
                            x = null; y = null; bulge = 0; bulgeSeen = false;
                        }
                        foreach (var field in fields)
                        {
                            if (field.Code == 10)
                            {
                                if (x is not null) FinishVertex();
                                x = Number(field);
                            }
                            else if (field.Code == 20)
                            {
                                if (x is null || y is not null) throw new FormatException("Polyline Y out of sequence");
                                y = Number(field);
                            }
                            else if (field.Code == 42)
                            {
                                if (x is null || y is null) throw new FormatException("Polyline bulge before vertex");
                                if (bulgeSeen) throw new FormatException("Duplicate LWPOLYLINE vertex bulge.");
                                bulge = Number(field);
                                bulgeSeen = true;
                            }
                        }
                        if (x is not null) FinishVertex();
                        if (vertices.Count < 2) throw new FormatException("Invalid polyline vertices");
                        var count = Integer(fields, 90, vertices.Count);
                        if (count != vertices.Count) throw new FormatException("Polyline vertex count mismatch");
                        // PLINEGEN (128) controls only linetype rendering.
                        // Preserve the actual closed bit and reject unknown flags.
                        var polylineFlags = Integer(fields, 70);
                        if ((polylineFlags & ~(1 | 128)) != 0)
                            throw new FormatException("Unsupported LWPOLYLINE flags.");
                        var closed = (polylineFlags & 1) != 0;
                        if (bulges.Any(b => Math.Abs(b) > 1e-12))
                        {
                            var curved = new DxfBulgedPolyline(layer, vertices, bulges, closed);
                            DxfBulgePreview.Build(curved); // reject malformed data before exposing preview
                            shapes.Add(curved);
                            warnings.Add("Bulged LWPOLYLINE is preview-only: CAD/CAM geometry is not yet certified.");
                        }
                        else shapes.Add(new DxfPolyline(layer, vertices, closed));
                        break;
                }
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                string warning = $"Entity {type} skipped: {ex.Message}";
                if (ex is EntityNumericGroupException)
                    WarnAboutReadIssue(DxfReadIssueKind.InvalidNumericGroup, warning, entityRecordLine);
                else
                    warnings.Add(warning);
            }
            if (shapes.Count > 10000) throw new ArgumentException("Too many shapes for preview.");
        }
        // An unfinished HEADER/ENTITIES section must never be accepted for
        // topology-sensitive editing or manufacturing preflight. Keep parsed
        // entities visible for diagnosis, but attach a blocking warning.
        if (pendingSection is not null || section.Length > 0)
            StructureWarning("DXF contains an unterminated or malformed SECTION.");
        // Reaching the end of the input is not equivalent to an explicit
        // DXF EOF marker. A truncated file may contain apparently valid
        // closed geometry but must remain diagnostic-only.
        if (!sawEof)
            StructureWarning("DXF is missing its mandatory EOF marker.");
        if (units != 4)
            warnings.Add(units == null || units == 0
                ? "DXF unit is unspecified. Confirm units before importing into millimetre jobs."
                : $"DXF $INSUNITS={units}. Only millimetres (4) may be used in cutting jobs without conversion.");
        return new(shapes, warnings, units)
        {
            ReadAudit = new DxfReadAudit(shapes.Count, encounteredEntities - shapes.Count,
                                         structureUncertain || entitiesSectionCount != 1),
            ReadIssues = readIssues.Count == 0 ? null
                : new System.Collections.ObjectModel.ReadOnlyDictionary<string, DxfReadIssue>(readIssues)
        };
    }
}
