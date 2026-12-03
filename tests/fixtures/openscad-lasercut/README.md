# External flat fabrication designs

Original bytes from [bmsleight/lasercut at a9815be](https://github.com/bmsleight/lasercut/tree/a9815be6fcca9bc46411409aa503bbb60921264a), distributed with the upstream BSD-2-Clause LICENSE. These are upstream examples of flat tabbed parts, not certified industrial drawings. They do not have a HEADER or declared units. The tests retain the originals, verify they are not accepted as unit-confirmed jobs, then supply an explicit millimetre HEADER **in memory for the fixture only**. No coordinates are edited or scaled.

The independent ezdxf/GEOS check verifies closed, non-touching rings, containment depth and net area from the original edges, without snapping or discarding errors. This corpus covers LINE contours only; it does not qualify curves, tolerances or any physical process.
