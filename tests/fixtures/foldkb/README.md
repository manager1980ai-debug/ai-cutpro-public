# Keebio FoldKB manufacturing drawings

Unmodified DXFs from [Keebio FoldKB Case](https://github.com/keebio/foldkb-case/tree/fbd0501b2093943d1efcce4b388cd12ec5ace647):
`acrylic/mid-acrylic.dxf`, `plates/foldkb-bottom-plate.dxf`, and
`plates/foldkb-switch-plate-left.dxf`. Upstream says these are the drawings
used for its products. The retained [MIT notice](LICENSE) applies to these
files; their published SHA-256 digests are pinned in the independent audit.

All three drawings are ASCII R14 with explicit millimetres. They contain 27
nonzero bulge segments, of which four are positive and 23 negative, and 31
CIRCLE entities with an explicitly encoded identity OCS normal `(0,0,+1)`.
The core must not silently drop these circles, and must still reject nonidentity
or malformed OCS, nonzero elevation and thickness. Preview results:

| Drawing | Parts | Holes |
| --- | ---: | ---: |
| Middle acrylic | 2 | 10 |
| Bottom plate | 1 | 11 |
| Left switch plate | 1 | 49 |

The independent audit verifies the original bytes, signs, all circle centers
and radii in WCS, and per-ring nesting and areas using ezdxf/GEOS. The maximum
allowed area difference of 0.0003 mm² is a comparison threshold for the
discretized reference, not a machining tolerance. The drawings remain
ineligible for CAM admission in AI CutPro.

The round-trip regression separately saves a checked R2018 LINE/ARC output
for each R14 source and reopens it without changing either original bytes
or nesting. The independent audit reads the new file itself and matches
each ring by bounds, depth, and symmetric-difference area; hole ownership
is also checked. Per-ring comparison caps are 0.000002 mm for bounds and
0.0001 mm² for symmetric difference after discretization; the net area
comparison cap is 0.0003 mm². These are audit thresholds only.
