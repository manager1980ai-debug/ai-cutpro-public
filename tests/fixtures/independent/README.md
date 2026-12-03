# B3: independently encoded signed bulges

The deterministic, synthetic AC1015 drawing uses explicit millimetres. Regenerate
it with `python tests/fixtures/independent/generate_bulge.py`. No project kernel,
third-party drawing, or production geometry was used to generate it.

- Closed LWPOLYLINE with two +1 semicircles: outer radius 20 mm.
- Closed legacy POLYLINE with two −1 semicircles: concentric hole, radius 5 mm.
- Open LWPOLYLINE with +2 major arc and a separate reversed LINE on one layer.
- Closed legacy POLYLINE with −2 major arc and a straight closing edge.

The core checks analytic areas and topology, plus a chord gap of 0.000099 mm
(accepted in the preview) and 0.000101 mm (rejected) at a 0.0001 mm join setting.
The Linux corpus audit independently reconstructs arcs via ezdxf and checks
the side of each major arc, nesting and areas via GEOS. Its area comparison
limit is 0.0001 mm², not a CNC or manufacturing tolerance. The preview
continues to reject this DXF for machine-command generation.

## Additional B3 and Windows acceptance checks

The preview assembler now links only mutually unique endpoints. An ambiguous
four-edge case is rejected in all 24 entity orders; reversing and rotating
the valid signed-bulge fixture preserves its four rings and net area.
This does not snap, repair, or authorize any drawing for manufacturing.

The Windows direct-edit smoke now opens a project with an existing LINE
annotation and verifies the editor's counts after cancel, apply, Undo and
Redo: 1, 0, 1, 0. Core checks verify that the fixture accepts the same round
hole edit; only a Windows GUI run can confirm interactive behavior.

These tests supplement the licensed external straight and ARC drawings,
not manufacturing qualification. Do not close stage 2 without checking the
Windows result, corpus limitations and the remaining acceptance gates.
