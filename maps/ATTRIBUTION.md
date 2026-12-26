# Navarra Speed Circuit

The reference alignment uses **PNOA 2023 · CC BY 4.0 · Sistema Cartográfico Nacional (SCNE)** imagery.

- [Instituto Geográfico Nacional de España historical WMS](https://www.ign.es/wms/pnoa-historico?SERVICE=WMS&REQUEST=GetCapabilities)
- [PNOA annual orthophotos](https://pnoa.ign.es/pnoa-imagen/ortofotos-pnoa-anuales)
- [Creative Commons Attribution 4.0](https://creativecommons.org/licenses/by/4.0/)

`navarra-speedlong.axis` stores a reference line for the telemetry overlay. Its shape is derived from imagery of the earlier layout and aligned to lap distance using the start position and changes in heading. Its alignment has a margin of error relative to the physical track edges.

`navarra-speedlong.surface` describes track edges and kerb sections relative to the reference line. The outlines follow the white markings and edges of the main racing surface. Shadowed sections and junctions are interpolated, and kerb striping is schematic. The derived vector geometry is distributed under CC BY 4.0 with the attribution above.

`navarra-speedlong.diagram` contains the outline and turn labels digitized from a user-supplied schematic. It is aligned to lap distance using the start straight and corner sequence. The app uses it in **Track diagram** mode.
