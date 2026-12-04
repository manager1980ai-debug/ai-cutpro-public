# CAD-N R2010 fixtures

Unmodified examples from [CAD-N, revision 20b5515](https://github.com/quanta-guy/cad-n/tree/20b55157fe75d77832dee69d5bbda89b5e7130cc/cad_n/resources/sample_dxf).
The upstream [MIT license](https://github.com/quanta-guy/cad-n/blob/20b55157fe75d77832dee69d5bbda89b5e7130cc/LICENSE)
is kept alongside these files. They are upstream-generated fixtures, **not
manufacturing drawings**; the two features are covered in separate files.

- `04_arc_profile.dxf`: LINE/ARC closed capsule, 80 × 40 mm, no hole.
  SHA-256 `74a2472c296761c394b5ef31bd60eeba0e7d7aed00fe73ecc391b7b4a24d91ff`.
- `02_rectangle_with_hole.dxf`: 100 × 100 mm rectangle, one Ø30 mm hole.
  SHA-256 `4b82e647def7d7f9cd097aef713e0e81aa08e5effe8130f7d6f421ec8036cdee`.

Both store AC1024 and $INSUNITS=4 in the original bytes. Independent ezdxf and
GEOS read the originals and compare the net area and analytic bounds to the
core. Comparison limits: 0.00001 mm² and 0.000001 mm, respectively, for tests
only. These are not manufacturing tolerances or approval for machine use.

Trailing blanks in source linotype descriptions are preserved to retain exact hashes.
