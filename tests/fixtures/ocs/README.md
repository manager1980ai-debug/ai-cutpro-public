# Explicit +Z in R2000 ARC

`r2000-explicit-arc-plus-z.dxf` is a synthetic reference exported by ezdxf 1.4.5.
Regenerate it with `python tests/fixtures/ocs/generate.py`; the writer is set
to emit optional default tags so that the ARC stores all of groups 210/220/230.
An ARC crossing 0° and a vertical diameter bound the right semicircle of radius
10 mm. The independent audit reads the actual file and compares world geometry,
bounds and enclosed area against the preview only. This is not a production
sample, a general OCS transform, or a qualification to drive a machine.


`r2018-explicit-linear-plus-z.dxf` is a synthetic ezdxf R2018 export in mm with a closed four-vertex lightweight polyline and a separate asymmetric line. Both have explicitly serialized (0,0,1) groups, confirmed in the raw ENTITIES section. Intended world coordinates already match the stored XY values; this is not coverage of tilted parts, real fabrication drawings, or equipment. Regenerate with `python tests/fixtures/ocs/generate_identity_linear.py`.
