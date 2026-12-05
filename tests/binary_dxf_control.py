"""Generate and independently verify an ASCII/binary DXF pair with ezdxf."""
from math import isclose, pi
from pathlib import Path


def build_binary_dxf_pair(directory):
    import ezdxf
    from shapely.geometry import LineString
    from shapely.ops import polygonize

    directory = Path(directory).resolve()
    directory.mkdir(parents=True, exist_ok=True)
    corners = ((0, 0), (100, 0), (100, 80), (0, 80))
    expected_lines = tuple(zip(corners, corners[1:] + corners[:1]))
    doc = ezdxf.new("R2018", units=4)
    model = doc.modelspace()
    for start, end in expected_lines:
        model.add_line(start, end)
    model.add_circle((70, 50), radius=8)
    text = directory / "boundary-ascii.dxf"
    binary = directory / "boundary-binary.dxf"
    doc.saveas(text, fmt="asc")
    doc.saveas(binary, fmt="bin")
    magic = b"AutoCAD Binary DXF\r\n\x1a\x00"
    if text.read_bytes().startswith(magic) or not binary.read_bytes().startswith(magic):
        raise AssertionError("This is not an actual ASCII/binary DXF pair")
    for path in (text, binary):
        decoded = ezdxf.readfile(path)
        entities = list(decoded.modelspace())
        if decoded.dxfversion != "AC1032" or decoded.units != 4 or (
            [item.dxftype() for item in entities] != ["LINE"] * 4 + ["CIRCLE"]
        ):
            raise AssertionError("DXF encoding, revision or entity mismatch")
        if tuple((tuple(item.dxf.start), tuple(item.dxf.end)) for item in entities[:4]) != tuple(
            ((*start, 0), (*end, 0)) for start, end in expected_lines
        ):
            raise AssertionError("DXF edge data changed with encoding")
        circle = entities[-1]
        if tuple(circle.dxf.center) != (70, 50, 0) or circle.dxf.radius != 8:
            raise AssertionError("DXF hole geometry changed with encoding")
        outer, = polygonize(LineString([(x, y) for x, y, _ in (line.dxf.start, line.dxf.end)])
                            for line in entities[:4])
        net = outer.area - pi * circle.dxf.radius ** 2
        if outer.bounds != (0, 0, 100, 80) or not isclose(net, 7798.938070170253, abs_tol=1e-8):
            raise AssertionError("Unexpected independently verified DXF dimensions or area")
    print("Independent ASCII/binary DXF pair PASS: R2018 mm, four edges and one hole", flush=True)
    return text, binary
