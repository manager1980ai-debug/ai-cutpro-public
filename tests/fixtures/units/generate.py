"""Generate independent DXF exports of one profile with different drawing units."""
from math import tan, pi
from pathlib import Path
import ezdxf

HERE = Path(__file__).resolve().parent
for name, unit, mm_per_unit in (("ft", 2, 304.8), ("cm", 5, 10.0), ("m", 6, 1000.0)):
    doc = ezdxf.new("R2000", units=unit)
    model = doc.modelspace()
    doc.layers.new("PROFILE")
    points_mm = [(20, 40, tan(pi / 8)), (120, 40, 0), (120, 90, 0), (20, 90, 0)]
    model.add_lwpolyline([(x / mm_per_unit, y / mm_per_unit, bulge)
                         for x, y, bulge in points_mm], format="xyb",
                        close=True, dxfattribs={"layer": "PROFILE"})
    model.add_circle((50 / mm_per_unit, 65 / mm_per_unit), 10 / mm_per_unit,
                     dxfattribs={"layer": "PROFILE"})
    doc.saveas(HERE / f"r2000-profile-{name}.dxf")
