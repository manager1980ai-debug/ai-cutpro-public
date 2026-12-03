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

This supplements the external straight and ARC drawings; it does not
constitute manufacturing qualification or close stage 2. Next: verify
order-independent tolerance behavior at ambiguous near endpoints, and extend
the Windows direct-edit acceptance to restore nonempty assignments via Undo.
