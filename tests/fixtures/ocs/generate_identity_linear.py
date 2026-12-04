"""Generate a small synthetic R2018 with optional +Z groups actually serialized."""
from io import StringIO
from pathlib import Path
from unittest.mock import patch

import ezdxf
from ezdxf.lldxf.tagwriter import TagWriter


class ExplicitTags(TagWriter):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.force_optional = True


def main():
    ezdxf.options.write_fixed_meta_data_for_testing = True
    doc = ezdxf.new("R2018", units=ezdxf.units.MM)
    model = doc.modelspace()
    attrs = {"extrusion": (0, 0, 1)}
    model.add_lwpolyline([(15, 10), (95, 10), (95, 60), (15, 60)], close=True, dxfattribs=attrs)
    model.add_line((40, 25, 0), (70, 80, 0), dxfattribs=attrs)
    output = StringIO()
    with patch("ezdxf.document.TagWriter", ExplicitTags):
        doc.write(output)
    Path(__file__).with_name("r2018-explicit-linear-plus-z.dxf").write_text(
        output.getvalue(), encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
