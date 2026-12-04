"""Regenerate the two synthetic fixtures with ezdxf (not AI CutPro)."""
from pathlib import Path
import ezdxf

HERE = Path(__file__).resolve().parent
for version, file in (("R2007", "r2007-multilingual.dxf"),
                      ("R2018", "r2018-multilingual.dxf")):
    doc = ezdxf.new(version, units=4)
    doc.encoding = "cp1252"
    doc.layers.new("Деталь_测试")
    model = doc.modelspace()
    model.add_lwpolyline([(10, 10), (110, 10), (110, 60), (10, 60)], close=True,
                         dxfattribs={"layer": "Деталь_测试"})
    model.add_circle((35, 35), 10, dxfattribs={"layer": "Деталь_测试"})
    doc.saveas(HERE / file)
