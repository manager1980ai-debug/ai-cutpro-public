"""Independent parser and topology audit for licensed external DXF examples.

CADCraft samples and flat fabrication examples are not industrial qualification.
Intentionally do not manufacture, repair or export a cutting program.
"""
import collections
import hashlib
import json
import math
import os
import pathlib

import ezdxf

ROOT = pathlib.Path(__file__).resolve().parent / "fixtures"
FIXTURES = {
    "cadcraft-sample-bracket.dxf": {
        "blob_sha1": "873791200e59035a0fc333072fe301495f7bcfd7",
        "types": {
            "LWPOLYLINE": 6, "CIRCLE": 7, "LINE": 16,
            "HATCH": 4, "DIMENSION": 6, "TEXT": 6, "MTEXT": 1,
        },
    },
    "cadcraft-sample-floorplan.dxf": {
        "blob_sha1": "9fcb53564f6b973eda34f9dd86ccd662489803bd",
        "types": {
            "LWPOLYLINE": 4, "LINE": 7, "ARC": 1,
            "TEXT": 2, "DIMENSION": 1, "CIRCLE": 1,
        },
    },
}


def verify_external_examples():
    for name, expected in FIXTURES.items():
        path = ROOT / name
        data = path.read_bytes()
        fingerprint = hashlib.sha1(
            b"blob " + str(len(data)).encode("ascii") + b"\0" + data
        ).hexdigest()
        if fingerprint != expected["blob_sha1"]:
            raise AssertionError(f"{name}: licensed source fixture changed")
        drawing = ezdxf.readfile(path)
        if drawing.dxfversion != "AC1032" or drawing.header.get("$INSUNITS") != 1:
            raise AssertionError(f"{name}: unexpected DXF version or inch units")
        model = list(drawing.modelspace())
        inventory = dict(collections.Counter(entity.dxftype() for entity in model))
        if inventory != expected["types"]:
            raise AssertionError(
                f"{name}: independent DXF entity inventory changed: {inventory}"
            )
        simple_count = 0
        for entity in model:
            t = entity.dxftype()
            if t == "LINE":
                coords = [*entity.dxf.start, *entity.dxf.end]
            elif t == "CIRCLE":
                coords = [*entity.dxf.center, entity.dxf.radius]
                if entity.dxf.radius <= 0:
                    raise AssertionError(f"{name}: invalid circle radius")
            elif t == "ARC":
                coords = [
                    *entity.dxf.center, entity.dxf.radius,
                    entity.dxf.start_angle, entity.dxf.end_angle,
                ]
                if entity.dxf.radius <= 0:
                    raise AssertionError(f"{name}: invalid arc radius")
            else:
                continue  # Complex/annotation entities are NOT cut geometry.
            if not all(math.isfinite(v) for v in coords):
                raise AssertionError(f"{name}: nonfinite {t} geometry")
            simple_count += 1
        print(
            f"{name}: external ezdxf read PASS; {len(model)} entities; "
            f"{simple_count} elementary shapes; R2018/inch units; "
            "unsupported CAD/CAM entities remain BLOCKED"
        )


def verify_manufacturing_examples():
    from ezdxf import bbox
    examples = {
        "Bottom_Plate_240mm_240mm.dxf": ("adbf15cc76aeef0c4705751a1624ed7e1e05cad4", {"LINE":178,"ARC":56,"CIRCLE":132}, 240, 240),
        "PC_Plate_117mm_122mm.dxf": ("d760aad15a1b0a794500dc936bec353ed20b8fc1", {"LINE":60,"CIRCLE":72}, 117, 122),
        "Top_Plate_240mm_240mm.dxf": ("0742978c71c30349faa752b62d7452102cffc969", {"LINE":96,"ARC":32,"CIRCLE":64}, 240, 240),
    }
    for name, (sha, inventory, width, height) in examples.items():
        path = ROOT / "lgdxrobot2" / name
        data = path.read_bytes()
        assert hashlib.sha1(b"blob " + str(len(data)).encode("ascii") + b"\0" + data).hexdigest() == sha, name
        drawing = ezdxf.readfile(path)
        # ezdxf upgrades R13/R14 documents to R2000 in memory.
        # Verify the source version independently before that normalization.
        from ezdxf.lldxf.validator import dxf_info
        with path.open("rt", encoding="ascii") as source:
            info = dxf_info(source)
        assert info.version == "AC1014", (name, info.version)
        assert drawing.dxfversion in ("AC1014", "AC1015"), (name, drawing.dxfversion)
        assert drawing.header.get("$INSUNITS") == 4, (name, drawing.header.get("$INSUNITS"))
        print(f"{name}: source {info.version}, ezdxf loaded {drawing.dxfversion}, mm")
        model = list(drawing.modelspace())
        assert dict(collections.Counter(e.dxftype() for e in model)) == inventory, name
        # Independently classify the original 3D export, not the core preview.
        expected_xy = {"Bottom_Plate_240mm_240mm.dxf": 122,
                       "PC_Plate_117mm_122mm.dxf": 44,
                       "Top_Plate_240mm_240mm.dxf": 64}[name]
        def in_xy(entity):
            points = ([entity.dxf.start, entity.dxf.end]
                      if entity.dxftype() == "LINE" else [entity.dxf.center])
            return all(abs(point.z) <= 1e-12 for point in points)
        xy = [entity for entity in model if in_xy(entity)]
        assert len(xy) == expected_xy, (name, len(xy))
        print(f"{name}: independent XY classification: {len(xy)} planar, {len(model)-len(xy)} nonplanar")
        audit_dir = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
        rows = json.loads((audit_dir / (name + ".geometry.json")).read_text(encoding="utf-8-sig"))
        assert len(rows) == len(xy), name
        max_error = 0.0
        for index, (row, entity) in enumerate(zip(rows, xy)):
            kind = entity.dxftype()
            assert row["Type"] == kind and row["Layer"] == entity.dxf.layer, (name, index, "identity")
            if kind == "LINE":
                expected = [entity.dxf.start.x, entity.dxf.start.y,
                            entity.dxf.end.x, entity.dxf.end.y]
            else:
                expected = [entity.dxf.center.x, entity.dxf.center.y, entity.dxf.radius]
                if kind == "ARC":
                    expected.extend([entity.dxf.start_angle, entity.dxf.end_angle])
            assert len(row["Values"]) == len(expected), (name, index)
            for column, (actual, reference) in enumerate(zip(row["Values"], expected)):
                error = abs(actual - reference)
                assert math.isfinite(actual) and error <= 1e-8, (name, index, column, actual, reference)
                max_error = max(max_error, error)
            if kind == "ARC":
                actual_sweep = (row["Values"][4] - row["Values"][3]) % 360
                reference_sweep = (expected[4] - expected[3]) % 360
                actual_length = row["Values"][2] * math.radians(actual_sweep)
                reference_length = expected[2] * math.radians(reference_sweep)
                assert abs(actual_length - reference_length) <= 1e-7, (name, index, "arc length")
        print(f"{name}: independent per-entity coordinate/radius/angle audit PASS; "
              f"{len(rows)} shapes; max parameter difference {max_error:.12g}")
        # Independently reconstruct XY edges using ezdxf and GEOS.
        # Snap endpoints at the declared join tolerance; never repair or
        # silently drop dangling/duplicate edges in order to pass.
        from shapely.geometry import LineString
        from shapely.ops import polygonize_full
        from ezdxf import path as dxfpath
        lines = []
        for entity in xy:
            if entity.dxftype() == "LINE":
                pts = [entity.dxf.start, entity.dxf.end]
            else:
                pts = list(dxfpath.make_path(entity).flattening(0.0001, segments=8))
            coords = [(round(v.x, 4), round(v.y, 4)) for v in pts]
            lines.append(LineString(coords))
        polygons, cuts, dangles, invalid = polygonize_full(lines)
        core = json.loads((audit_dir / (name + ".topology.json")).read_text(encoding="utf-8-sig"))
        print(f"{name}: independent topology observation: GEOS faces={len(polygons.geoms)}, "
              f"cuts={len(cuts.geoms)}, dangles={len(dangles.geoms)}, invalid={len(invalid.geoms)}; "
              f"core complete={core['Complete']}, valid={core['IsValid']}, rings={len(core['Rings'])}, "
              f"issues={core['Warnings'] + core['Issues']}")
        # Exploratory observation only: the source remains a rejected 3D
        # export. Do not equate polygonized faces with material net area.
        bounds = bbox.extents(model, fast=False)
        dimensions = sorted([bounds.size.x, bounds.size.y])
        assert all(math.isfinite(v) and v > 0 for v in dimensions), name
        assert all(abs(a-b) <= 1e-6 for a,b in zip(dimensions, sorted([width,height]))), (name, dimensions)
        # Nominal plate dimensions are documented in the upstream filenames;
        # report measured extents without assuming exact nominal equality.
        print(f"{name}: independent manufacturing DXF audit PASS; "
              f"{len(model)} entities; bounds {dimensions}; nominal {width} x {height} mm")
        for entity in model:
            if entity.dxftype() in ("ARC", "CIRCLE"):
                assert math.isfinite(entity.dxf.radius) and entity.dxf.radius > 0, name


def verify_flat_fabrication_examples():
    """Compare original LINE graphs against the analytical preview; no snapping."""
    from collections import Counter
    from shapely.geometry import LineString, Polygon
    from shapely.ops import polygonize_full

    fixtures = (
        ("generate.dxf", "68d3f17e1c2d804f6e3e90ce910d5d32550a19cfd0d7bec38c18fd2ce2447d76", 510, 9, 11),
        ("examples_flattened.dxf", "7a052036a4f1f4c94dca0135ba8d186b3a6dc28214b3f73adc162c4641ace74c", 434, 10, 11),
    )
    audit_dir = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    for name, sha256, edge_count, parts, holes in fixtures:
        source = ROOT / "openscad-lasercut" / name
        assert hashlib.sha256(source.read_bytes()).hexdigest() == sha256, name
        drawing = ezdxf.readfile(source)
        assert not any(line.strip() in (b"HEADER", b"$INSUNITS")
                       for line in source.read_bytes().splitlines()), name
        model = list(drawing.modelspace())
        assert len(model) == edge_count, name
        edges = []
        for entity in model:
            assert entity.dxftype() == "LINE", name
            start, end = entity.dxf.start, entity.dxf.end
            assert start.z == end.z == 0, name
            edges.append(LineString([(start.x, start.y), (end.x, end.y)]))
        faces, cuts, dangles, invalid = polygonize_full(edges)
        assert all(g.is_empty for g in (cuts, dangles, invalid)), name
        # The same ring can occur as a face exterior and as a hole in a
        # neighbouring face. Deduplicate by its undirected edges, not winding.
        rings = {}
        for face in faces.geoms:
            for ring in (face.exterior, *face.interiors):
                key = frozenset(frozenset((a, b)) for a, b in zip(ring.coords, ring.coords[1:]))
                rings[key] = Polygon(ring)
        polygons = list(rings.values())
        assert all(poly.is_valid for poly in polygons), name
        assert all(a.boundary.disjoint(b.boundary)
                   for i, a in enumerate(polygons) for b in polygons[i+1:]), name
        depths = [sum(other.contains(poly) for other in polygons if other is not poly)
                  for poly in polygons]
        assert Counter(depths) == {0: parts, 1: holes}, name
        net = math.fsum(poly.area * (-1)**depth for poly, depth in zip(polygons, depths))
        core = json.loads((audit_dir / (name + ".flat-topology.json")).read_text(encoding="utf-8-sig"))
        assert Counter(ring["Depth"] for ring in core["Rings"]) == Counter(depths), name
        for depth in (0, 1):
            actual = sorted(ring["AreaMm2"] for ring in core["Rings"] if ring["Depth"] == depth)
            expected = sorted(poly.area for poly, d in zip(polygons, depths) if d == depth)
            assert all(math.isclose(a, e, rel_tol=0, abs_tol=1e-6)
                       for a, e in zip(actual, expected)), (name, depth)
        assert math.isclose(core["NetAreaMm2"], net, rel_tol=0, abs_tol=1e-6), (name, net)
        print(f"{name}: independent flat DXF PASS; {parts} parts, {holes} holes, net {net:.6f}")


def verify_curved_fabrication_examples():
    """Sample true ARC/CIRCLE entities, not cubic path approximations."""
    from collections import Counter
    from shapely.geometry import LineString, Polygon
    from shapely.ops import polygonize_full

    fixtures = (
        ("back-cover-mdf-3mm.dxf", "a7afc464bc97865db84d9e118a5dacb4f8a3ac90ade7ed126ab23d5ac3098fe8",
         {"LINE": 11, "ARC": 3, "CIRCLE": 11}, 12),
        ("faceplate-steel-2mm.dxf", "e8e138a4655322c8ae9d5a9290ea7e995cd9d54af4430dc23ffda47571050641",
         {"LINE": 1042, "ARC": 125, "CIRCLE": 4, "LWPOLYLINE": 314}, 122),
    )
    audit_dir = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    for name, sha256, counts, holes in fixtures:
        source = ROOT / "textime" / name
        assert hashlib.sha256(source.read_bytes()).hexdigest() == sha256, name
        drawing = ezdxf.readfile(source)
        assert drawing.header.get("$INSUNITS") == 4, name
        model = list(drawing.modelspace())
        assert Counter(e.dxftype() for e in model) == counts, name

        def polygonize(sagitta):
            edges = []
            for e in model:
                kind = e.dxftype()
                if kind == "LINE":
                    vertices = [e.dxf.start, e.dxf.end]
                elif kind in ("ARC", "CIRCLE"):
                    vertices = list(e.flattening(sagitta))
                else:
                    assert kind == "LWPOLYLINE" and e.dxf.flags == 128 and not e.has_arc, name
                    vertices = list(e.vertices_in_wcs())
                assert all(abs(v.z) <= 1e-10 for v in vertices), name
                edges.append(LineString([(round(v.x, 6), round(v.y, 6)) for v in vertices]))
            faces, cuts, dangles, invalid = polygonize_full(edges)
            assert all(g.is_empty for g in (cuts, dangles, invalid)), name
            rings = {}
            for face in faces.geoms:
                for ring in (face.exterior, *face.interiors):
                    key = frozenset(frozenset((a, b)) for a, b in zip(ring.coords, ring.coords[1:]))
                    rings[key] = Polygon(ring)
            polygons = list(rings.values())
            assert all(poly.is_valid for poly in polygons), name
            boundaries = [poly.boundary for poly in polygons]
            assert all(a.disjoint(b) for i, a in enumerate(boundaries) for b in boundaries[i+1:]), name
            depths = [sum(other.contains(poly) for other in polygons if other is not poly)
                      for poly in polygons]
            assert Counter(depths) == {0: 1, 1: holes}, name
            return {depth: sorted(poly.area for poly, d in zip(polygons, depths) if d == depth)
                    for depth in (0, 1)}

        coarse, fine = polygonize(0.0001), polygonize(0.00001)
        core = json.loads((audit_dir / (name + ".curved-topology.json")).read_text(encoding="utf-8-sig"))
        assert Counter(ring["Depth"] for ring in core["Rings"]) == {0: 1, 1: holes}, name
        net = lambda areas: math.fsum(areas[0]) - math.fsum(areas[1])
        area_tol = 0.015  # mm²; evaluation tolerance, not a machining tolerance
        fine_error = abs(core["NetAreaMm2"] - net(fine))
        assert fine_error <= area_tol and fine_error < abs(core["NetAreaMm2"] - net(coarse)), name
        for depth in (0, 1):
            actual = sorted(ring["AreaMm2"] for ring in core["Rings"] if ring["Depth"] == depth)
            assert all(math.isclose(a, e, rel_tol=0, abs_tol=area_tol)
                       for a, e in zip(actual, fine[depth])), (name, depth)
        print(f"{name}: independent curved DXF PASS; {holes + 1} rings; net delta {fine_error:.6f} mm²")


def verify_independently_encoded_bulges():
    """Use ezdxf's DXF-to-ARC conversion and GEOS instead of core bulge math."""
    from collections import Counter
    from shapely.geometry import LineString, Polygon
    from shapely.ops import polygonize_full

    name = "signed-bulge.dxf"
    audit_dir = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    drawing = ezdxf.readfile(ROOT / "independent" / name)
    assert drawing.dxfversion == "AC1015" and drawing.units == 4, name
    model = list(drawing.modelspace())
    assert Counter(e.dxftype() for e in model) == {"LWPOLYLINE": 2, "POLYLINE": 2, "LINE": 1}
    expected = {"OUTER": [1, 1], "HOLE": [-1, -1], "MAJOR": [2, 0], "MIRROR": [-2, 0]}
    edges = collections.defaultdict(list)
    for e in model:
        kind, layer = e.dxftype(), e.dxf.layer
        if kind == "LWPOLYLINE":
            actual = [b for (b,) in e.get_points("b")]
        elif kind == "POLYLINE":
            actual = [v.dxf.bulge for v in e.vertices]
        else:
            actual = None
        if actual is not None:
            assert actual == expected[layer], (layer, actual)
        for seg in ([e] if kind == "LINE" else e.virtual_entities()):
            if seg.dxftype() == "LINE":
                pts = [seg.dxf.start, seg.dxf.end]
            else:
                assert seg.dxftype() == "ARC" and abs(seg.dxf.center.z) < 1e-10
                pts = list(seg.flattening(0.00000025))
            # Remove independent trig roundoff, not CAD endpoint gaps.
            edges[layer].append(LineString([(round(p.x, 9), round(p.y, 9)) for p in pts]))
    polygons = {}
    for layer, lines in edges.items():
        faces, cuts, dangles, invalid = polygonize_full(lines)
        assert all(g.is_empty for g in (cuts, dangles, invalid)) and len(faces.geoms) == 1, layer
        polygons[layer] = Polygon(faces.geoms[0].exterior)
        assert polygons[layer].is_valid, layer
    assert polygons["OUTER"].contains(polygons["HOLE"])
    assert polygons["MAJOR"].bounds[1] < 30 and abs(polygons["MAJOR"].bounds[3] - 30) < 1e-8
    assert polygons["MIRROR"].bounds[3] > 30 and abs(polygons["MIRROR"].bounds[1] - 30) < 1e-8
    pairs = [(a, b) for i, a in enumerate(polygons) for b in list(polygons)[i+1:]]
    assert all(polygons[a].boundary.disjoint(polygons[b].boundary) for a, b in pairs)
    depths = {layer: sum(other.contains(poly) for other in polygons.values() if other is not poly)
              for layer, poly in polygons.items()}
    assert depths == {"OUTER": 0, "HOLE": 1, "MAJOR": 0, "MIRROR": 0}
    core = json.loads((audit_dir / "signed-bulge.topology.json").read_text(encoding="utf-8-sig"))
    assert Counter(r["Depth"] for r in core["Rings"]) == {0: 3, 1: 1}, name
    for depth in (0, 1):
        a = sorted(r["AreaMm2"] for r in core["Rings"] if r["Depth"] == depth)
        b = sorted(p.area for layer, p in polygons.items() if depths[layer] == depth)
        assert all(abs(x-y) < 0.0001 for x, y in zip(a, b)), (depth, a, b)
    net = math.fsum(p.area * (-1)**depths[layer] for layer, p in polygons.items())
    delta = abs(net - core["NetAreaMm2"])
    assert delta < 0.0001, (name, delta)
    print(f"{name}: independent signed bulge PASS; 4 rings and net delta {delta:.8f} mm²")


def verify_foldkb_manufacturing_examples():
    """Compare untouched R14 parts to ezdxf OCS geometry and GEOS rings."""
    from ezdxf.lldxf.validator import dxf_info
    from shapely.geometry import LineString, Polygon
    from shapely.ops import polygonize_full

    rows = (
        ("mid-acrylic.dxf", "1980a91311524f9ebde85d98c5bc1a183ec45e28b25e6170c5a3c116d6f0fdc3",
         10, 2, 4, 13, 2, 10),
        ("foldkb-bottom-plate.dxf", "d33beb9c936d6b710f4164f6bd356b5bc9081dca00a4ee2fa919e968eb882fdf",
         11, 1, 0, 5, 1, 11),
        ("foldkb-switch-plate-left.dxf", "62211223a43455a238e31f5e47cc63fa3738fd314887629e554fac12535852c0",
         10, 40, 0, 5, 1, 49),
    )
    audit_dir = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    for name, fingerprint, circles, polys, positive, negative, parts, holes in rows:
        path = ROOT / "foldkb" / name
        assert hashlib.sha256(path.read_bytes()).hexdigest() == fingerprint, name
        with path.open(encoding="ascii") as source:
            assert dxf_info(source).version == "AC1014", name
        drawing = ezdxf.readfile(path)  # upgrades AC1014 to AC1015 in memory
        model = list(drawing.modelspace())
        assert drawing.units == 4, name
        assert collections.Counter(e.dxftype() for e in model) == {"CIRCLE": circles, "LWPOLYLINE": polys}, name
        polygons, bulges, expected_circles = [], [], []
        for entity in model:
            if entity.dxftype() == "CIRCLE":
                assert tuple(entity.dxf.extrusion) == (0, 0, 1), name
                center = entity.ocs().to_wcs(entity.dxf.center)
                assert center.z == 0, name
                expected_circles.append([center.x, center.y, entity.dxf.radius])
                segments = [entity]
            else:
                assert entity.closed, name
                bulges.extend(b for (b,) in entity.get_points("b"))
                segments = entity.virtual_entities()
            edges = []
            for segment in segments:
                if segment.dxftype() == "LINE":
                    points = [segment.dxf.start, segment.dxf.end]
                else:
                    assert segment.dxftype() in ("ARC", "CIRCLE")
                    points = list(segment.flattening(0.0000005))
                assert all(abs(v.z) < 1e-10 for v in points), name
                edges.append(LineString([(round(v.x, 8), round(v.y, 8)) for v in points]))
            faces, cuts, dangles, invalid = polygonize_full(edges)
            assert all(g.is_empty for g in (cuts, dangles, invalid)) and len(faces.geoms) == 1, name
            polygons.append(Polygon(faces.geoms[0].exterior))
        assert (sum(b > 1e-12 for b in bulges), sum(b < -1e-12 for b in bulges)) == (positive, negative), name
        assert all(poly.is_valid for poly in polygons), name
        assert all(a.boundary.disjoint(b.boundary)
                   for i, a in enumerate(polygons) for b in polygons[i+1:]), name
        depths = [sum(other.contains(poly) for other in polygons if other is not poly) for poly in polygons]
        assert collections.Counter(depths) == {0: parts, 1: holes}, name
        core = json.loads((audit_dir / (name + ".foldkb.json")).read_text(encoding="utf-8-sig"))
        assert len(core["Circles"]) == len(expected_circles), name
        for actual, expected in zip(core["Circles"], expected_circles):
            assert all(abs(a-e) <= 1e-10 for a, e in zip(actual, expected)), (name, actual, expected)
        assert collections.Counter(ring["Depth"] for ring in core["Rings"]) == {0: parts, 1: holes}, name
        for d in (0, 1):
            actual = sorted(ring["AreaMm2"] for ring in core["Rings"] if ring["Depth"] == d)
            expected = sorted(poly.area for poly, depth in zip(polygons, depths) if depth == d)
            assert all(abs(a-e) < 0.0003 for a, e in zip(actual, expected)), name
        net = math.fsum(poly.area * (-1)**d for poly, d in zip(polygons, depths))
        delta = abs(net - core["NetAreaMm2"])
        assert delta < 0.0003, (name, delta)
        print(f"{name}: independent FoldKB PASS; {positive+negative} bulges, {circles} circles, "
              f"{parts} parts, {holes} holes; net delta {delta:.8f} mm²")

        # Independently re-read the actual separate R2018 output, not the
        # core's reported shape list. Polygonize all its explicit LINE/ARC
        # edges together; no inferred closure, projection or ring bridges.
        output = ezdxf.readfile(audit_dir / (name + ".roundtrip.dxf"))
        assert output.dxfversion == "AC1032" and output.units == 4
        export_edges = []
        for entity in output.modelspace():
            if entity.dxftype() == "LINE":
                coords = [entity.dxf.start, entity.dxf.end]
            else:
                assert entity.dxftype() == "ARC" and tuple(entity.dxf.extrusion) == (0, 0, 1)
                coords = list(entity.flattening(0.0000005))
            assert all(abs(v.z) < 1e-10 for v in coords), name
            export_edges.append(LineString([(round(v.x, 8), round(v.y, 8)) for v in coords]))
        faces, cuts, dangles, invalid = polygonize_full(export_edges)
        assert all(g.is_empty for g in (cuts, dangles, invalid)), name
        reopened = [Polygon(g.exterior) for g in faces.geoms]
        assert len(reopened) == len(polygons) and all(g.is_valid for g in reopened), name
        assert all(a.boundary.disjoint(b.boundary) for i, a in enumerate(reopened) for b in reopened[i+1:]), name
        reopened_depths = [sum(other.contains(poly) for other in reopened if other is not poly)
                           for poly in reopened]
        assert collections.Counter(reopened_depths) == {0: parts, 1: holes}, name

        # Unique per-ring matching by independent geometry and depth, not
        # inventory order or equal net area. Also compare parent ownership.
        mapping = {}
        max_difference = 0.0
        for i, (src, depth) in enumerate(zip(polygons, depths)):
            matches = []
            for j, (dst, other_depth) in enumerate(zip(reopened, reopened_depths)):
                if depth != other_depth or any(abs(a-b) > 2e-6 for a,b in zip(src.bounds, dst.bounds)):
                    continue
                difference = src.symmetric_difference(dst).area
                if difference < 0.0001:
                    matches.append((j, difference))
            assert len(matches) == 1 and matches[0][0] not in mapping.values(), (name, i, matches)
            j, difference = matches[0]
            max_difference = max(max_difference, difference)
            mapping[i] = j
        for i, depth in enumerate(depths):
            if depth:
                parents = [k for k, g in enumerate(polygons) if depths[k] == depth-1 and g.contains(polygons[i])]
                assert len(parents) == 1 and reopened[mapping[parents[0]]].contains(reopened[mapping[i]]), name
        reopened_net = math.fsum(g.area * (-1)**d for g, d in zip(reopened, reopened_depths))
        assert abs(reopened_net - net) < 0.0003, (name, reopened_net-net)
        assert hashlib.sha256(path.read_bytes()).hexdigest() == fingerprint, name
        print(f"{name}: independent FoldKB round trip PASS; {len(reopened)} rings; "
              f"max symmetric area delta {max_difference:.8f} mm²")



def verify_multilingual_modern_exports():
    from shapely.geometry import Point, Polygon

    audit_dir = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    for name, version in (("r2007-multilingual.dxf", "AC1021"),
                          ("r2018-multilingual.dxf", "AC1032")):
        path = ROOT / "encoding" / name
        raw = path.read_bytes()
        assert b"ANSI_1252" in raw and "Деталь_测试".encode("utf-8") in raw
        doc = ezdxf.readfile(path)
        assert doc.dxfversion == version and doc.units == 4
        poly, circle = tuple(doc.modelspace())
        assert poly.dxftype() == "LWPOLYLINE" and poly.closed
        assert circle.dxftype() == "CIRCLE"
        shell = Polygon(poly.get_points("xy"))
        hole = Point(circle.dxf.center.x, circle.dxf.center.y).buffer(circle.dxf.radius, quad_segs=4096)
        assert shell.is_valid and shell.contains(hole)
        observed = json.loads((audit_dir / (name + ".encoding.json")).read_text(encoding="utf-8-sig"))
        assert observed["AcadVersion"] == doc.dxfversion and observed["InsUnits"] == doc.units
        assert observed["EncodingName"] == "UTF-8 (DXF R2007+)"
        assert observed["Layers"] == [poly.dxf.layer, circle.dxf.layer] == ["Деталь_测试"] * 2
        delta = abs(shell.difference(hole).area - observed["NetAreaMm2"])
        assert delta < 1e-5, (name, delta)
        print(f"{name}: independent modern UTF-8 PASS; Cyrillic/Chinese layer, area delta {delta:.8f} mm²")


def verify_independent_unit_profiles():
    from ezdxf import units
    from shapely.geometry import LineString, Point, Polygon
    from shapely.ops import polygonize_full

    audit_dir = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    for suffix, unit in (("ft", units.FT), ("cm", units.CM), ("m", units.M)):
        name = f"r2000-profile-{suffix}.dxf"
        drawing = ezdxf.readfile(ROOT / "units" / name)
        assert drawing.dxfversion == "AC1015" and drawing.units == unit
        factor = units.conversion_factor(drawing.units, units.MM)
        outline, circle = tuple(drawing.modelspace())
        edges = []
        for entity in outline.virtual_entities():
            if entity.dxftype() == "LINE":
                points = [entity.dxf.start, entity.dxf.end]
            else:
                assert entity.dxftype() == "ARC"
                points = list(entity.flattening(1e-7 / factor))
            edges.append(LineString([(round(point.x * factor, 9), round(point.y * factor, 9))
                                     for point in points]))
        faces, cuts, dangles, invalid = polygonize_full(edges)
        assert all(g.is_empty for g in (cuts, dangles, invalid)) and len(faces.geoms) == 1
        shell = Polygon(faces.geoms[0].exterior)
        x, y = circle.dxf.center.x * factor, circle.dxf.center.y * factor
        radius = circle.dxf.radius * factor
        hole = Point(x, y).buffer(radius, quad_segs=4096)
        assert shell.is_valid and shell.contains(hole)
        observed = json.loads((audit_dir / (name + ".units.json")).read_text(encoding="utf-8-sig"))
        assert observed["SourceUnitCode"] == unit
        # ezdxf derives its foot factor from a rounded reciprocal table.
        assert abs(observed["MillimetresPerUnit"] - factor) < 2e-9
        assert all(abs(a - b) < 1e-6 for a, b in zip(observed["Bounds"], shell.bounds))
        assert all(abs(a - b) < 1e-8 for a, b in zip(observed["Circle"], (x, y, radius)))
        delta = abs(shell.difference(hole).area - observed["NetAreaMm2"])
        assert delta < 3e-5, (name, delta)
        print(f"{name}: independent DXF units PASS; ×{factor:g}, bounds and net area delta {delta:.8f} mm²")


def verify_identity_arc_ocs():
    from shapely.geometry import LineString
    from shapely.ops import polygonize_full

    name = "r2000-explicit-arc-plus-z.dxf"
    drawing = ezdxf.readfile(ROOT / "ocs" / name)
    assert drawing.dxfversion == "AC1015" and drawing.units == 4
    arc, chord = tuple(drawing.modelspace())
    assert arc.dxftype() == "ARC" and chord.dxftype() == "LINE"
    # hasattrib distinguishes serialized groups from ezdxf's omitted default.
    assert arc.dxf.hasattr("extrusion") and tuple(arc.dxf.extrusion) == (0, 0, 1)
    center = arc.ocs().to_wcs(arc.dxf.center)
    assert center.z == 0
    points = list(arc.flattening(1e-7))
    assert all(v.z == 0 for v in points)
    edges = [LineString([(round(v.x, 9), round(v.y, 9)) for v in points]),
             LineString([(v.x, v.y) for v in (chord.dxf.start, chord.dxf.end)])]
    faces, cuts, dangles, invalid = polygonize_full(edges)
    assert len(faces.geoms) == 1 and all(g.is_empty for g in (cuts, dangles, invalid))
    face = faces.geoms[0]
    assert face.is_valid and face.bounds[0] == 30 and face.bounds[2] == 40
    audit_dir = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    observed = json.loads((audit_dir / (name + ".ocs.json")).read_text(encoding="utf-8-sig"))
    assert observed["Arc"] == [center.x, center.y, arc.dxf.radius, arc.dxf.start_angle, arc.dxf.end_angle]
    assert all(abs(a - b) < 1e-6 for a, b in zip(observed["Bounds"], face.bounds))
    delta = abs(face.area - observed["NetAreaMm2"])
    assert delta < 1e-5, (name, delta)
    print(f"{name}: independent explicit ARC OCS PASS; closed semicircle, area delta {delta:.8f} mm²")


def verify_dxf_layout_separation():
    from ezdxf.lldxf.tagger import ascii_tags_loader

    audit_dir = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    for version in ("r12", "r2000", "r2018"):
        name = f"{version}-model-and-paper.dxf"
        path = ROOT / "layout" / name
        drawing = ezdxf.readfile(path)
        model, = drawing.modelspace()
        paper = tuple(drawing.layout())
        assert model.dxftype() == "CIRCLE"
        assert sorted(entity.dxftype() for entity in paper) == ["CIRCLE", "POLYLINE"]
        with path.open(encoding="ascii") as source:
            tags = list(ascii_tags_loader(source))
        start = next(i for i, t in enumerate(tags) if t.code == 2 and t.value == "ENTITIES")
        end = next(i for i in range(start, len(tags)) if tags[i].code == 0 and tags[i].value == "ENDSEC")
        starts = [i for i in range(start, end) if tags[i].code == 0] + [end]
        flags = [(tags[i].value, [int(t.value) for t in tags[i:j] if t.code == 67])
                 for i, j in zip(starts, starts[1:]) if tags[i].value not in ("VERTEX", "SEQEND")]
        assert flags == [("CIRCLE", []), ("CIRCLE", [1]), ("POLYLINE", [1])]
        observed = json.loads((audit_dir / (name + ".layout.json")).read_text(encoding="utf-8-sig"))
        assert observed["Circle"] == [model.dxf.center.x, model.dxf.center.y, model.dxf.radius]
        assert observed["PreviewEntities"] == 1 and observed["SkippedEntities"] == len(paper)
        assert observed["DiagnosticOnly"]
        print(f"{name}: independent DXF layout PASS; 1 model entity, 2 paper entities omitted")


def verify_cad_n_reference_examples():
    from ezdxf import bbox
    from shapely.geometry import LineString, Polygon
    from shapely.ops import polygonize_full

    audit_dir = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    for name, fingerprint, expected in (
        ("04_arc_profile.dxf", "74a2472c296761c394b5ef31bd60eeba0e7d7aed00fe73ecc391b7b4a24d91ff",
         {"LINE": 2, "ARC": 2}),
        ("02_rectangle_with_hole.dxf", "4b82e647def7d7f9cd097aef713e0e81aa08e5effe8130f7d6f421ec8036cdee",
         {"LWPOLYLINE": 1, "CIRCLE": 1}),
    ):
        source = ROOT / "cad-n" / name
        assert hashlib.sha256(source.read_bytes()).hexdigest() == fingerprint
        drawing = ezdxf.readfile(source)
        model = tuple(drawing.modelspace())
        assert drawing.dxfversion == "AC1024" and drawing.units == 4
        assert dict(collections.Counter(e.dxftype() for e in model)) == expected
        edges = []
        for e in model:
            if e.dxftype() == "LINE":
                coords = [(v.x, v.y) for v in (e.dxf.start, e.dxf.end)]
            elif e.dxftype() == "LWPOLYLINE":
                assert e.closed
                coords = list(e.get_points("xy"))
                coords.append(coords[0])
            else:
                coords = [(v.x, v.y) for v in e.flattening(1e-8)]
            edges.append(LineString([(round(x, 9), round(y, 9)) for x, y in coords]))
        faces, cuts, dangles, invalid = polygonize_full(edges)
        assert all(g.is_empty for g in (cuts, dangles, invalid))
        rings = [Polygon(g.exterior) for g in faces.geoms]
        assert all(g.is_valid for g in rings)
        depths = [sum(other.contains(g) for other in rings if g is not other) for g in rings]
        assert sorted(depths) == ([0] if "ARC" in expected else [0, 1])
        net = math.fsum(g.area * (-1)**depth for g, depth in zip(rings, depths))
        box = bbox.extents(model)
        observed = json.loads((audit_dir / (name + ".cadn.json")).read_text(encoding="utf-8-sig"))
        assert all(abs(a - b) < 1e-6 for a, b in zip(observed["Bounds"], (box.extmin.x, box.extmin.y, box.extmax.x, box.extmax.y)))
        delta = abs(observed["NetAreaMm2"] - net)
        assert observed["Rings"] == len(rings) and delta < 1e-5, (name, delta)
        print(f"{name}: independent CAD-N original DXF PASS; {len(rings)} rings, net area delta {delta:.8f} mm²")


def latte_panda_rings(entities, depth_counts=None):
    from shapely.geometry import LineString, Polygon
    from shapely.ops import polygonize_full
    edges, lengths = [], []
    for entity in entities:
        kind = entity.dxftype()
        if kind == "LINE":
            points = [entity.dxf.start, entity.dxf.end]
            lengths.append((points[1] - points[0]).magnitude)
        else:
            assert kind in ("ARC", "CIRCLE") and tuple(entity.dxf.extrusion) == (0, 0, 1)
            points = list(entity.flattening(0.0000005))
            sweep_deg = ((entity.dxf.end_angle - entity.dxf.start_angle) % 360
                         if kind == "ARC" else 360)
            lengths.append(entity.dxf.radius * math.radians(sweep_deg))
        assert all(abs(v.z) < 1e-10 for v in points)
        edges.append(LineString([(round(v.x, 8), round(v.y, 8)) for v in points]))
    faces, cuts, dangles, invalid = polygonize_full(edges)
    assert all(g.is_empty for g in (cuts, dangles, invalid))
    rings = [Polygon(g.exterior) for g in faces.geoms]
    assert all(g.is_valid for g in rings)
    assert all(a.boundary.disjoint(b.boundary) for i, a in enumerate(rings) for b in rings[i + 1:])
    parents = [{j for j, outer in enumerate(rings) if i != j and outer.contains(ring)}
               for i, ring in enumerate(rings)]
    assert collections.Counter(map(len, parents)) == (depth_counts or {0: 1, 1: 1, 2: 9})
    area = math.fsum(ring.area * (-1)**len(parents[i]) for i, ring in enumerate(rings))
    return rings, parents, area, math.fsum(lengths), faces.bounds


def compare_lattepanda_rings(rings_a, parents_a, rings_b, parents_b):
    mapping, max_delta = {}, 0.0
    for i, x in enumerate(rings_a):
        matches = [(j, x.symmetric_difference(y).area) for j, y in enumerate(rings_b)
                   if len(parents_a[i]) == len(parents_b[j]) and
                   max(abs(u - v) for u, v in zip(x.bounds, y.bounds)) < 0.000003]
        assert len(matches) == 1
        j, delta = matches[0]
        assert delta < 0.0003 and j not in mapping.values(), (i, j, delta)
        mapping[i] = j
        max_delta = max(max_delta, delta)
    assert all({mapping[k] for k in parents_a[i]} == parents_b[j] for i, j in mapping.items())
    return max_delta


def verify_lattepanda_original():
    """Compare the upstream R2013 file and separate export, not two generated fixtures."""
    from ezdxf.lldxf.validator import dxf_info

    filename = os.environ.get("AI_CUTPRO_LATTEPANDA_DXF")
    if not filename:
        return  # The workflow supplies this explicitly on all three platforms.
    source = pathlib.Path(filename)
    expected_hash = "fd5be4252689db2af6fb8b34a0626426630f46ece09aece11ed3f6e71120cf12"
    assert hashlib.sha256(source.read_bytes()).hexdigest() == expected_hash
    with source.open(encoding="utf-8") as file:
        assert dxf_info(file).version == "AC1027"
    original = ezdxf.readfile(source)
    model = tuple(original.modelspace())
    assert original.units == 4 and original.dxfversion == "AC1027"
    assert sum(len(layout) for layout in original.layouts if layout.name != "Model") == 0
    assert collections.Counter(e.dxftype() for e in model) == {"LINE": 8, "ARC": 4, "CIRCLE": 9}

    audit = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    core = json.loads((audit / "lattepanda-stand.json").read_text(encoding="utf-8-sig"))
    other = ezdxf.readfile(audit / "lattepanda-stand.roundtrip.dxf")
    assert other.dxfversion == "AC1032" and other.units == 4
    assert all(e.dxftype() in ("LINE", "ARC") for e in other.modelspace())
    a, parents_a, area_a, length_a, bounds_a = latte_panda_rings(model)
    b, parents_b, area_b, length_b, bounds_b = latte_panda_rings(other.modelspace())
    assert collections.Counter(r["Depth"] for r in core["Rings"]) == {0: 1, 1: 1, 2: 9}
    for actual in [core["DrawingBounds"], bounds_b]:
        assert max(abs(x - y) for x, y in zip(actual, bounds_a)) < 1e-6
    assert abs(core["TotalLength"] - length_a) < 1e-8 and abs(length_b - length_a) < 1e-8
    for actual in [core["NetAreaMm2"], area_b]:
        assert abs(actual - area_a) < 0.0003, (actual, area_a)
    max_delta = compare_lattepanda_rings(a, parents_a, b, parents_b)
    assert hashlib.sha256(source.read_bytes()).hexdigest() == expected_hash
    print(f"LattePanda independent topology PASS: 11 rings, all owners preserved, "
          f"net delta {abs(core['NetAreaMm2'] - area_a):.8f} mm², "
          f"max symmetric area delta {max_delta:.8f} mm²")


def verify_framedeck_original():
    from ezdxf.lldxf.validator import dxf_info
    from shapely.geometry import LineString

    filename = os.environ.get("AI_CUTPRO_FRAMEDECK_DXF")
    if not filename:
        return
    source = pathlib.Path(filename)
    expected_hash = "8e72f681e41135822d6205796ee2198ca961098832675ad400cbaab7cd255eb9"
    assert hashlib.sha256(source.read_bytes()).hexdigest() == expected_hash
    with source.open(encoding="utf-8") as file:
        assert dxf_info(file).version == "AC1014"  # ezdxf exposes its own upgraded version on the document.
    original = ezdxf.readfile(source)
    model = tuple(original.modelspace())
    assert original.units == 4
    assert sum(len(layout) for layout in original.layouts if layout.name != "Model") == 0
    assert collections.Counter(e.dxftype() for e in model) == {"LINE": 6, "ARC": 2, "CIRCLE": 2}

    audit = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    core = json.loads((audit / "framedeck-case-j2.json").read_text(encoding="utf-8-sig"))
    other = ezdxf.readfile(audit / "framedeck-case-j2.roundtrip.dxf")
    assert other.dxfversion == "AC1032" and other.units == 4
    want = {0: 1, 1: 2}
    assert collections.Counter(r["Depth"] for r in core["Rings"]) == want
    a, parents_a, area_a, length_a, bounds_a = latte_panda_rings(model, want)
    b, parents_b, area_b, length_b, bounds_b = latte_panda_rings(other.modelspace(), want)
    outer = next(ring.boundary for ring, parents in zip(a, parents_a) if not parents)
    for e in model:
        points = ([e.dxf.start, e.dxf.end] if e.dxftype() == "LINE" else list(e.flattening(0.0000005)))
        line = LineString([(round(v.x, 8), round(v.y, 8)) for v in points])
        assert outer.covers(line) if e.dxftype() in ("ARC", "LINE") else outer.disjoint(line)
    for actual in [core["DrawingBounds"], bounds_b]:
        assert max(abs(x - y) for x, y in zip(actual, bounds_a)) < 1e-6
    assert abs(core["TotalLength"] - length_a) < 1e-8 and abs(length_b - length_a) < 1e-8
    for actual in [core["NetAreaMm2"], area_b]:
        assert abs(actual - area_a) < 0.0003, (actual, area_a)
    max_delta = compare_lattepanda_rings(a, parents_a, b, parents_b)
    assert hashlib.sha256(source.read_bytes()).hexdigest() == expected_hash
    print(f"Framedeck independent topology PASS: mixed exterior, two owned holes; "
          f"net delta {abs(core['NetAreaMm2'] - area_a):.8f} mm², max ring delta {max_delta:.8f} mm²")


def verify_external_screen_arrangement():
    """Compare both screen arrangements against independent original CAD geometry."""
    layouts = [
        ("external-screen-layout.json", (600, 480), False,
         ("AI_CUTPRO_FRAMEDECK_DXF", "AI_CUTPRO_LATTEPANDA_DXF"),
         ({0: 1, 1: 2}, {0: 1, 1: 1, 2: 9}), "External screen arrangement GEOS PASS"),
        ("external-free-rectangle-layout.json", (790, 450), True,
         ("AI_CUTPRO_LATTEPANDA_DXF", "AI_CUTPRO_TURING_DXF", "AI_CUTPRO_RIBBON_DXF"),
         ({0: 1, 1: 1, 2: 9}, {0: 1, 1: 11}, {0: 1, 1: 16}), "External free rectangles GEOS PASS"),
    ]
    for file, size, free, names, expected, marker in layouts:
        inputs = tuple(os.environ.get(name) for name in names)
        if all(inputs):
            verify_screen_arrangement(file, size, free, inputs, expected, marker)


def verify_screen_arrangement(file, size, expected_free, inputs, depth_counts, marker):
    from shapely.affinity import translate
    from shapely.geometry import Polygon, box

    audit = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    result = json.loads((audit / file).read_text(encoding="utf-8-sig"))
    copies = result["CopyLayout"]["Copies"]
    frames = result["Frames"]
    assert result["CopyLayout"]["FreeRectanglesFallback"] == expected_free
    assert [(p["Number"], p["SourceNumber"], p["QuarterTurn"]) for p in copies] == [
        (i, i, False) for i in range(1, len(inputs) + 1)]
    assert [row["CopyNumber"] for row in frames] == [
        i for i, depths in enumerate(depth_counts, 1) for _ in range(sum(depths.values()))]
    gap = 5
    stock = box(0, 0, *size)
    envelopes = []
    total_area = 0.0
    worst_distance = 0.0
    for i, (filename, counts, placement) in enumerate(zip(inputs, depth_counts, copies), 1):
        rings, parents, area, _, bounds = latte_panda_rings(flat_reference_edges(ezdxf.readfile(filename).modelspace()), counts)
        x, y = placement["MinX"], placement["MinY"]
        reference = [translate(ring, xoff=x - bounds[0], yoff=y - bounds[1]) for ring in rings]
        outer, = (ring for ring, ancestor in zip(reference, parents) if not ancestor)
        measured = (x, y, x + bounds[2] - bounds[0], y + bounds[3] - bounds[1])
        actual_box = tuple(placement[k] for k in ("MinX", "MinY", "MaxX", "MaxY"))
        assert max(abs(a - b) for a, b in zip(measured, actual_box)) < 2e-6
        envelope = box(*measured)
        assert stock.buffer(2e-6).covers(envelope.buffer(gap, join_style="mitre"))
        assert all(envelope.distance(prev) >= gap - 2e-6 for prev in envelopes)
        envelopes.append(envelope)
        assert stock.buffer(2e-6).covers(outer)
        total_area += area

        group = [row for row in frames if row["CopyNumber"] == i]
        assert all(row["SourceNumber"] == i for row in group)
        assert collections.Counter(row["Depth"] for row in group) == counts
        assert len({row["RingIndex"] for row in group}) == len(group)
        by_reference = {}
        for row in group:
            shape = Polygon([(point["X"], point["Y"]) for point in row["Polyline"]])
            assert shape.is_valid, (i, row["RingIndex"])
            candidates = [(j, target.boundary.hausdorff_distance(shape.boundary))
                          for j, target in enumerate(reference) if len(parents[j]) == row["Depth"]]
            match, distance = min(candidates, key=lambda item: item[1])
            # Display polylines have a bounded chord error, not analytic arc coordinates.
            assert distance <= 0.100002 and match not in by_reference, (i, match, distance)
            assert envelope.buffer(2e-6).covers(shape)
            by_reference[match] = row
            worst_distance = max(worst_distance, distance)
        for ring_index, row in by_reference.items():
            immediate = [p for p in parents[ring_index] if len(parents[p]) == row["Depth"] - 1]
            assert len(immediate) == int(row["Depth"] > 0)
            assert row["ParentIndex"] == (by_reference[immediate[0]]["RingIndex"] if immediate else None)

    assert abs(result["NetAreaMm2"] - total_area) < 0.0004
    evidence = result["SheetMetrics"]
    assert evidence["SheetAreaMm2"] == stock.area
    assert abs(evidence["PartAreaPercent"] - 100 * total_area / stock.area) < 2e-7
    span = (max(b.bounds[2] for b in envelopes) - min(b.bounds[0] for b in envelopes),
            max(b.bounds[3] for b in envelopes) - min(b.bounds[1] for b in envelopes))
    assert max(abs(a - b) for a, b in zip(span, (evidence["SpanWidthMm"], evidence["SpanHeightMm"]))) < 2e-6
    print(f"{marker}: {len(frames)} rings, exact owners, 5 mm clearance, "
          f"net area delta {abs(result['NetAreaMm2'] - total_area):.8f} mm², "
          f"screen boundary max distance {worst_distance:.8f} mm")


def verify_keycool_original():
    """Independent LINE polygon area minus the analytical area of four circles."""
    from ezdxf.lldxf.validator import dxf_info
    from fetch_keycool_dxf import SHA256
    from shapely.geometry import LineString, Point
    from shapely.ops import polygonize_full

    filename = os.environ.get("AI_CUTPRO_KEYCOOL_DXF")
    if not filename:
        return
    path = pathlib.Path(filename)
    assert hashlib.sha256(path.read_bytes()).hexdigest() == SHA256
    with path.open(encoding="utf-8") as file:
        assert dxf_info(file).version == "AC1021"
    original = ezdxf.readfile(path)
    model = tuple(original.modelspace())
    assert original.units == 4 and original.dxfversion == "AC1021"
    assert collections.Counter(e.dxftype() for e in model) == {"LINE": 468, "CIRCLE": 4}
    segments = []
    for edge in original.modelspace().query("LINE"):
        start, end = edge.dxf.start, edge.dxf.end
        assert start.z == end.z == 0
        segments.append(LineString([(start.x, start.y), (end.x, end.y)]))
    faces, cuts, dangles, invalid = polygonize_full(segments)
    assert len(faces.geoms) == 85 and all(g.is_empty for g in (cuts, dangles, invalid))
    body, = (face for face in faces.geoms if len(face.interiors) == 84)
    bounds = (27.5, -307.0, 364.9135, -186.50705)
    assert max(abs(a - b) for a, b in zip(body.bounds, bounds)) < 1e-8
    radii = []
    for circle in original.modelspace().query("CIRCLE"):
        center, radius = circle.dxf.center, circle.dxf.radius
        assert tuple(circle.dxf.extrusion) == (0, 0, 1) and center.z == 0 and radius == 2.15
        point = Point(center.x, center.y)
        assert body.contains(point) and body.boundary.distance(point) > radius
        assert all(point.distance(previous) > radius + size for previous, size in radii)
        radii.append((point, radius))
    exact = body.area - math.pi * math.fsum(radius * radius for _, radius in radii)

    folder = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    core = json.loads((folder / "keycool-plate.json").read_text(encoding="utf-8-sig"))
    assert abs(exact - core["NetAreaMm2"]) < 1e-7
    outer, = (ring for ring in core["Rings"] if not ring["Depth"])
    assert len(core["Rings"]) == 89 and all(ring["Depth"] == 1 and ring["ParentIndex"] == outer["Index"]
                                           for ring in core["Rings"] if ring is not outer)
    exported = ezdxf.readfile(folder / "keycool-plate.roundtrip.dxf")
    assert exported.dxfversion == "AC1032" and exported.units == 4
    a, parents_a, _, length_a, _ = latte_panda_rings(model, {0: 1, 1: 88})
    b, parents_b, area_b, length_b, _ = latte_panda_rings(exported.modelspace(), {0: 1, 1: 88})
    assert abs(exact - area_b) < 0.0001 and abs(length_a - length_b) < 1e-7
    compare_lattepanda_rings(a, parents_a, b, parents_b)
    verify_external_native_saves(path, folder / "keycool-plate.roundtrip.dxf",
                                 folder / "keycool-plate.shifted.dxf", 13, 317, {0: 1, 1: 88})
    assert hashlib.sha256(path.read_bytes()).hexdigest() == SHA256
    print(f"Keycool independent R2007 topology PASS: 88 holes, original keyboard plate, "
          f"net {exact:.10f} mm² and perimeter {length_a:.10f} mm, separate R2018 verified")


def verify_turing_original():
    """Independent check of a real R2018 enclosure plate, not a LINE/ARC source."""
    from fetch_turing_dxf import SHA256
    from shapely.geometry import Point, Polygon

    filename = os.environ.get("AI_CUTPRO_TURING_DXF")
    if not filename:
        return
    path = pathlib.Path(filename)
    assert hashlib.sha256(path.read_bytes()).hexdigest() == SHA256
    doc = ezdxf.readfile(path)
    model = doc.modelspace()
    assert doc.dxfversion == "AC1032" and doc.units == 4
    assert collections.Counter(e.dxftype() for e in model) == {"LWPOLYLINE": 2, "CIRCLE": 10}
    outer, rectangle = sorted((Polygon(e.get_points("xy")) for e in model.query("LWPOLYLINE")),
                              key=lambda p: -p.area)
    assert outer.is_valid and rectangle.is_valid and outer.contains(rectangle)
    assert all(e.closed and not e.has_arc and e.dxf.elevation == 0 and
               tuple(e.dxf.extrusion) == (0, 0, 1) for e in model.query("LWPOLYLINE"))
    circles = []
    for e in model.query("CIRCLE"):
        center, radius = e.dxf.center, e.dxf.radius
        assert center.z == 0 and tuple(e.dxf.extrusion) == (0, 0, 1)
        p = Point(center.x, center.y)
        assert outer.contains(p) and outer.boundary.distance(p) > radius
        assert p.distance(rectangle) > radius and all(p.distance(q) > radius + r for q, r in circles)
        circles.append((p, radius))
    exact = outer.area - rectangle.area - math.pi * math.fsum(r * r for _, r in circles)
    expected_length = outer.length + rectangle.length + math.tau * math.fsum(r for _, r in circles)
    groups = sorted(collections.Counter(2 * r for _, r in circles).items())
    assert len(groups) == 4 and [count for _, count in groups] == [1, 7, 1, 1]

    folder = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    core = json.loads((folder / "turing-back.json").read_text(encoding="utf-8-sig"))
    assert abs(exact - core["NetAreaMm2"]) < 1e-7 and core["OtherCutouts"] == 1
    assert [(g["DiameterMm"], g["Count"]) for g in core["RoundCutoutGroups"]] == groups
    outer_ring, = (r for r in core["Rings"] if r["Depth"] == 0)
    assert len(core["Rings"]) == 12 and all(r["Depth"] == 1 and r["ParentIndex"] == outer_ring["Index"]
                                           for r in core["Rings"] if r is not outer_ring)
    expected_edges = [edge for e in model.query("LWPOLYLINE") for edge in e.virtual_entities()]
    expected_edges.extend(model.query("CIRCLE"))
    a, parents_a, _, length_a, _ = latte_panda_rings(expected_edges, {0: 1, 1: 11})
    export = ezdxf.readfile(folder / "turing-back.roundtrip.dxf")
    assert export.dxfversion == "AC1032" and export.units == 4
    b, parents_b, approximate_area, length_b, _ = latte_panda_rings(export.modelspace(), {0: 1, 1: 11})
    assert abs(expected_length - length_a) < 1e-8 and abs(length_a - length_b) < 1e-8
    assert abs(exact - approximate_area) < 0.0001
    compare_lattepanda_rings(a, parents_a, b, parents_b)
    assert hashlib.sha256(path.read_bytes()).hexdigest() == SHA256
    print(f"Turing Pi 2 independent R2018 topology PASS: 11 holes, 4 exact diameter groups, "
          f"net {exact:.10f} mm² and perimeter {length_b:.10f} mm, separate R2018 verified")


def verify_m5_base_pair(source, exported):
    """Independent data and closed-ring hierarchy on original R2004 and separate R2018."""
    from fetch_m5_base_dxf import SHA256

    source = pathlib.Path(source)
    assert hashlib.sha256(source.read_bytes()).hexdigest() == SHA256
    doc = ezdxf.readfile(source)
    model = doc.modelspace()
    assert doc.dxfversion == "AC1018" and doc.units == 4 and doc.header["$DWGCODEPAGE"] == "ANSI_936"
    assert collections.Counter(e.dxftype() for e in model) == {"LINE": 30, "ARC": 24, "CIRCLE": 4}
    assert sorted(e.dxf.radius for e in model.query("CIRCLE")) == [1.55] * 4
    assert sum(len(layout) for layout in doc.layouts if layout.name != "Model") == 0
    restored = ezdxf.readfile(exported)
    assert restored.dxfversion == "AC1032" and restored.units == 4
    assert collections.Counter(e.dxftype() for e in restored.modelspace()) == {"LINE": 30, "ARC": 40}
    a, parents_a, area_a, length_a, bounds_a = latte_panda_rings(model, {0: 2, 1: 6})
    b, parents_b, area_b, length_b, bounds_b = latte_panda_rings(restored.modelspace(), {0: 2, 1: 6})
    assert sorted(collections.Counter(next(iter(p)) for p in parents_a if p).values()) == [3, 3]
    assert max(abs(u - v) for u, v in zip(bounds_a, bounds_b)) < 0.000002
    assert abs(area_a - area_b) < 0.00002 and abs(length_a - length_b) < 1e-8
    delta = compare_lattepanda_rings(a, parents_a, b, parents_b)
    assert hashlib.sha256(source.read_bytes()).hexdigest() == SHA256
    return area_a, length_a, delta


def verify_m5_base_original():
    filename = os.environ.get("AI_CUTPRO_M5_BASE_DXF")
    if not filename:
        return
    folder = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    area, length, delta = verify_m5_base_pair(filename, folder / "m5-base.roundtrip.dxf")
    core = json.loads((folder / "m5-base.json").read_text(encoding="utf-8-sig"))
    assert abs(core["NetAreaMm2"] - area) < 0.00005 and abs(core["LengthMm"] - length) < 1e-8
    shells = [r for r in core["Rings"] if r["Depth"] == 0]
    assert len(shells) == 2 and len(core["Rings"]) == 8
    assert all(sum(r["Depth"] == 1 and r["ParentIndex"] == outer["Index"] for r in core["Rings"]) == 3
               for outer in shells)
    print(f"M5Stack BaseX independent R2004 topology PASS: two shells, six owned holes, "
          f"net {area:.10f} mm² and perimeter {length:.10f} mm, max symmetric area delta {delta:.8f} mm²")


def verify_ribbon_original():
    """Analytic Green integral plus independent GEOS hierarchy and round trip."""
    from fetch_ribbon_dxf import SHA256

    filename = os.environ.get("AI_CUTPRO_RIBBON_DXF")
    if not filename:
        return
    path = pathlib.Path(filename)
    assert hashlib.sha256(path.read_bytes()).hexdigest() == SHA256
    doc = ezdxf.readfile(path)
    model = doc.modelspace()
    assert doc.dxfversion == "AC1021" and doc.units == 4
    assert collections.Counter(e.dxftype() for e in model) == {"LINE": 6, "ARC": 6, "CIRCLE": 16}

    def xy(v):
        assert v.z == 0
        return round(v.x, 8), round(v.y, 8)

    edges = []
    for line in model.query("LINE"):
        (x, y), (u, v) = map(xy, (line.dxf.start, line.dxf.end))
        edges.append(((x, y), (u, v), (x * v - y * u) / 2))
    for arc in model.query("ARC"):
        x, y = xy(arc.dxf.center)
        r = arc.dxf.radius
        assert r == 6 and tuple(arc.dxf.extrusion) == (0, 0, 1)
        u = math.radians(arc.dxf.start_angle)
        delta = math.radians((arc.dxf.end_angle - arc.dxf.start_angle) % 360)
        v = u + delta
        integral = (r * (x * (math.sin(v) - math.sin(u)) - y * (math.cos(v) - math.cos(u)))
                    + r * r * delta) / 2
        edges.append((xy(arc.start_point), xy(arc.end_point), integral))
    start, at, signed_area = edges.pop()
    while edges:
        idx, = (i for i, (left, right, _) in enumerate(edges) if at in (left, right))
        left, right, integral = edges.pop(idx)
        if at == left:
            at, signed_area = right, signed_area + integral
        else:
            at, signed_area = left, signed_area - integral
    assert at == start
    circles = list(model.query("CIRCLE"))
    assert collections.Counter(e.dxf.radius for e in circles) == {3.1: 8, 2.0: 8}
    assert all(e.dxf.center.z == 0 and tuple(e.dxf.extrusion) == (0, 0, 1) for e in circles)
    analytic_net = abs(signed_area) - math.pi * math.fsum(e.dxf.radius ** 2 for e in circles)

    depths = {0: 1, 1: 16}
    a, parents_a, area_a, length_a, bounds_a = latte_panda_rings(model, depths)
    assert bounds_a == (-90, -55, 90, 55)
    folder = pathlib.Path(os.environ.get("AI_CUTPRO_CI_DXF_DIR", "external-dxf-fixtures"))
    core = json.loads((folder / "ribbon.json").read_text(encoding="utf-8-sig"))
    assert abs(core["NetAreaMm2"] - analytic_net) < 1e-8 and abs(core["LengthMm"] - length_a) < 1e-8
    outer, = (ring for ring in core["Rings"] if ring["Depth"] == 0)
    assert len(core["Rings"]) == 17 and all(r["Depth"] == 1 and r["ParentIndex"] == outer["Index"]
                                           for r in core["Rings"] if r is not outer)
    exported = ezdxf.readfile(folder / "ribbon.roundtrip.dxf")
    assert exported.dxfversion == "AC1032" and exported.units == 4
    b, parents_b, area_b, length_b, bounds_b = latte_panda_rings(exported.modelspace(), depths)
    assert bounds_a == bounds_b and abs(area_a - area_b) < 0.000001 and abs(length_a - length_b) < 1e-8
    assert abs(analytic_net - area_b) < 0.0002  # independent chords, not analytic arc areas
    compare_lattepanda_rings(a, parents_a, b, parents_b)
    assert hashlib.sha256(path.read_bytes()).hexdigest() == SHA256
    print(f"Ribbon Synth independent R2007 LINE/ARC topology PASS: net {analytic_net:.10f} mm², "
          f"length {length_b:.10f} mm, 16 owned holes, separate R2018 verified")


def verify_platez_diagnostic_original():
    """Reference XY geometry only; never normalize or accept this 3D source."""
    from ezdxf.lldxf.validator import dxf_info
    from ezdxf.math import arc_angle_span_deg
    from fetch_platez_dxf import SHA256
    from shapely import Polygon

    filename = os.environ.get("AI_CUTPRO_PLATEZ_DXF")
    if not filename:
        return
    source = pathlib.Path(filename)
    assert hashlib.sha256(source.read_bytes()).hexdigest() == SHA256
    with source.open(encoding="utf-8") as file:
        assert dxf_info(file).version == "AC1014"
    dxf = ezdxf.readfile(source)
    model = dxf.modelspace()
    assert dxf.units == 4
    assert collections.Counter(e.dxftype() for e in model) == {"LWPOLYLINE": 1, "CIRCLE": 6}
    polyline, = model.query("LWPOLYLINE")
    assert polyline.closed and len(polyline) == 9
    assert sum(point[4] != 0 for point in polyline) == 6

    tolerance = 1e-8
    outline, lengths = [], []
    for edge in polyline.virtual_entities():
        if edge.dxftype() == "LINE":
            nodes = [edge.dxf.start, edge.dxf.end]
            lengths.append(nodes[0].distance(nodes[-1]))
        else:
            assert edge.dxftype() == "ARC"
            nodes = list(edge.flattening(tolerance))
            lengths.append(edge.dxf.radius * math.radians(
                arc_angle_span_deg(edge.dxf.start_angle, edge.dxf.end_angle)))
        if outline and outline[-1].distance(nodes[-1]) < 1e-6:
            nodes.reverse()
        if outline:
            assert outline[-1].distance(nodes[0]) < 1e-6
        outline.extend(nodes)
    assert outline[-1].distance(outline[0]) < 1e-6
    outer = Polygon([(p.x, p.y) for p in outline])
    assert outer.is_valid

    holes = []
    for circle in model.query("CIRCLE"):
        assert 0 < abs(circle.dxf.extrusion.x) < 1e-12
        assert circle.dxf.center.z != 0
        hole = Polygon([(p.x, p.y) for p in circle.flattening(tolerance)])
        assert hole.is_valid and outer.contains(hole) and outer.boundary.disjoint(hole)
        assert all(other.disjoint(hole) for other in holes)
        holes.append(hole)
        lengths.append(2 * math.pi * circle.dxf.radius)
    area = outer.area - sum(hole.area for hole in holes)
    length = sum(lengths)
    assert abs(area - 1187.5243428826) < 2e-6
    assert abs(length - 257.3891559124) < 1e-8
    assert hashlib.sha256(source.read_bytes()).hexdigest() == SHA256
    print(f"plate-z independent XY reference PASS: 6 isolated interior circles, "
          f"net {area:.8f} mm² and boundary length {length:.8f} mm; not accepted as planar input")


def flat_reference_edges(modelspace):
    """Expand only straight, closed, planar zero-width polylines."""
    edges = []
    for entity in modelspace:
        if entity.dxftype() != "LWPOLYLINE":
            edges.append(entity)
            continue
        assert entity.closed and not entity.has_arc and entity.dxf.elevation == 0
        assert tuple(entity.dxf.extrusion) == (0, 0, 1)
        assert all(start == end == 0 for start, end in entity.get_points("se"))
        edges.extend(entity.virtual_entities())
    return edges


def verify_external_native_saves(source, undone, redone, dx, dy, depths):
    """Independently test both snapshots written by native Windows Save As."""
    from shapely.affinity import translate

    original = ezdxf.readfile(source)
    rings, parents, area, length, bounds = latte_panda_rings(
        flat_reference_edges(original.modelspace()), depths)
    for path, tx, ty in ((undone, 0, 0), (redone, dx, dy)):
        document = ezdxf.readfile(path)
        assert document.dxfversion == "AC1032" and document.units == 4, path
        assert all(e.dxftype() in ("LINE", "ARC") for e in document.modelspace()), path
        saved, owners, net, perimeter, actual = latte_panda_rings(document.modelspace(), depths)
        expected_bounds = tuple(x + shift for x, shift in zip(bounds, (tx, ty, tx, ty)))
        assert max(abs(x - y) for x, y in zip(actual, expected_bounds)) < 1e-6, (path, actual)
        assert abs(net - area) < 0.0003 and abs(perimeter - length) < 1e-8, path
        reference = [translate(ring, xoff=tx, yoff=ty) for ring in rings]
        compare_lattepanda_rings(reference, parents, saved, owners)


if __name__ == "__main__":
    verify_external_examples()
    verify_manufacturing_examples()
    verify_flat_fabrication_examples()
    verify_curved_fabrication_examples()
    verify_independently_encoded_bulges()
    verify_foldkb_manufacturing_examples()
    verify_multilingual_modern_exports()
    verify_independent_unit_profiles()
    verify_identity_arc_ocs()
    verify_dxf_layout_separation()
    verify_cad_n_reference_examples()
    verify_lattepanda_original()
    verify_framedeck_original()
    verify_platez_diagnostic_original()
    verify_external_screen_arrangement()
    verify_keycool_original()
    verify_turing_original()
    verify_ribbon_original()
    verify_m5_base_original()
