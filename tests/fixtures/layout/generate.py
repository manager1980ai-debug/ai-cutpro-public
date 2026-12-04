"""Generate mixed model/paper-space DXF reference files."""
from pathlib import Path

import ezdxf


def main():
    for version in ("R12", "R2000", "R2018"):
        doc = ezdxf.new(version, units=0 if version == "R12" else ezdxf.units.MM)
        doc.modelspace().add_circle((20, 20), 10)
        paper = doc.layout()
        paper.add_circle((50, 50), 5)
        paper.add_polyline2d([(40, 40), (60, 40), (60, 60), (40, 60)], close=True)
        doc.saveas(Path(__file__).with_name(version.lower() + "-model-and-paper.dxf"))


if __name__ == "__main__":
    main()
