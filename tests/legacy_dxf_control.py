"""Generate and independently verify the old DXF revision/units boundary."""
from math import isclose, pi
from pathlib import Path

CORNERS = ((0, 0), (100, 0), (100, 80), (0, 80))
EDGES = {frozenset(((*a, 0), (*b, 0)))
         for a, b in zip(CORNERS, CORNERS[1:] + CORNERS[:1])}


def verify_legacy_geometry(path, revision, units, *, exported=False):
    import ezdxf
    from shapely.geometry import LineString, Point
    from shapely.ops import polygonize

    doc = ezdxf.readfile(path)
    if doc.dxfversion != revision or doc.units != units:
        raise AssertionError("DXF revision or units mismatch")
    entities = list(doc.modelspace())
    lines = [obj for obj in entities if obj.dxftype() == "LINE"]
    if len(lines) != 4 or {frozenset((tuple(line.dxf.start), tuple(line.dxf.end)))
                           for line in lines} != EDGES:
        raise AssertionError("Exact source LINE endpoints changed")
    hole_parts = [obj for obj in entities if obj.dxftype() != "LINE"]
    if not exported:
        if [obj.dxftype() for obj in hole_parts] != ["CIRCLE"]:
            raise AssertionError("Original should contain one CIRCLE")
    else:
        if [obj.dxftype() for obj in hole_parts] != ["ARC"] * 4:
            raise AssertionError("Analytic export should contain exactly four ARC for the hole")
        # Export represents the CIRCLE as exact quarter-arcs. DXF encodes
        # them CCW; a set of quadrants rejects a missing, repeated or reversed
        # arc even if total count, centre and radius all match.
        expected = {(angle, (angle + 90) % 360) for angle in (0, 90, 180, 270)}
        actual = {(arc.dxf.start_angle % 360, arc.dxf.end_angle % 360) for arc in hole_parts}
        if actual != expected:
            raise AssertionError(f"Exact hole quadrants changed: {sorted(actual)}")
    if any(tuple(part.dxf.center) != (70, 50, 0) or part.dxf.radius != 8
           or tuple(part.dxf.extrusion) != (0, 0, 1)
           or part.dxf.get("thickness", 0) != 0 for part in hole_parts):
        raise AssertionError("Exact hole centre, radius, plane or thickness changed")
    outer, = polygonize(LineString([(x, y) for x, y, _ in (line.dxf.start, line.dxf.end)])
                        for line in lines)
    if outer.bounds != (0, 0, 100, 80) or not outer.contains(Point(70, 50).buffer(8)):
        raise AssertionError("Unexpected layout or hole nesting")
    if not isclose(outer.area - pi * hole_parts[0].dxf.radius ** 2, 7798.938070170253, abs_tol=1e-8):
        raise AssertionError("Unexpected independent net area")


def build_legacy_dxf_pair(directory):
    import ezdxf

    directory = Path(directory).resolve()
    directory.mkdir(parents=True, exist_ok=True)
    paths = []
    for version, revision, units in (("R12", "AC1009", 0), ("R2004", "AC1018", 4)):
        doc = ezdxf.new(version, units=units)
        model = doc.modelspace()
        for start, end in zip(CORNERS, CORNERS[1:] + CORNERS[:1]):
            model.add_line(start, end)
        model.add_circle((70, 50), radius=8)
        path = directory / (version.lower() + "-dimensions.dxf")
        doc.saveas(path, fmt="asc")
        header, _ = path.read_bytes().split(b"ENDSEC", 1)
        if (b"$INSUNITS" in header) != (units == 4):
            raise AssertionError("R12 must omit units and R2004 must declare them")
        verify_legacy_geometry(path, revision, units)
        paths.append(path)
    print("Independent legacy DXF pair PASS: R12 unitless, R2004 mm, identical geometry", flush=True)
    return tuple(paths)
