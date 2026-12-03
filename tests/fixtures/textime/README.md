# TexTime mechanical DXF fixtures (CC0 1.0)

Original, unmodified files from [TexTime at 5f4ce34](https://github.com/psykokwak-com/TexTime/tree/5f4ce34eb529ee8ceb9e4849c20cd46fbe09e2b9/hardware/mechanical/40x40), released under [CC0 1.0 Universal](https://github.com/psykokwak-com/TexTime/blob/5f4ce34eb529ee8ceb9e4849c20cd46fbe09e2b9/LICENSE). Millimetres are declared in the originals. The faceplate has 314 open LWPOLYLINE entities with the documented DXF PLINEGEN styling bit; they are edge chains, not closed rings by themselves.

The tests compare read-only contour topology and area from two independent implementations. The external audit samples exact DXF circles/arcs at a stated sagitta and rounds coordinates to a declared numerical grid before GEOS polygonization. It rejects leftover edges and invalid rings. These tests are not a manufacturing or machine-safety approval.
