"""Generate an R2000 planar profile with an explicitly serialized +Z ARC."""
from pathlib import Path
from unittest.mock import patch

import ezdxf
from ezdxf.lldxf.tagwriter import TagWriter


class ExplicitTags(TagWriter):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.force_optional = True


def main():
    drawing = ezdxf.new("R2000", units=ezdxf.units.MM)
    model = drawing.modelspace()
    model.add_arc((30, 40, 0), 10, 270, 90, dxfattribs={"extrusion": (0, 0, 1)})
    model.add_line((30, 50, 0), (30, 30, 0))
    with patch("ezdxf.document.TagWriter", ExplicitTags):
        drawing.saveas(Path(__file__).with_name("r2000-explicit-arc-plus-z.dxf"))


if __name__ == "__main__":
    main()
