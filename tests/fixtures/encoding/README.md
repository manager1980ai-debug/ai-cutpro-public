# Independent modern UTF-8 exporter examples

Synthetic examples created by ezdxf 1.4.5 (see `generate.py`), not by AI CutPro.
The saved R2007 and R2018 drawing bytes are UTF-8 while the actual DXF header
retains `ANSI_1252`. Each drawing has one rectangular LWPOLYLINE and one
CIRCLE on the same Cyrillic/Chinese layer `Деталь_测试`, with millimetre units.
The generator may emit different timestamps and identifiers when rerun; geometry is fixed.

The .NET core checks emit a JSON observation. The independent Python audit
checks bytes, layer, version, units, containment and GEOS net area. Neither test
certifies export of arbitrary Unicode layers, CAM, or cutting.
