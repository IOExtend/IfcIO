---
title: Public API
---

# Public API Surface

This page summarizes the public types and entry points of the `IfcIO` package.

## Core Model & Hierarchy

| Type | Description |
|---|---|
| `IfcModel` | Model container with project and building names, storeys, materials, and type products. `AllElements` enumerates elements across storeys. `Open`, `Save`, and `SaveZip` handle `.ifc` and `.ifczip`. |
| `IfcElement` | Base BIM product element representing walls, slabs, columns, beams, doors, windows, pipes, ducts, and generic components. |
| `IfcBuildingStorey`, `IfcSpace` | Storeys hold elements and spaces and carry elevations. The model does not expose separate `IfcSite`, `IfcBuilding`, or `IfcProject` objects: their GlobalIds and descriptive attributes are `IfcModel` properties (`ProjectDescription`, `ProjectLongName`, `ProjectPhase`, `SiteName`, `SiteRefLatitude`, `SiteRefLongitude`, `SiteRefElevation`, `SiteLandTitleNumber`, `BuildingDescription`, `BuildingElevationOfRefHeight` and others). |
| `IfcMapConversion`, `IfcProjectedCrs` | `IfcModel.MapConversion` places the model in a projected coordinate reference system (IFC4 `IfcMapConversion` and `IfcProjectedCRS`). It is read from and written to IFC4 files only. |
| `IfcGuid` | buildingSMART 22-character compressed GlobalId encoder/decoder with bidirectional conversion to 128-bit .NET `Guid`. |

An opened site's geographic reference is kept at its original origin when its local placement chain is upright
and the model context's north direction can be preserved. When the model's world coordinate system has standard
axes, its translation is included in the written site origin without changing `TrueNorth`. A site turned about Z
is written with world-aligned axes at the same origin. If the source frame or north direction cannot be preserved,
saving omits the site's latitude, longitude and reference elevation and reports
the omission in `SaveWarnings`. A retained IFC4 map conversion can preserve the spatial datum directly.
If that model context's conversion cannot be written, saving warns and does not use its informational `TrueNorth`
as a replacement.
`ResetCoordinates` (also `ifcio patch --reset-coords`) shifts placed ports and the retained site origin with the
geometry. Ports without a placement stay unplaced, and the site's latitude, longitude and reference elevation
still describe the same point on the site. If the translated site or a placed port would be non-finite, or if
rounding would materially change a body vertex or port's position relative to a retained site, the reset returns
`false` with a zero offset and leaves the model unchanged.
A default site synthesized on save for a new model without site metadata is not a retained datum.
In a file with several sites, the kept site is the first one, or the outermost site above the first
building when that building does not belong to the first site. A building that no site of the file holds is
written directly under the project, beside the site if there is one. If the input has a building but no site,
saving does not add a site unless site metadata has been supplied.
The terrain read from the body of the kept `IfcSite` has the site's GlobalId in the model. Saving writes the terrain
as a separate `IfcBuildingElementProxy` in that site. If the site or another output object keeps the original GlobalId,
the terrain gets a derived GlobalId and saving reports this in `SaveWarnings`. Native terrain from a later merge
input with the same site GlobalId gets a separate occurrence ID, even if the first input has no native terrain.
In an `Extract` or `Merge` result, the retained site's terrain also gets a new GlobalId when another copied object has the site's.
A merge uses the first input's site and building metadata.
When merging, site latitude, longitude, reference elevation and `TrueNorth` are preserved only when contributing
inputs use the same length unit and agree on the geographic reference and its frame. Omitted `TrueNorth` agrees with
explicit positive Y. Otherwise incompatible references are omitted
with a warning in `SaveWarnings`; the merge does not geographically align the inputs.
Site angle properties keep the components in the schema active when the value was read or set. On schema conversion,
saving normalizes legacy minute and second endpoints and reverses longitude's sign between IFC2x3 (positive west)
and IFC4 (positive east). An angle that cannot be represented in the target schema is omitted with a warning.
Without a retained map conversion, the writer places the building at world zero without shifting the geometry.
If an imported building's placement is raised, lowered or tilted, it omits `ElevationOfRefHeight` and reports
the omission in `SaveWarnings`. This also
applies when the source heights cancel exactly but placement rounding moves the imported datum by more than 1 nm.
If the project, site or building GlobalId is already assigned to another output root, the spatial root receives
a new GlobalId and saving reports the collision in `SaveWarnings`.

`IfcModel.SourceSchemaIdentifier` preserves the file's `FILE_SCHEMA` identifier, including any appended numeric
object identifier. `IfcSchema.Ifc4x3` means subset import only: not every IFC4.3 entity is interpreted.
Representations and ports with unsupported placements are omitted and counted in `UnsupportedPlacementCount`.
IFC output and schema migration are not supported for these models, including after extraction.
Unknown, missing or multiple schema identifiers fail model import.

`MapConversion` is read only from the project's 3D geometry context. Its offsets and axis are expressed in
model coordinates, matching the geometry API, unless the source frame is tilted or cannot be absorbed
without losing the map datum. In that case `SourceFrame` exposes the origin and axes in model coordinates.
`ToMapCoordinates` accepts model points in either case. It accounts separately for the placement-to-model
transform used by geometry import and the WCS-relative map operation in IFC placement coordinates. A newly
constructed conversion acts directly on model coordinates. IFC4 export writes the conversion relative to its
written context; replacing a tilted conversion with a new one uses horizontal context axes. Assigning an
imported conversion with an explicit `SourceFrame` to another model keeps that conversion's source context.

When import normalizes project lengths, it adjusts only the scale of the written operation; target coordinates
stay in the named CRS's units. An omitted `MapUnit` stays omitted even when the project has no length unit.
Explicit map unit definitions are retained, even for units outside `IfcLengthUnit` (such as US survey feet);
`MetresPerMapUnit` reports their conversion to metres. A recognizable SI map unit with an omitted derived
dimensions slot is rewritten with `*`.
IfcIO does not resolve CRS names against a projection database. An operation on another source (such as a 2D Plan
context) is not promoted to the Model context; its omission is reported in `GeometryImportWarnings` and
`SaveWarnings`. An unlisted context does not supply the geometry or site frame unless the project's context
list is omitted or empty. Even then, a map operation on that context does not suppress the site's geographic
reference. An unreadable bound conversion is reported on import. An invalid conversion on save, or one
omitted because the output schema is IFC2x3, is reported in `SaveWarnings`.
For georeferenced IFC4 saves, supported local placements keep the site, building and storey datums in the
written context. Products with baked world geometry compensate for the spatial parent and context instead.
Saving refuses a required placement if it cannot be represented with finite values, if reparenting
would move a spatial datum, or if cancelling the spatial placement would move the baked geometry or ports.

Extract and multi-input merge copy the map conversion and projected CRS rather than sharing them with
the source. Merge does not align coordinates: it rejects mapped inputs with different frames or project
length units, and rejects mixing mapped and unmapped inputs. Frame comparison allows roundoff in the origin
and axes, including after a save and reopen. Map operations are compared by what they do:
an omitted axis equals `1.,0.`, an axis equals its normalized form, and offsets may differ by a micrometre
(or by `0.000001` in target coordinates when the map unit is omitted).
Merge treats an omitted map unit as equivalent to an explicit metre for WGS 84 / UTM zones
(`EPSG:32601`–`32660` and `EPSG:32701`–`32760`). For those same identifiers, omitted projection and zone
labels are equivalent to `UTM` and the corresponding zone number, with or without its hemisphere suffix.
Other CRS identifiers still require matching projection and zone labels. Merge does not substitute the project
length unit for an unknown map unit. The output keeps the first input's CRS declarations, including omissions.
Storeys with different effective mapped placements remain separate even if their names or elevations agree;
origins within a micrometre count as equal. A storey with an omitted placement follows its building's frame,
which falls back to the site only when the building belongs to that site, or to the project frame otherwise.
The storey given to a file without storeys has no placement of its own, so it joins a storey of its name or
elevation, adopting that storey's placement and recorded or omitted elevation.
To merge using local coordinates only,
explicitly clear the map conversion on every input first.
`IfcPatch.ScaleModel` leaves the map conversion and the placement frames retained for mapped sites, buildings
and storeys as they are. Bodies, placed port positions and elevation attributes are scaled.

Import includes concrete `IfcProduct` occurrences with a `Body` shape in the declared schema, including
`IfcSite` terrain. Other spatial objects and ports still use their dedicated import paths; type definitions
are not occurrences. On save, product aggregations and nests are flattened: parts without direct containment use
their parent's current container, even after a storey reassignment, also in the results of `IfcPatch.Extract` and
`IfcPatch.Merge`. A part whose parent `Extract` leaves out follows the nearest selected element above it. An element
explicitly contained in a space is saved in that space's storey (or the first storey if the space has no known storey),
not in its assembly's container. Explicit containment in an unsupported spatial entity, such as an
`IfcExternalSpatialElement`, also blocks inheritance from the assembly; the element uses the first storey on import
and `IfcModel.SaveWarnings` reports the remapping on export.
The original element classes, hosts of imported openings and elements with ports can still be read without a
body. Additional classes retain their IFC type in memory; IFC export can fall back to `IfcBuildingElementProxy`.
An imported occurrence without direct containment uses the container of the element whose opening it fills,
including when it is attached for the first time after import. Explicit containment takes precedence.
An imported filling taken out of its opening is saved where the model lists it. A filling that `Extract` copies
without the element whose opening it filled keeps that element's container until it is attached to a new opening.
A filling that no storey lists is contained with the listed element above it, and a listed filling without its own
containment in such a filling's opening follows that element too.
An element that a file contains directly in its `IfcSite` or `IfcBuilding` is read into the first storey and saved
in that site or building again while it stays there, with its placement relative to the same spatial element, or to
its opening for a filling, also in the `IfcPatch.Extract` and `IfcPatch.Merge` results that keep its host. The terrain
read from the body of the kept site is contained in that site, and the products that the site itself aggregates or
nests follow it.
`IfcModel.AddElement` and `IfcApi.Spatial.AssignContainer` put an element in the storey they are given, also when that
is the first storey; adding it to another model leaves its own model unchanged. The model writes one site and one building;
an element read from another site or building of the file is saved in its storey and reported in
`IfcModel.SaveWarnings`. A model from `IfcPatch.Merge` has one building too, and one site if the first input's model
writes one, and retains the direct or inherited containment of elements in an input's written site or building. Those
elements are listed in the merged model's first storey, as they will be when the result is reopened. When the merged
model has no site, elements of another input's site are saved in their storeys and reported in `SaveWarnings`.

IDS attribute facets and occurrence selectors read `Description` and `ObjectType` from the occurrence,
not from its assigned type. For `IfcSpace`, `Description` and `SpaceNumber` refer to the same IFC field.

In IFC2x3 and IFC4, `IfcModel.TypeProducts` includes concrete product types even when they have no
occurrences. Project declarations for IFC4 types, `IfcTypeProduct.ApplicableOccurrence`, and omitted
imported tags survive an IFC4 round trip. A compatible written occurrence, including an `IfcSpace`, keeps
its type assignment. Declarations in an `IfcProjectLibrary` are not exported; their omission is reported.
After serialization, `IfcModel.TypeProductWriteWarnings` lists incompatible links and
type data left out of the file or changed in it; the CLI prints these warnings (the first 100) to standard error
after it saves IFC. Type property sets keep supported single values and their descriptions. Across schema changes,
compatible nominal datatypes are retained with unit conversion where supported; a datatype change is reported.
No empty property set is written. IFC4 requires unique names among a type's property sets: same-named sets with matching descriptions and
compatible properties are combined. Conflicting sets keep their supported data under a unique name and generate a
warning. IFC4 type dimensions use the written project units when conversion is supported.
A type keeps its classification references (`IfcTypeProduct.Classifications`) and its material, material layer set
or material profile set; unsupported type material associations are reported. `SaveWarnings` also identifies
unsupported occurrence material overrides, which can leave the occurrence inheriting its type's material.
IFC4 cannot associate materials with an `IfcSpace`, `IfcSpaceType` or `IfcSpatialZoneType`; export omits those
links and reports them in `SaveWarnings`. IFC2x3 keeps valid material links on spaces and space types.
An imported profile set with an unreadable or unsupported member (such as `IfcMaterialProfileWithOffsets`)
is omitted in full, including any usage of that set. The omission is reported in `TypeProductWriteWarnings`
(types) or `SaveWarnings` (occurrences).
IFC2x3 profile sets with multiple materials are exported as an ordered `IfcMaterialList`. Existing material lists
are retained on types and occurrences until the caller sets their `Material` property.
IFC4 retains the profile's planar placement, the separate descriptions and categories of material profiles
and their materials, and the profile member's optional priority. Usages retain omitted cardinal points
(the API getter returns 5 until set) and optional `ReferenceExtent`. Merge converts profile dimensions, offsets
and extents to the first model's length unit without changing the source models. It refuses a merge if these
values cannot be converted.
Mixed-unit Merge also converts layer thicknesses and usage offsets. An omitted layer material stays omitted until
assigned. Invalid layer material references or unreadable required usage offsets are reported, not defaulted.
Unknown and omitted layer ventilation values are retained until `IsVentilated` is set. IFC4 also retains a layer's
`Category` and `Priority`. IFC2x3 requires strictly positive layer thicknesses, so zero-thickness membranes are left out
of a set saved to IFC2x3, with an entry in `SaveWarnings`; a set of membranes only is replaced by its materials.
A source layer set with unsupported or missing
members is omitted as a whole;
type and occurrence omissions are reported in `TypeProductWriteWarnings` and `SaveWarnings`, respectively.
Types that share a `GlobalId` are written as one entity only when these agree too.

IFC4 export writes `IfcDoorType` or `IfcWindowType` instead of the deprecated `IfcDoorStyle` or `IfcWindowStyle`,
even for catalogue entries. Conversion in either direction keeps compatible operation or partitioning values and
`ParameterTakesPrecedence`. IFC4 also writes a legacy bare `IfcTypeProduct` as an `IfcBuildingElementProxyType`,
retaining the assignment only for compatible occurrences. Other product types keep attributes and enumeration values
supported by the target schema. When mapping `USERDEFINED` to IFC4 requires a missing `ElementType`, export writes
`NOTDEFINED` and reports the omitted classification.
Unsupported populated attributes (for example, `SOLIDWALL` on a wall type saved to IFC2x3) and fallback type classes
are reported in `TypeProductWriteWarnings`.

Types with the same explicit `GlobalId`, as in merged models, are written once if what is written of them agrees.
If it differs, each later definition is written with a replacement `GlobalId` and keeps its elements, and a warning
names it. The same applies to a type whose `GlobalId` another object of the model has. Replacement IDs are stable
across repeated saves of an unchanged model.

`IfcModel.LengthUnit` controls the declared unit of geometry and storey elevations. IFC import keeps recognised
millimetres, metres, feet and inches in the model; other supported length scales are converted to metres.
`IfcModel.AngleUnit` controls the IFC plane angle unit, but `IfcRevolvedAreaSolid.Angle` is always in radians in memory.
If the file has no usable plane angle unit, the reader assumes radians. Length quantities are read in the same
length unit as geometry. Element quantity sets use square metres for areas and cubic metres for volumes, both
in the model and on export. Import uses the quantity's explicit unit before the project's corresponding default
and assumes square or cubic metres only if neither is declared. An unsupported or invalid unit is not treated as
absent. Quantities with unusable units or values are omitted and reported by `Validate()` (`IFC_QUANTITY_IMPORT`).
`IfcModel.CalculateAllBaseQuantities()` uses these same units; the standalone `IfcQuantityCalculator` uses powers
of the geometry's length unit.

Mixed-unit merge rejects non-finite converted storey elevations or length quantities, and void shells
that would touch another shell (including a solid island) after rounding. It also refuses conversions that
would round an operand onto a clipping plane and erase its cut or intersection, or would use a Boolean preview
with unreadable operands in place of the complete body. These checks do not cover every
detail as thin as the rounding of its coordinates. `IfcPatch.OffsetCoordinates`
leaves the model unchanged if an extrusion, revolution or Boolean body cannot be moved safely. An overlapping
curved Boolean is not replaced by a tessellated preview when its operands cannot be retained: the preview can
miss a cut even when its mesh is closed.
`IfcPatch.ResetCoordinates` measures retained bodies rather than stale display meshes, and rebuilds stale
displays when it moves them. It translates a Boolean mesh known to match the current operands without
remeshing it, since a coarser evaluation could miss small cuts. After editing Boolean operands, assign the
updated display to `IfcElement.Mesh` if you have one.
It compares horizontal distance to the threshold in metres and returns the applied offset in model length units.
`ResetCoordinates` (`ifcio patch --reset-coords`) replaces the IFC4 map conversion with an adjusted copy and translates placed ports
and retained site, building and storey datums with the bodies, keeping their projected positions unchanged.
It refuses a reset before changing the model if the map offsets would overflow or the written placements
would move a projected spatial datum or placed port. If no map conversion is present, retained IFC4 spatial
frames still shift in memory, so a conversion assigned after the reset uses those recentered datums.
`OffsetCoordinates`
(`ifcio patch --offset`) leaves the map conversion unchanged and moves the bodies on the map as well.
When a patch cannot evaluate a retained Boolean, `IfcElement.BooleanPreviewWarning` describes the failure.
Merge and scale use a preview of the converted operands rather than an out-of-date mesh; the converted
Boolean operands are still saved.

Older IfcIO exports declared degrees but stored revolved-solid angles in radians. Normal reads trust the IFC unit
declaration. For a file known to have this legacy error, use
`IfcModel.Open(path, new IfcReadOptions { LegacyIfcIoRevolvedAnglesInRadians = true })`, then save the model, or run
`ifcio patch old.ifc --legacy-ifcio-radian-sweeps -o repaired.ifc`.

Older IfcIO exports stored L-section placements at the outer corner. To preserve the original geometry in a known
legacy file, read it with `IfcModel.Open(path, new IfcReadOptions { LegacyIfcIoLShapePositionIsCorner = true })`
and save, or run `ifcio patch old.ifc --legacy-ifcio-l-shape-corner -o repaired.ifc`.
Subsequent reads of the repaired file use the standard bounding-box centre.

Factory methods allocate element IDs across a model's storeys, including after import. Create storeys with
`IfcModel.AddStorey`, or pass a caller-created storey to a model factory before calling its own factories.
Factory calls reserve IDs already in the registered storeys' element and space lists. Export avoids collisions
among generated product GlobalIds and does not rewrite explicit GlobalIds.

### Converting model length units with materials

`IfcPatch.ScaleModel` scales geometry and material layer lengths but leaves material profile dimensions and usage
extents unchanged. `SaveWarnings` flags this on the scaled model, and on `Extract` and `Merge` results that keep
those profiles. Do not use `ScaleModel(0.001)` followed by setting
`LengthUnit` to convert a model with those materials. Instead, merge the unscaled model into a first model that
uses the desired unit:

```csharp
var source = IfcModel.Open("millimetres.ifc");
var target = IfcModel.Create(source.ProjectName, source.Schema);
target.LengthUnit = IfcLengthUnit.Metre;
target.AngleUnit = source.AngleUnit;
var converted = IfcPatch.Merge([target, source], source.ProjectName);
converted.Save("metres.ifc");
```

This is a merge, not an in-place unit change: the first input supplies the project's spatial context. If the
source's site, building or georeferencing must be retained, do not use a blank first model as a substitute for
that context.

### Classifications

`IfcElement.Classifications` holds classification associations on exported elements, openings and spaces, and
`IfcTypeProduct.Classifications` those on element types.
Both writer schemas retain item references and system edition dates. On IFC4 round trips an entire system
can be associated without an item (`IsSystemAssociation`). `ParentReference` exposes the immediate parent
of an item, while `Classification` resolves the system at the top of the chain. IFC4 also retains the system
description, URI and ordered reference tokens, and the item's description and sort key. IFC2x3 retains
`IfcClassificationNotation` associations as `NotationFacets`, distinct from external item references.
Saving refuses a notation whose source facets are linked to in-model `IfcClassificationItem` records:
IfcIO exposes the labels on import but does not preserve the connected item hierarchy.
An IFC2x3 export containing a notation or a classification edition date does not claim Coordination View V2.0.

Cyclic classification sources are rejected, and ordinary item references must have an identification, location
or name before saving. When changing schema, the writer refuses to flatten IFC4 parent chains, replace direct
IFC4 system associations with item references, or convert IFC2x3 notation facets to IFC4. IFC4-only descriptive
fields have no IFC2x3 counterpart and are omitted when writing IFC2x3.

## Geometry & Representation

| Type | Description |
|---|---|
| `IfcMesh` | Triangle mesh with double-precision vertices, triangle indices, and a bounding box. |
| `IfcModel.UseTessellationInIfc4` | Controls whether mesh export uses the STEP entity `IFCTRIANGULATEDFACESET` in IFC4. Meshes can also be written as `IFCFACETEDBREP`. These are STEP entity names, not public .NET types. |
| `IfcProfileDef` | Base type for rectangular, circular, elliptical, trapezium, arbitrary closed polygon, I-, L-, and U-shaped profiles. |
| `IfcExtrudedAreaSolid` | Extrudes a profile and exposes a triangulated mesh through `ToMesh`. |

Elliptical profiles require two positive finite semi-axes and a finite 2D centre and rotation.
Trapezium profiles preserve the two edge lengths, height, horizontal top-left offset, and placement in IFC2x3 and IFC4.
The centre of the trapezium's bounding rectangle is the origin of its 2D placement.
IFC2x3 and IFC4 export reject invalid values.

IFC4 and IFC4.3 import `IfcMirroredProfileDef` with a sharp rectangle, a trapezium, a sharp U- or Z-section parent,
a sharp or root-filleted L-, T- or symmetric I-section parent, or a sharp or rounded lipped C-section parent, in ordinary extrusions,
including separated children of `IfcCompositeProfileDef`. The implicit mirror follows the parent's rotation
and translation. Single profiles can be retained as equivalent closed polygons, not as new public parametric
profile types. Mirrored rectangle, trapezium, I-section and root-filleted mirrored L- and T-section sweeps compose the reflected
parent and sweep placements before forming vertices and retain the resulting mesh, as do composite sweeps. A C-section with omitted radius remains sharp;
explicit zero retains its outer bends, and fitting positive radii retain both inner and outer bends (128 chords/full turn).
Mirrored L-, T- and I-sections retain their one, two and four fitting root fillets respectively, at the same chord count.
Unresolved bends, other fillets, edge radii, slopes, other parent types, nested mirrors,
tapered sweeps and revolutions are not supported in this path. Invalid or collapsed geometry is reported as skipped.

For faceted faces, the reader triangulates planar concave bounds and holes without adding vertices. Disjoint
bounds remain separate regions. Invalid contours or faces that exceed the triangulation work limit are omitted.
IFC4 and IFC4.3 `IfcPolygonalFaceSet` import also triangulates indexed polygons and interior holes,
honours optional `PnIndex` remapping, and omits malformed faces. It keeps the resulting triangle mesh,
not the original indexed polygon groups. Faceted items with omitted faces or shells, and polygonal and triangulated
face sets with omitted faces, are reported in `IfcModel.GeometryImportWarnings` and do not count as a complete body or fallback.

`IfcSweptDiskSolid` import meshes the circular section with 16 sides along a 3D directrix: `IfcPolyline`,
`IfcIndexedPolyCurve` (line and arc segments, IFC4 and later), `IfcTrimmedCurve` of an `IfcLine` or `IfcCircle`
(trimmed by parameter or point, either sense), and `IfcCompositeCurve` of those with connected segments and either
`SameSense`. Arcs are flattened into 24 chords per full turn. The reader honours `StartParam` and `EndParam`, the
optional `InnerRadius`, mitered joints between chords and legs, and end caps square to the directrix. Parameters
follow the schema: one unit per polyline leg, one per indexed arc, and for a trimmed curve the distance between its
trims counted from the first one (angles in the project plane angle unit for a circle, multiples of the vector
magnitude for a line). A composite curve adds up the lengths of its segments. A collinear `IfcArcIndex` is read as a
polyline. `IfcSweptDiskSolidPolygonal` rounds each bend of its trimmed polyline with `FilletRadius` (at least the
disk radius, and short enough to fit on its legs; zero leaves the bends sharp). A path that returns to its start is
a closed ring: the seam is joined without caps and the twist that parallel transport accumulates around the loop is
spread along it. When sweeping a whole `IfcPolyline` or `IfcIndexedPolyCurve` with enough points to form a ring,
the reader joins its endpoints if the gap is at most one thousandth of the disk radius. Other curve types
(ellipses, B-splines, trimmed polylines, alignment curves), circles in 2D
placements, disconnected composite curves, paths that double back, and bends tighter than the disk radius are not
read, and the item is reported as skipped. Distinct trim endpoints are retained even on short disks. A disk
that collapses under a product placement or representation mapping is reported as skipped. Circle trims
may span at most one turn. A full parameter turn still closes when angle-unit conversion rounds it slightly
below one turn; a distinct near-full trim stays open. Each directrix is limited to 65,536 expanded line or arc
pieces before trimming. Input curves must not self-intersect; the mesher checks adjacent miters, not intersections
between distant parts of the sweep.
A readable `Body-FallBack` takes precedence when the primary body has unreadable items or an unreadable Boolean operand.

`IfcFacetedBrepWithVoids` import triangulates the faces of the outer shell and of each void shell like an
`IfcFacetedBrep` and merges them into one mesh. IFC defines void shell normals to point into the void;
a void written the other way round is reversed, so the mesh always faces away from the material. A void shell
without readable faces is left out and reported in `IfcModel.GeometryImportWarnings`, while an unreadable outer
shell leaves the item unread.

`IfcAdvancedBrep` and `IfcAdvancedBrepWithVoids` import tessellates `IfcAdvancedFace` bounds. Faces on an
`IfcPlane`, `IfcCylindricalSurface` or `IfcConicalSurface` follow their surface, with the edges of
`IfcLine`, `IfcCircle`, `IfcEllipse` and `IfcPolyline` geometry; circles and ellipses use at most 15° per segment.
NURBS (including rational B-splines) and other surfaces such as spheres, tori, extrusion and revolution surfaces
are not tessellated on the surface. If possible, their faces are triangulated as polygons of their bounds, as are
faces whose bounds do not lie on their cylinder or cone. Unsupported edge curves become straight chords.
Faces that cannot be triangulated and void shells with no readable faces are omitted. This includes a band bounded
by two coaxial circles with no seam edge when it cannot be tessellated on its surface or as a boundary polygon.
An advanced brep with omissions makes its body incomplete, including inside a mapped representation: a complete
`Body-FallBack` wins, otherwise the reader keeps the usable partial mesh. Omissions and approximations are
reported in `IfcModel.GeometryImportWarnings`; an advanced brep with no readable outer face is not imported.

`IfcExtrudedAreaSolidTapered` import moves each vertex of the swept area in a straight line to the matching vertex
of `EndSweptArea`, which lies in the same plane shifted by `Depth` along `ExtrudedDirection`, so the volume of
similar profiles is that of a frustum. Independently defined profiles must have no voids and the same number of vertices
(16 per circle or ellipse); any other combination, a non-positive depth, or a direction in the profile plane is
reported in `IfcModel.GeometryImportWarnings` and in `RepresentationImportWarnings` and the item is not imported.
An AREA `IfcDerivedProfileDef` can also define the end when it directly references the start profile and
uses a uniform 2D Cartesian transformation operator with default axes and zero translation. Its positive,
finite scale (1 if omitted) is applied to the already placed profile about the section origin. That form
also supports polygonal profiles with voids, sharp rectangular hollow profiles, and circular hollow profiles;
outer and inner walls are connected to the corresponding scaled edges. Circular hollow profiles use at least
64 segments, as for ordinary hollow circle extrusions.

`IfcRevolvedAreaSolidTapered` (IFC4 and later) supports partial positive turns with rectangular AREA
profiles that share the same orientation and remain strictly on one side of a coplanar rotation axis.
The matching corners are interpolated in cylindrical coordinates over 24 angular intervals (refined up to 6144 if needed to certify non-crossing sections and keep volume within 1%), capped,
and placed in the model; the writable IFC4 round trip saves the mesh, not the original parametric solid.
Other profile types, axis-touching profiles and full turns are diagnosed rather than approximated.
If placement collapses the gap between a taper's caps, a Boolean may still be imported when
its evaluated result is empty or provably separated from both original end wedges. The IFC4
writer retains the evaluated mesh, not an operand whose caps would overlap after placement.
Every nonempty recovered result must retain its transformed volume after placement, even when a disjoint union needs no datum shift. If a tapered operand would collapse or materially change volume in the written product frame, a complete, closed evaluated result is written as mesh instead of retaining the damaged Boolean operand.
Roundoff-scale collinear Boolean triangles may be retriangulated without changing vertices,
provided the repaired result remains closed and retains its volume.

`IfcModel.RepresentationImportWarnings` identifies missing representations or unreadable items by their original
STEP IDs and item type when known. It includes failed items in a body that used `Body-FallBack`, but not
unselected alternatives or individual faces within a usable mesh. Extraction and merge retain the warnings as
source diagnostics rather than revalidating the selected geometry. `SourceName` is a label, not a unique file ID;
pass distinct model names when identical filenames need to be distinguished. CLI geometry commands report the
warnings on standard error, and `Validate()` includes them as `IFC_GEOMETRY_IMPORT`.

`IfcModel.GeometryImportWarnings` adds a sentence for each item that was imported only approximately or not at
all, with the reason: for example faces of an advanced brep tessellated as their bound polygons, or a tapered
extrusion whose start and end profiles have different vertex counts. The CLI reports a rejection reason only
once across its diagnostic streams when it already belongs to an element's skipped item. `Validate()`, extraction
and merge retain the model-wide warnings.

For skipped area extrusions and revolutions, including tapered solids, `SweptProfileId` records the starting
profile reference and `SweptProfileType` identifies its type when recognized. Missing and invalid references
are reported separately. The CLI prints each warning to standard error and totals skipped representation items
by recognized profile type. An element may still have geometry from another item or a fallback representation.

A body that lists several items imports every readable item into one mesh, each at its own placement; an item
that cannot be read is left out and the rest of the element is kept. `IfcModel.SkippedRepresentationItems`
lists each left-out item (and each representation that the product lists but the file lacks) with the product's
STEP ID, `GlobalId`, name and type, the representation's STEP ID, identifier and type, the item's STEP ID and entity
type, and the `Reason`: an unsupported entity type, a profile or directrix that cannot be read, or the reader's own
sentence such as the vertex counts of a tapered extrusion. Unlike `RepresentationImportWarnings`, which names a
shared item once, it lists the item for every element that uses it, for example through the same
`IfcRepresentationMap`; the same item is listed once per element however often the element uses the map. Items of
a `Body` that a complete `Body-FallBack` replaced are listed too. The `ToString()` of an entry is one line.
`IfcModel.RepresentationImportSummary` totals the import: elements with geometry, elements with skipped items,
items imported (a map counts its items once per use), items skipped by entity type, and representations that were
missing. The CLI prints one line per skipped item (the first 100) and the summary line on standard error.
`Validate()` and the scene adapter still report the per-item warnings only. STEP IDs refer to the source file, so
extraction keeps the entries of the source model and merging concatenates them with their `SourceName`. Geometry
that triggers a protective limit still makes `Open` throw `InvalidDataException`: cyclic or deeply nested mapped
items and Boolean operands, expansion past the vertex budget, and an invalid Boolean operator.

The repository README tabulates the supported representation items. `tests/IfcIO.Tests/Fixtures/Representations`
holds a small synthetic IFC file for each reader: a representation map used twice at different transforms, a
polygonal face set with an opening, a faceted brep with a void, swept disks along a polyline and a curve, tapered
extrusions, an advanced brep cylinder, one element with several item types, and a file whose CSG solid is
unsupported. `RepresentationSampleTests` opens each file and checks its bounding box, vertex and triangle counts,
volume, winding and diagnostics, and `ifcio info` prints the diagnostics for any of them. Each file passes the
EXPRESS rules of its schema (`python -m ifcopenshell.validate --rules`).

Imported meshes use world coordinates. If a swept body cannot be represented by one equivalent parametric
solid, the reader keeps its placed mesh instead; IFC export writes that mesh rather than a partial or
misplaced solid. Boolean operands also use placed meshes where necessary. The mesher evaluates `DIFFERENCE`,
`INTERSECTION` and `UNION` with solid, faceted, triangulated and nested Boolean second operands, and `DIFFERENCE` and
`INTERSECTION` with `IfcHalfSpaceSolid`, `IfcBoxedHalfSpace` and `IfcPolygonalBoundedHalfSpace` (polyline or
straight indexed-curve boundary). Both operands must be closed, consistently wound meshes; the result is closed and
plane clips get faces on the cut plane. A plain half-space clip of an open first operand trims its faces without
capping them. The enclosure of `IfcBoxedHalfSpace` does not change the result, as IFC specifies.
`IfcModel.BooleanImportWarnings` lists skipped operands (such as bounded half-spaces with arc or composite-curve
boundaries) and operations not evaluated in the mesh: open operands, `UNION` with a half-space, and operations that
exceed the work limit, which keep the first operand. These diagnostics refer to the source IFC, including after
extraction.
IFC export rejects compound Boolean bodies and Boolean results with missing operands rather than
writing a mesh that drops the operations or an invalid STEP reference.

Openings (`IfcRelVoidsElement`) are kept separate from their host: `IfcElement.GetEffectiveMesh` and IFC export use
the uncut body. `IfcElement.GetCutMesh(out int uncutOpenings)` returns the body with the openings' bodies subtracted,
as IFC defines the shape of a voided element. It needs closed shells with consistent triangle winding.
Disjoint groups of opposite-wound shells are normalized separately. If their bounds overlap, as they do when an
inner shell defines a cavity, the cut is skipped. Failed cuts are counted in `uncutOpenings`. The cut faces are
split along the openings' planes. The `IfcIO.Scene` adapter uses the cut mesh; the
frozen GLB, OBJ, HTML viewer, clash and diff features keep the uncut body.

The reader uses standard IFC sweep coordinates. Older IfcIO exports that encoded a tilted authored extrusion
without its profile frame, or a translated revolution's axis in absolute coordinates, may reopen differently.
New exports write the extrusion frame and the revolution's local axis explicitly.
Revolutions whose axis does not lie in the authored profile plane are exported as a mesh.
For non-tessellated mesh export, disconnected closed shells are written separately and open meshes use a surface model.

`IfcRoundedRectangleProfileDef` preserves the centre, rotation, dimensions and corner radius on IFC2x3 and IFC4
read and write. Its radius must be positive and no greater than half either dimension. Meshes approximate
the four arcs with segments; area and perimeter calculations use the exact rounded profile.

For an `IfcEllipseProfileDef`, `IfcQuantityCalculator.ComputeProfilePerimeter` evaluates the
complete elliptic integral with normalized semi-axes rather than using mesh segments. Area remains analytic; perimeter
and ordinary perpendicular extrusion surface quantities are independent of the profile placement.

## Properties

| Type | Description |
|---|---|
| `IfcPropertySet` | A named set of properties of an element. `Properties` holds properties of every kind below, in file order. `GetValue` and the `Add` overloads work with single values; `Find` returns a property of any kind by name. |
| `IfcProperty` | Base type of the property kinds, with `Name` and `Description`. `ToString` gives the property's value as text. |
| `IfcPropertySingleValue` | One value with its IFC type. |
| `IfcPropertyEnumeratedValue` | Values chosen from an `IfcPropertyEnumeration`, which lists the allowed values and can be shared by several properties. |
| `IfcPropertyListValue` | An ordered list of values of one type. |
| `IfcPropertyBoundedValue` | An upper bound, a lower bound and a set point. IFC2X3 has no set point. |
| `IfcPropertyTableValue` | Pairs of defining and defined values, with an expression and, in IFC4, a curve interpolation. |
| `IfcComplexProperty` | Nested properties of any kind, with a `UsageName`. |
| `IfcValue` | One value of a property: `Type`, such as `IfcLabel` or `IfcLengthMeasure`, and `Value` as text. |

An unchanged imported value keeps its supported IFC type and unit when the model is saved in the schema it was read from.
Lengths, areas, volumes and plane angles are converted to the written project unit. `IfcNumericMeasure`,
`IfcCountMeasure`, `IfcContextDependentMeasure`, `IfcReal` and `IfcInteger` can keep a validated explicit unit without implying a project default.
A schema change keeps a copied unit when its definition is valid and its meaning is unchanged in the target schema.
Monetary units translate between IFC2X3 currency enum members and IFC4 labels where the target can represent the currency.
Imported `IfcValue.Type` identifies the original
wrapper (some names use uppercase STEP spelling). A text-only edit to an imported list, range, table or enumeration value
keeps the type and unit when the edit is valid for that type. The legacy single-value edit behavior is unchanged.
Authored types `IfcInteger`, `IfcReal` and `IfcBoolean` are written when the text is valid, otherwise as `IfcText`.
Values sharing one slot are written as text when their types or units cannot be written together. An enumerated value
without an enumeration reference can keep mixed types. Enumeration membership compares the IFC type and exact value,
including units for imported measures. Saving refuses a unit-bearing selection
that cannot be matched or, without an enumeration reference, preserved in the written project units. When a referenced
enumeration's allowed measures cannot keep their type and unit, it is written as text, including its selections, and
`SaveWarnings` names it. An enumeration's name is unique in a file: a different enumeration with a name already used is
written with " (2)" or a higher number after it, the name shortened so that the result fits the 255 characters of an
`IfcLabel`.
Saving also refuses a table or enumeration whose distinct values would collapse to one written key, or a range whose distinct numeric
bounds would become equal when converted to the written project unit. A table is written up to its shorter column
and keeps the first pair for each genuinely equal defining value.
IFC4 lists, ranges and tables keep their declared units even when their values are omitted.

Complex property traversal skips edges back to an ancestor. IFC4 shared property references remain shared on read and
write, and within each input model's copied occurrence and group properties in Extract and Merge. Saving as IFC2X3 writes separate
copies to respect its one-parent limit. IFC2X3 export refuses expansion beyond 16,384 repeated visits to shared children
within each top-level complex property of a set. Flat sets and unique children do not consume this budget.
Setting `Value` on a shared property object changes it for every element that
holds it; `IfcPatch.SetProperties` and CSV import change only the elements they are applied to. Opening and saving support up to 32
complex properties on a path and refuse deeper trees rather than truncating them. Saving keeps distinct children with
the same name for compatibility and reports the IFC rule violation in `SaveWarnings`. Type comparison and diff ignore
the order of differently named complex children, not the order of list or table values. Diff compares children with
the same name in their original order. It compares values in structured slots by IFC type and unit, using physical
magnitude when it can compare units by scale; its displayed before and after values are still text.
Display text, including the HTML viewer and the old/new values in the diff, visits at most 10,000 nested entries per complex
property. Shared children count each time they are reached. A limit ends the text with `... (display limit reached)`;
this does not remove properties from the model or its STEP export. Diff compares property values separately, visiting
each pair of shared nodes once. If a comparison exceeds 100,000 child edges across those pairs, the diff includes the
element under `Modified` with an `Incomplete` property result rather than treating it as unchanged.
In IFC2X3, an empty list, enumerated value or table and a range without a bound are not written; neither is an empty
complex property in either schema, nor a property set that is left with no property.
`SaveWarnings` reports IFC4 set points and curve interpolations omitted in IFC2X3, even if the property is not written.
`IfcPropertyReferenceValue` is not read. Unsupported members of type property sets, including nested children, are
reported in `TypeProductWriteWarnings` on save.

## Import & Export

| Type | Description |
|---|---|
| `StepReader`, `StepFile`, `StepEntity` | Read and inspect STEP headers and entity records. Model interpretation is handled by `IfcModel.Open`. |
| `StepWriter` | Writes STEP headers and entity records. |
| `IfcGlbExporter` | Binary glTF 2.0 exporter generating specification-compliant `.glb` files with PBR materials. |
| `IfcObjExporter` | Wavefront OBJ geometry exporter with MTL material library generation. |

Model import builds a case-insensitive index for its type queries. Public `StepFile.OfType` follows the mutable
`StepFile.Entities` dictionary, including edits during enumeration. Typed `StepEntity` accessors parse slices
lazily; `Arguments` materializes the full string list on demand. Model import does not retain the temporary
`StepFile` or stream model objects incrementally.

STEP files select the ISO 8859 page mappings for string escapes from the `FILE_DESCRIPTION` implementation level.
`StepWriter.Unescape(string)` and manually constructed `StepEntity` objects use the legacy .NET page mappings instead.

`IfcArbitraryProfileDefWithVoids` supports `AREA` extrusions with closed 2D `IfcPolyline` rings in IFC2x3,
IFC4 and IFC4.3. In IFC4 and IFC4.3, outer and inner rings can also use straight `IfcIndexedPolyCurve`
boundaries, in point-list order or with continuous `IfcLineIndex` segments. A profile can mix both
ring representations. Indexed rings accept `SelfIntersect` set to `.F.` or omitted with `$`. An open
or intersecting ring, an indexed arc, or an invalid flag causes the swept item to be skipped.

Interior rings remain holes in the mesh. IFC2x3 and IFC4 export write retained parametric profiles
with closed `IfcPolyline` rings and use meshes for placements that cannot be retained as parametric
solids. IFC4.3 import is read-only. Validation reports authored revolutions with voids as unsupported.

`IfcCircleHollowProfileDef` extrusions preserve the bore, wall thickness and profile placement. IFC2x3 and IFC4
write the typed profile when it can be retained as a parametric extrusion. Model validation reports revolutions
of circular hollow profiles as unsupported.

### Materials

`IfcElement.MaterialConstituentSet` holds the material inventory from an IFC4 `IfcMaterialConstituentSet`
or a legacy `IfcMaterialList`. When an element has no material association of its own, import resolves
the material assignment (single material, layer set, profile set, constituent set or list) on its type.
Saving keeps that association on the type without adding a second association to an occurrence that inherits it.
An explicit occurrence assignment takes precedence, including a constituent set that overrides a single type material.
A bare layer or profile set stays bare until alignment is explicitly assigned.
An imported profile usage with no cardinal point writes it as omitted until `CardinalPoint` is set,
even though the getter returns the default `5`.
IFC4 saves retain the reference extent of an imported profile usage, including omission. An extent that is
not positive is omitted with a warning in `IfcModel.SaveWarnings`.
The 2D placement of a supported material profile is preserved on save.
When an imported extrusion and its material reference the same supported profile, an IFC4 parametric save
uses that shared definition even when the extrusion is an operand in a Boolean tree. Extracting the element or
merging it into a model with a different length unit preserves the link. In the model each extrusion has its own
profile object: editing or replacing it changes that extrusion only, which is then saved with its own definition.
Polyline boundaries are read as complete point lists, including STEP print separators. A missing point
or coordinate makes the boundary unsupported; the reader does not drop vertices or substitute zero.
A third coordinate in the points of an ordinary closed profile is ignored.
IFC4 export retains descriptions and can write a named set with omitted members. A supplied fraction
must be finite and between 0 and 1, inclusive, or save fails. IFC2x3 writes a nonempty inventory as an
`IfcMaterialList`; it cannot represent constituent metadata or a list with omitted members. `SaveWarnings`
reports lost details once per converted set. A list that only contains a material inventory stays quiet.
IFC2x3 can associate materials with a space. IFC4 export omits material assignments on spaces and
reports the omission in `SaveWarnings`, including when migrating an IFC2x3 material list.
A material profile set that cannot be written whole is reduced to its materials, and `SaveWarnings` names
the set. In IFC4 this applies to sets with missing members, unrepresentable dimensions or placements,
unsupported profiles (such as an arbitrary closed profile with an unsupported boundary curve or an
`IfcMaterialProfileWithOffsets`), or a composite profile reference that does not match the members. The association
retains the members' materials, names and categories in a constituent set. IFC2x3 has no material profile entities,
so it keeps the materials as an `IfcMaterialList` or a single material. Members without a material are left out of
these fallbacks, and a set without any material leaves no association. `SaveWarnings` lists the omitted names and categories of those members.
IDS matches those labels in the imported profile set but cannot match them through the reduced association after
reopening: a required match may fail and a prohibited match may pass. When an IFC4 profile set can be written whole,
its members without a material and their labels are retained.
An authored profile set without profiles is still refused in IFC4.
For an IFC4 tapered profile usage, IDS sees the material inventory of both end sets. Export keeps that
inventory as constituents (or an IFC2x3 material list) and warns that the tapered profile placement was lost.
IDS also sees the names and categories of end profiles without a material; export leaves them out and says so in the warning.

IFC4 saves retain imported layer edge offsets and usage reference extents, except an extent that is not
positive, which is omitted with a warning in `SaveWarnings`. IFC2x3 cannot represent
these fields: it writes plain layers and usages without them and adds a warning to `SaveWarnings`.
A material layer set with missing or unsupported members is written with the layers that were read, and a set without
any layer is left out together with its associations. `SaveWarnings` names the set in both cases.
`IfcPatch.Merge` converts material layer thicknesses, edge offsets, material profile dimensions, usage offsets
and reference extents to the first model's length unit, together with the element's geometry, including
fillings held only by their opening. Extract and Merge preserve warnings for mirrored layer reference planes.
It rejects a conversion if a layer length, material profile length or placement coordinate, or a reference
extent cannot be represented.
An imported layer's unknown or omitted ventilation stays distinct from explicit false on export until
`IsVentilated` is edited.
Elements that share a layer or profile set still share it after conversion. In IFC4, layer and profile categories are
retained. An omitted layer set name stays omitted on export, even though `LayerSetName` supplies a display label.

Constituent sets preserve the **material inventory**, not the links to named parts of the geometry.
When an input `IfcShapeAspect` shares a name with a constituent assigned to its owning product,
`IfcModel.GeometryImportWarnings` and `Validate()` report that the named shape group is not retained.
For aspects on a representation map, the name is matched against the active constituents of the occurrences using that map.

## Coordination & Validation

| Type | Description |
|---|---|
| `IfcClashDetector` | Finds candidate element pairs by querying an AABB tree of the element bounding boxes, then tests their triangles: for intersection (`Hard`), for a gap up to the tolerance (`Clearance`), or for the same mesh (`Duplicates`). |
| `IfcDiffEngine` | Revision comparison engine detecting added, deleted, and modified IFC elements and geometry shifts. |
| `IfcValidator` | Runs the implemented model validation rules and structural checks on parsed STEP records. It is not a complete IFC schema conformance validator. |
| `BcfZipExporter` | Reads and writes buildingSMART BCF 2.1 issue archives. |
| `BcfArchive` | Bidirectional BCF 2.1 archive container for reading, querying, editing, and saving `.bcfzip` files. |

`Clearance` measures the gap between the mesh surfaces, not their bounding boxes. At zero tolerance,
it reports touching or crossing triangles, not a positive gap between nearly coplanar faces.

IDS material values match case-sensitive literals and XML Schema string enumerations against stored material
names, layer set names, and member names and categories. All material applicability facets must match.
A value-less facet checks for an actual material, not a generated placeholder or an unassigned layer.
Other material restrictions are reported in `UnsupportedSpecifications` and receive no compliance verdict.

BCF snapshots are read by viewpoint GUID using the markup references. A viewpoint file without a `Guid`, as in
BCF 2.0, takes the GUID of the markup reference that names the file. An unclaimed legacy
`snapshot.png` can be retained even when another viewpoint links to a different image. The exact name
takes precedence over case variants; without an exact match, only a unique case variant is accepted.
The fallback uses `viewpoint.bcfv`, the first camera referenced in markup if that member is absent, or the only
camera when markup does not identify one. If no linked image can be read, the fallback still applies
even when the legacy camera declares its own image; it also replaces that camera's own image when the archive
has the image but it is damaged. An unreadable or truncated snapshot is skipped without discarding
the topic, cameras or other images. On save, the first nonempty image in each topic is named
`snapshot.png`; saving does not change `BcfViewpoint.SnapshotFileName`.

BCF 2.1 export requires finite perspective camera coordinates and a `FieldOfView` greater than 0 and less than
180 degrees (60 when omitted), as in BCF 3.0. The BCF 2.1 schema limits the angle to 45 to 60 degrees, but its
documentation tells programs to expect other values, and other programs write them. IfcIO keeps such a value as it
is, so a strict check against the 2.1 schema reports it. Component IDs written for selection and visibility
exceptions must be
22 characters from `0–9`, `A–Z`, `a–z`, `_`, or `$`. Invalid values throw `InvalidDataException`
before the destination file is created or truncated or any bytes are written to the destination stream.
Generated reports keep their topics when an element has no decodable IFC GlobalId (the first digit
must be `0` to `3`); only the component selection link is omitted. A vertical report camera uses
the Y axis as its up vector to keep the camera basis usable. If a clash or diff report cannot frame
a usable camera, the topic and its valid component selections are still written without it.

The viewer and coordination APIs are maintained for compatibility; see [scope and frozen features](https://github.com/IOExtend/IfcIO#scope-and-frozen-features).

## 4D Construction Sequencing & Temporal Simulation

| Type | Description |
|---|---|
| `IfcWorkSchedule` | Construction schedule container managing WBS hierarchies, baseline dates, temporal simulation, and progress tracking. |
| `IfcTask` | Individual construction activity or milestone with duration, planned/actual dates, and predecessor/successor links. |
| `IfcTaskTime` | Time entity conforming to `IFCTASKTIME` capturing early/late dates, durations, completion ratio, and milestones. |
| `IfcTaskRelationship.Lag` | IFC4 and IFC4X3 dependency lag as an `IfcLagTime`. Accepts a valid `IfcDuration` string or a finite ratio of the predecessor's duration. IFC4 export preserves the duration text or ratio. |

When a file contains an invalid lag duration, the reader keeps the dependency with no lag.

## 5D Cost Planning & CBS Budgeting

| Type | Description |
|---|---|
| `IfcCostSchedule` | 5D budget, tender, estimate, or cost plan conforming to `IFCCOSTSCHEDULE` with currency and rollups. |
| `IfcCostItem` | Cost breakdown structure (CBS) node with unit rates, quantities, linked elements, and sub-items. |
| `IfcCostValue` | Applied monetary value breakdown conforming to `IFCAPPLIEDVALUE`. |

## High-Level IfcOpenShell-Compatible API Facade

| Type | Description |
|---|---|
| `IfcApi` | Unified top-level facade conforming to IfcOpenShell high-level API conventions (`IfcApi.Sequence`, `IfcApi.Cost`, `IfcApi.Spatial`, `IfcApi.Root`). |
| `IfcZone` | Functional spatial zone grouping spaces into thermal, fire safety, acoustic, or ventilation zones (`IFCZONE`). |
