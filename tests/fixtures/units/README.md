# Independent R2000 unit-conversion fixtures

Three ezdxf exports of one intentionally synthetic two-dimensional drawing.
The drawing contains the same 100 × 50 mm rectangular outline with a signed
90-degree bulge on its bottom edge, plus a 20 mm diameter circle. Source
coordinates are sized for the actual declared feet, centimetres or metres.
`generate.py` reproduces the content; DXF timestamps/IDs can vary.

The .NET tests demand explicit matching unit confirmation and inspect the
scale, arc bulge, circle radius/centre, analytically calculated bounds, area
and nesting. An independent ezdxf/GEOS check rereads the source coordinates
and units, converts them independently, and compares bounds and area. These
are preview tests, not manufacturing or machine acceptance.
