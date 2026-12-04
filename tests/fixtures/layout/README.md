# Mixed model space and paper space

These synthetic files are exported by ezdxf 1.4.5 in R12, R2000 and R2018.
Regenerate them with `python tests/fixtures/layout/generate.py`. Each has a
model-space part circle and an active paper layout with a different circle
and a legacy POLYLINE. The exported top-level paper entities carry group
67 = 1 in ENTITIES. In R12 the exporter does not write INSUNITS.

The core must show exactly the model geometry and count two omitted
entities; a mixed drawing remains diagnostic-only. Separate tests cover
group 410 names and conflicts. The audit classifies the files independently
using ezdxf layouts and checks the actual serialized group-67 flags.
This is not a general block-owner or multi-layout parser.

Reference: [Autodesk common DXF entity groups](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-3610039E-27D1-4E23-B6D3-7E60B22BB5BD.htm).
