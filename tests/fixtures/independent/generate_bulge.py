"""Generate compact, deterministic test geometry; not a production drawing."""
from pathlib import Path


def build():
    pairs = [(0, "SECTION"), (2, "HEADER"), (9, "$ACADVER"), (1, "AC1015"),
             (9, "$INSUNITS"), (70, 4), (0, "ENDSEC"), (0, "SECTION"), (2, "ENTITIES")]

    def lw(layer, vertices, closed):
        pairs.extend([(0, "LWPOLYLINE"), (100, "AcDbEntity"), (8, layer),
                      (100, "AcDbPolyline"), (90, len(vertices)), (70, int(closed))])
        for x, y, b in vertices:
            pairs.extend([(10, x), (20, y), (42, b)])

    def legacy(layer, vertices):
        pairs.extend([(0, "POLYLINE"), (8, layer), (66, 1),
                      (10, 0), (20, 0), (30, 0), (70, 1)])
        for x, y, b in vertices:
            pairs.extend([(0, "VERTEX"), (8, layer), (10, x), (20, y), (30, 0), (42, b), (70, 0)])
        pairs.extend([(0, "SEQEND"), (8, layer)])

    # Opposite winding for nested rings; major arcs on opposite sides of the chord.
    lw("OUTER", [(10, 30, 1), (50, 30, 1)], True)
    legacy("HOLE", [(25, 30, -1), (35, 30, -1)])
    lw("MAJOR", [(70, 30, 2), (90, 30, 0)], False)
    pairs.extend([(0, "LINE"), (8, "MAJOR"), (10, 70), (20, 30), (11, 90), (21, 30)])
    legacy("MIRROR", [(110, 30, -2), (130, 30, 0)])
    pairs.extend([(0, "ENDSEC"), (0, "EOF")])
    return "".join(f"{code}\n{value}\n" for code, value in pairs)


if __name__ == "__main__":
    Path(__file__).with_name("signed-bulge.dxf").write_bytes(build().encode("ascii"))
