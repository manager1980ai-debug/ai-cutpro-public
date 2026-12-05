"""Generate and independently verify the old DXF revision/units boundary."""
from math import isclose, pi
from pathlib import Path

CORNERS = ((0, 0), (100, 0), (100, 80), (0, 80))
EDGES = {frozenset(((*a, 0), (*b, 0)))
         for a, b in zip(CORNERS, CORNERS[1:] + CORNERS[:1])}


def verify_legacy_geometry(path, revision, units):
    import ezdxf
    from shapely.geometry import LineString, Point
    from shapely.ops import polygonize

    doc = ezdxf.readfile(path)
    if doc.dxfversion != revision or doc.units != units:
        raise AssertionError("DXF revision or units mismatch")
    entities = list(doc.modelspace())
    lines = [obj for obj in entities if obj.dxftype() == "LINE"]
    holes = [obj for obj in entities if obj.dxftype() == "CIRCLE"]
    if len(entities) != 5 or len(lines) != 4 or len(holes) != 1:
        raise AssertionError("Expected exactly four LINE and one CIRCLE")
    if {frozenset((tuple(line.dxf.start), tuple(line.dxf.end))) for line in lines} != EDGES:
        raise AssertionError("Exact source endpoints changed")
    hole, = holes
    if tuple(hole.dxf.center) != (70, 50, 0) or hole.dxf.radius != 8:
        raise AssertionError("Exact circular cutout data changed")
    outer, = polygonize(LineString([(x, y) for x, y, _ in (line.dxf.start, line.dxf.end)])
                        for line in lines)
    if outer.bounds != (0, 0, 100, 80) or not outer.contains(Point(70, 50).buffer(8)):
        raise AssertionError("Unexpected layout or hole nesting")
    if not isclose(outer.area - pi * hole.dxf.radius ** 2, 7798.938070170253, abs_tol=1e-8):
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
