<p align="center">
  <img src="docs/images/ifcio-banner.png" alt="IfcIO" width="640">
</p>

# IfcIO

[![Docs](https://img.shields.io/badge/Docs-Online-A855F7?style=flat-square&logo=github)](https://ioextend.github.io/IfcIO/)
[![NuGet](https://img.shields.io/nuget/v/IfcIO?style=flat-square&color=A855F7&logo=nuget)](https://www.nuget.org/packages/IfcIO)
[![NuGet downloads for all IfcIO packages](https://img.shields.io/badge/dynamic/json?url=https%3A%2F%2Fraw.githubusercontent.com%2FIOExtend%2F.github%2Fnuget-stats%2Fdownloads.json&query=%24.totals.IfcIO&label=NuGet%20downloads&style=flat-square&color=A855F7&logo=nuget)](https://github.com/IOExtend/.github/blob/nuget-stats/README.md#ifcio)
[![Release](https://img.shields.io/github/v/release/IOExtend/IfcIO?style=flat-square&color=A855F7)](https://github.com/IOExtend/IfcIO/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg?style=flat-square)](https://opensource.org/licenses/MIT)
[![Platform](https://img.shields.io/badge/.NET-8.0%20%7C%2010.0-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)

IfcIO is a fast, 100% managed .NET library and command line tool for building, reading, and exporting Industry Foundation Classes (`.ifc`, `.ifczip`) compliant with IFC2x3 and IFC4 without native dependencies.

Built clean-room under the [IOExtend](https://github.com/IOExtend) organization alongside [RvtIO](https://github.com/IOExtend/RvtIO) and [NwcIO](https://github.com/IOExtend/NwcIO).

## What it does

- Reads and writes IFC2x3 and IFC4 as ISO 10303-21 STEP physical files, including compact IFC4 meshes (`IfcTriangulatedFaceSet`).
- Reconstructs complete spatial hierarchy (Project, Site, Building, Storeys), elements, properties, materials, and 3D meshes.
- Direct conversion to binary glTF 2.0 (`.glb`), Wavefront OBJ, transparent `.ifczip` compression, and structured JSON.
- Coordinates 4D construction scheduling (`IfcWorkSchedule`) and 5D cost budgeting (`IfcCostSchedule`) with temporal simulation and CBS rollups.
- High-level, script-like `IfcApi` facade conforming to IfcOpenShell conventions (`IfcApi.Sequence`, `IfcApi.Cost`, `IfcApi.Spatial`, `IfcApi.Root`).
- Collision detection, revision comparison, buildingSMART IDS 1.0 audit, and bidirectional BCF 2.1 archive container (`BcfArchive`).
- Exports standalone, zero-dependency interactive 3D WebGL HTML viewers (`.html`).

## Install

Install the command line tool:

```sh
dotnet tool install --global IfcIO.Cli
```

Add the library to a .NET project:

```sh
dotnet add package IfcIO
```

The library targets .NET 8 and .NET 10. It uses managed code without native dependencies or Windows-only APIs and supports Windows, Linux, and macOS.

## Command line

Inspect, query, and export IFC models:

```sh
# Inspect model metadata, storeys, spaces, and systems
ifcio info Building.ifc --report

# Query elements matching IfcOpenShell-style selector
ifcio query Building.ifc "IfcWall[LoadBearing=TRUE]"

# Convert IFC to binary glTF 2.0 and Wavefront OBJ
ifcio export Building.ifc --glb scene.glb --obj scene.obj

# Compress or unpack .ifczip archives
ifcio pack Building.ifc -o Building.ifczip
ifcio unpack Building.ifczip -o Building.ifc
```

4D scheduling, 5D cost, and BCF coordination:

```sh
# 4D construction schedule temporal simulation and CSV export
ifcio schedule Building.ifc --sim-date 2026-06-01 --export-csv schedule.csv

# 5D cost breakdown and budget reporting
ifcio cost Building.ifc --export-csv cost.csv

# Inspect BCF 2.1 coordination archive topics and viewpoints
ifcio bcf Issues.bcfzip

# Run 3D geometric clash detection with proximity clustering
ifcio clash Arch.ifc Mep.ifc -o clashes.json --bcf clashes.bcfzip --group proximity

# Compare two model revisions (added, deleted, modified)
ifcio diff Baseline.ifc Revision.ifc -o changes.json --bcf changes.bcfzip

# Export standalone 3D WebGL HTML viewer with sectioning and measure tools
ifcio view Building.ifc -o viewer.html --grids grids.xml
```

Warnings and errors go to standard error. Reports and normal progress go to standard output.
`ifcio validate-ids` supports simple property set names, property names, and values in property facets.
Property set and property names are case-sensitive. An occurrence property overrides a type property only
when both names match exactly. XML Schema restrictions on these fields are reported as unsupported.
Property set names, property names and text literals are compared exactly, including leading and trailing spaces.
Whitespace-only text can match an explicit literal, but a requirement with no value specified still requires nonblank text.
A prohibition with no value or data type checks for the property's presence, even when its value is empty
or it is a table. Complex properties are not covered.
Selections without an enumeration reference retain each value's IFC data type. For a table with repeated
defining values, IDS checks the first row for each key, as on export. IDS converts measures with supported
units to SI, including validated derived and offset units; it reports values whose units cannot be converted.
`ifcio patch --scale` accepts finite, nonzero factors. Negative factors mirror the geometry.
Grid XML options are available for `clash` and `view`, not `info`. Run `ifcio --help` for the full list of options.

## Library

Create an IFC4 model and save to STEP and glTF:

```csharp
using IfcIO;
using IfcIO.Model;
using IfcIO.Schema;

// Create a new IFC4 model
var model = IfcModel.Create("Commercial Office", IfcSchema.Ifc4);
var storey = model.AddStorey("Level 1", elevation: 0.0);

// Add a wall and its properties
var wall = storey.AddWall("Exterior Wall 1");
wall.PropertySets.Add(StandardPsets.WallCommon(loadBearing: true, fireRating: "REI 120"));

// Save directly to STEP, compressed .ifczip, and glTF 2.0
model.Save("Building.ifc");
model.SaveZip("Building.ifczip");
model.SaveGlb("Building.glb");
```

High-level 4D scheduling and 5D cost planning via `IfcApi`. This example opens the `Building.ifc` created above:

```csharp
using System;
using System.Linq;
using IfcIO;
using IfcIO.Api;

var model = IfcModel.Open("Building.ifc");
var wall = model.AllElements.Single(element => element.Name == "Exterior Wall 1");

// 4D construction schedule
var schedule = IfcApi.Sequence.AddWorkSchedule(model, "Master Schedule");
var task = IfcApi.Sequence.AddTask(schedule, "Wall Framing",
    start: new DateTime(2026, 2, 1), finish: new DateTime(2026, 3, 1));
IfcApi.Sequence.AssignProcess(task, wall);

// 5D cost breakdown
var budget = IfcApi.Cost.AddCostSchedule(model, "Base Budget", currency: "USD");
var costItem = IfcApi.Cost.AddCostItem(budget, "Masonry", unitRate: 150.0, quantity: 200.0);
IfcApi.Cost.AssignCostControl(costItem, wall);

model.Save("Building_4D_5D.ifc");
```

See the [public API](docs/public-api.md) for the supported surface and [getting started guide](docs/getting-started.md) for detailed workflows.

New IFC4 cost items with children are written as wildcard roll-ups; their local amounts are informational.
Imported cost items preserve their individual roll-up categories, direct quantity multipliers, and billed
local amounts. Roll-ups use the nested subtotal and warn if a cached amount disagrees. Rates use the explicit
quantity unit, or the project unit when no override is given. Local quotes on summaries retain their price and unit
basis, and an imported rate can remain a standard cost value before a takeoff quantity is known. Count-based
catalogue rates can retain a named context-dependent basis, such as a rate per ten cartons. Unsupported bases
and incompatible monetary expressions are reported in `CostImportWarnings` rather than imported as flat amounts.
Quantities in context-dependent units with the same name, unit type and dimensions retain that unit and their
quantity kind. When converting tiny quantities would lose precision, IfcIO keeps their original units and decimal
values and uses those to extend the price. Saving refuses quantities whose units cannot be converted or preserved.
Dates and conditions on applied values are retained when saving IFC4; reported totals do not evaluate those
restrictions and the importer warns when they are present. An expression with a date, condition or unit basis
on any of its components is reported and omitted instead of being saved as an unconditional amount.
IfcIO does not perform currency exchange. Mixed-currency totals return `NaN`, display as unavailable in the CLI,
and have empty total and currency fields in cost CSV. Single-currency totals use the billed currency, not the
schedule default. Neither IFC2x3 nor IFC4 has a schedule currency field: IfcIO uses the project monetary unit
by default and stores schedule currency overrides in `IfcIO_CostSchedule.Currency`, leaving `ObjectType` for the
schedule's label. Older IfcIO exports stored currency as text; IFC2x3 saves warn in `SaveWarnings` when that
currency cannot be written as a monetary unit.
A save in either schema refuses a shared cost item's rate if it has no explicit `UnitRateCurrency` and the owning
schedules have different default currencies. Set the rate currency explicitly if it should be the same in both.
A blank rate currency uses the schedule's currency, just as an unset one does.

In IFC2x3 a native cost value without a unit basis is a flat amount, even if its name is `UnitRate` and the
item lists a quantity. When the item's saved quantity prices an imported rate, the export keeps the rate and its
basis rather than substituting the calculated total. This includes a dimensioned context-dependent unit shared
by the quantity and its rate, and rates whose extended amount is finite even if a per-unit rate would overflow.
If an item has more than one kind of takeoff, only the selected kind is written; `CostImportWarnings`
identifies every omitted kind. A charge for an omitted takeoff is saved as a flat amount without its original basis.
For a generic numeric rate basis (including `IfcContextDependentMeasure`), the referenced unit determines which
quantity kind it prices. A dimensionless named context-dependent unit prices counts only in the same unit.
If the kind cannot be determined, the importer warns and omits the rate rather than billing it as a flat amount.
Named count units are written even when a line has no rate. When quantities of the same kind use incompatible units
(such as bags and pallets), the importer warns and leaves the total quantity unset; saving refuses that item.
IFC2x3 also keeps original typed quantities and their units when rounding would lose a tiny value or the
sum of compatible named quantities would overflow. A native quote without compatible takeoff is informational,
including on an estimate. Saving refuses an edit that would make such a quote price the quantity; distinct named
units such as cartons and bags can be saved together without billing the quote.
Cost schedule IDs are kept verbatim. Cost update dates keep their original selection, including omitted,
calendar-only, time-only, and zoned dates, until the update date is edited.
Applicability dates and conditions are kept on IFC2x3 saves
but are not evaluated in totals; `CostImportWarnings` reports this.

IFC4 task times retain their working or elapsed duration type. If an imported task has no stored duration,
its milestone flag is kept rather than inferred from its dates. Saving rejects invalid explicit duration strings;
a nonzero duration shorter than one .NET tick is not a milestone. Positive completion is written at round-trip
precision; a zero completion is omitted and reopens as unset because IFC4 requires a positive ratio.
IFC2x3 writes task durations and elapsed lags as fixed seconds, retaining fractional seconds even when they
are shorter than a .NET tick, and reports unrepresentable durations in `SaveWarnings`.
An imported work schedule's own duration is converted from the project time unit to seconds for re-export,
independently of its tasks, finish date, or total float. Its purpose is kept separately from its name and description.
The work schedule's total float also retains fractional seconds until edited.
The IFC2x3 time control also retains actual and remaining duration, floats, critical status, and status time
for re-export.
On import, schedule time measures in an unconvertible project unit are omitted and reported in
`ScheduleImportWarnings`, not interpreted as seconds. IFC2x3 work schedule and task dates retain their
original date selection, clock precision and zone until edited, even when the original cannot be represented
by .NET `DateTime`. Time-only values are not exposed as dated values for scheduling calculations.

`IfcIO.Scene` (a separate package released with `IfcIO`, from `IOScene` 0.1.0 on) converts IFC models into `IOScene` scene documents for viewers and coordination tools; see the [scene adapter](docs/scene-adapter.md) page for usage and limits.

## Documentation

The documentation site with API references and guides is at <https://ioextend.github.io/IfcIO/>. [![Ask DeepWiki](https://deepwiki.com/badge.svg)](https://deepwiki.com/IOExtend/IfcIO) offers an automatically generated overview of the repository.

## Supported files

Reads and writes ISO 10303-21 STEP physical files conforming to **IFC2x3 Coordination View V2.0** and **IFC4 Design Transfer / Reference View**, compressed PKZip `.ifczip` archives, and buildingSMART BCF 2.1 `.bcfzip` packages.
IFC2x3 exports that include work or cost schedules, or an `IfcElectricDistributionPoint`, `IfcElectricalElement` or
`IfcEquipmentElement`, declare the full schema without claiming Coordination View 2.0, and so do IFC2x3 files written with `IfcFacetedBrepWithVoids`, which
Coordination View V2.0 excludes.
Exports write standard-case elements as their ordinary parent class, for example `IfcWall` or `IfcBeam`, because
the writer does not emit their required representations.
An IFC4 `IfcVoidingFeature` with a body keeps its class and predefined type as the endpoint of its host's void
relationship. IFC2x3 writes that endpoint as `IfcOpeningElement`.
Both schemas prohibit material associations on subtraction features; `SaveWarnings` reports omitted material assignments.
Standalone subtraction features are saved as building element proxies because they have no host void relationship.
Element assemblies and surface features are saved as building element proxies because element aggregation is not
written. IFC2x3 proxies marked `COMPLEX` or `PARTIAL` are saved as `ELEMENT` for the same reason.
`SaveWarnings` reports these changes.
IFC2x3 saves keep imported reinforcing bars, reinforcing meshes and tendons when their required attributes can
be written in the output units. Otherwise these occurrences are written as building element proxies and
`SaveWarnings` reports them.
When import converts project lengths, dimensionless occurrence attributes such as a slab's predefined type
are retained independently of the converted measures. An occurrence's retained predefined type is omitted
when its written type supplies one, and so are an IFC4 door's operation type, a window's partitioning type and a
reinforcing bar's surface. The writer places every product on the world axes, so for a door or window that was turned
against them it also omits an operation or partitioning that is read along the product's axes; `SaveWarnings` reports
it. Door and window width and height are kept. Material layer set usages keep their values. `SaveWarnings` reports
when the placement or `Axis` that locates the layers is lost, or when an IFC4 slab with `AXIS3` usage is written with
a body but without the extrusion that defines its reference plane.
The layer alignment warning also applies after a mixed-unit merge. Saving rejects empty material layer and
profile sets. IFC4 saves require finite, nonnegative layer thicknesses, layer and profile priorities from 0 to 100 when
specified, and writable profile definitions for all material profile members.
IFC4 keeps the original `AREA` or `CURVE` type of supported material profiles without changing the swept body.
An invalid optional priority on an imported material profile is omitted and reported in `SaveWarnings`.
IFC4 keeps a bare material profile set association without adding a usage unless alignment is explicitly set.
IFC4 keeps the material set's composite profile when its child profiles can be written; composite
sweep bodies are still written as meshes, and `SaveWarnings` reports the lost link to the body. An unchanged
ordinary extrusion can share its original profile record with the material assignment. IFC4 keeps an explicit
empty constituent set when reducing an occurrence profile override with no material. Saving as IFC2x3 refuses
to drop a material-free profile, layer or constituent override if doing so would make the occurrence inherit
materials from its written type. Zero-thickness layers are omitted in IFC2x3; only when all layers are omitted does the writer fall back
to associating their materials without the set. `SaveWarnings` reports whether there was material to associate.
When saving a written type link, an untouched inherited occurrence follows edits to the type's material;
its unstyled body stays unstyled, and an explicit occurrence material or body style remains an override.
Ordered material lists already present in IFC4 retain their list form at their type and occurrence associations
unless the occurrence is edited to add details that require a constituent set.
Changing `LengthUnit` changes only the declared unit; retained occurrence
lengths stay in the coordinate convention written with the geometry. User-defined predefined types need a valid
`ObjectType`; without one, the writer omits or resets that enum without discarding other attributes.
`IfcPatch.ScaleModel` discards potentially stale imported lengths and areas but keeps dimensionless attributes
where the class does not require those measures. A negative factor mirrors the bodies, so while the bodies are
mirrored a door or window operation read along the product's axes is omitted too, with an entry in `SaveWarnings`;
scaling by a negative factor again restores the bodies and the operation.
`ScaleModel` also scales placed port positions, the retained site origin, and the site and building elevations.
Material layer thicknesses, usage and edge offsets, and reference extents scale by the factor's magnitude.
If a layer length cannot be represented after scaling, the operation leaves the model unchanged.
Negative factors reverse placed ports' connector axes and retained reference directions without changing their flow roles.
Ports without a placement stay unplaced. `ScaleModel` does not scale material profile dimensions or profile usage
extents; `SaveWarnings` reports this. To convert from millimetres to metres while keeping those dimensions
in sync with the geometry, use `IfcPatch.Merge` with a metre-based first model and the unscaled source as the second
input. See the [unit conversion example](docs/public-api.md#converting-model-length-units-with-materials).
**IFC4.3** (`IFC4X3`, `IFC4X3_ADD1`, `IFC4X3_ADD2`) can be read for inspection and supported geometry, but cannot be
rewritten as IFC. Unknown, missing, or multiple IFC schema identifiers are reported rather than guessed.
Terrain meshes in `IfcTriangulatedIrregularNetwork` honor per-triangle flags: negative flags hide faces,
and breakline flags retain the corresponding triangles. A completely read `Body` does not select fallback
geometry, even when its network is entirely hidden. A `Body-FallBack` that replaces an incomplete `Body` may
fill holes (`-1`), but the horizontal area of voids (`-2` and any lower value) is cut out of it. Breakline
metadata and combination of separate terrain surfaces are not imported.

Bodiless elements with ports keep their class when that class can be written in the target schema.
IFC4 retains separate imported port nests, their names and descriptions, and the order within each nest,
including on spaces and hosts without a Body such as `IfcProxy`. New ungrouped ports are saved in a separate nest.
If a source nest contains both ports and non-port members, only ports are written in the nest; `SaveWarnings`
identifies the source relationship whose membership was not fully preserved.
STEP print-control separators (`\N\` and `\F\`) around port labels, identifiers, type enumerations, placement
references, attachment references, and port-to-port connection endpoints do not change the imported values.
Port placements retain their resolved reference direction as well as their position and connector axis on export,
including when a nearly parallel reference defines the roll in an enclosing placement. An imported port with no
placement is saved without one unless its position or direction is set.
Ports whose placement chains use an unsupported placement (such as `IfcGridPlacement`) are omitted with a warning
instead of being given a partial position or frame.
Import, network tracing, and export keep both links of a port with one incoming and one outgoing connection.
A port link keeps its realizing element when that occurrence is written; otherwise export reports its omission in `SaveWarnings`.
Extract and Merge copy storey elements and spaces, their openings with the fillings, space boundaries, and the groups,
systems and zones of what they copy. Extract leaves out links to what it does not keep and groups that keep no member.
If the same host is listed twice, each copy gets its own openings and retained fillings. Editing a copied opening's
extrusion or its built-in profile does not change the source opening or a sibling copy.
Copies keep imported occurrence attributes for same-schema export, including opening types and filling dimensions.
Mixed-unit Merge converts retained lengths along with the bodies and refuses a conversion that cannot preserve a length.
When the retained site's GlobalId matches an explicit occurrence or type ID, the occurrence or type takes precedence,
even if the retained site has terrain geometry.
If the same space is listed twice in one input, it is copied once, with its boundaries and ports.
Virtual boundaries that share an imported delimiter keep sharing it after saving, separately for each merge input.
Imported virtual delimiters with a surface mesh are still written as `IfcVirtualElement`. A virtual boundary can
reference an opening in IFC4; IFC2x3 export omits that reference and reports it in `SaveWarnings`.
Export reports omitted boundary connection geometry and omitted IFC4 first- and second-level boundaries of retained
spaces in `SaveWarnings`, including after Extract or Merge.
IFC4 space boundaries retain `EXTERNAL_EARTH`, `EXTERNAL_WATER` and `EXTERNAL_FIRE` until their classification is edited.
IFC2x3 saves those values as `EXTERNAL` with a warning. Both schemas keep `NOTDEFINED`.
Copied products, including spaces, openings and fillings, keep their classification associations.
Property sets on groups, systems and zones are read and written in IFC2x3 and IFC4.
IFC4 can assign several property definitions in one relationship; export writes supported definitions as individual
assignments. Quantity sets on groups, systems and zones are omitted and reported in `SaveWarnings`.

Extract and Merge copy ports on retained occurrences, and keep links between copied ports, including links across
merge inputs. Repeating an input gives each copy its own links. `SaveWarnings` reports links to omitted ports.
Copies keep earlier port-omission warnings on the affected occurrences they retain.
Links within a repeated opening graph use its copy of the realizing element when present, then look for the first copy
in that input. If neither exists, they keep a unique copy from another merge input without linking to its ports.
Merge converts the ports of an input in a different length unit from the first model together with their hosts.
Export may reverse a link created by `ConnectPorts`, or through `ConnectedPort`, when both ports have the same flow
priority, to give each port at most one connection in each endpoint role. It keeps imported links and links with a
direction determined by the port flows. If a port still exceeds IFC's limit of one link per role, all links are saved
and `SaveWarnings` names the port once. Saving refuses a self-link without overwriting the destination.
`AllOpenings`, `AllPorts` and validation include openings and ports reached through fills, even when the filling
is not listed in a storey. `AllPorts` also includes ports attached to spaces. IFC2x3 cannot attach ports
to spaces, so export omits those ports and their links and reports the omission in `SaveWarnings`.
IFC2x3 port containment imports as fixed; upgrading to IFC4 nests those ports unless the caller marks them dynamic.
Ports nested inside another port (for example connector pins) are not imported. Saving a model that contained
such nesting throws `NotSupportedException` with the source `IfcRelNests` STEP ID rather than dropping the
hierarchy and its connections from the exported file. Merged models retain this export safeguard, and so do
extracted models that keep an element the nested ports belong to.
Ports nested in an element type (its port template) are not imported or written; `SaveWarnings`
names the type and the STEP IDs of its `IfcRelNests`.
IFC4 export nests a dynamically attached port when its host is not written as a distribution element and identifies
the affected host and port in `SaveWarnings`. The CLI prints `SaveWarnings` to standard error after writing IFC or
IFCZIP.
Elements contained in a space are assigned to that space's storey. Nested product occurrences inherit their
parent's storey unless their own spatial containment assigns them to a storey. An imported filling without
explicit spatial containment saves in the opening host's storey, site, or building when that container is kept.
A new filling added only through `AddOpening` also saves in the host's written spatial container.
IFC export rejects a filling occurrence assigned to more than one opening before overwriting the destination.
If normalizing the project's length unit would make a material layer's thickness or edge offsets non-finite,
or round a nonzero value to zero, the layer is omitted. Any readable layers stay associated with their occurrence
or type. If no layer in an occurrence assignment survives, export keeps the readable materials without the set.
IFC4 keeps an empty constituent override if the occurrence would otherwise inherit materials from its type.
If normalization cannot preserve a layer usage's offset, export
keeps the bare layer set without alignment; if it happens only to the optional reference extent, export
omits that extent. `SaveWarnings` identifies the affected source records.
The same length check applies to a material profile usage's optional reference extent. Import keeps an
occurrence's layer usage values even if flattening the product placement cannot preserve its layer direction.
Export keeps the usage values and warns once if flattening loses the reference plane or changes the direction of
nonzero layer edge offsets. When an occurrence has
both layers and profiles, the layer assignment takes precedence in IFC export and IDS. IFC2x3 cannot
store a zero-thickness membrane as a layer: export warns and retains the assigned materials as a list,
without inventing thickness.

## Supported geometry representations

Import turns the selected geometry representation of each product (its `Body`, or a complete `Body-FallBack` when
`Body` is incomplete) into one triangle mesh in world coordinates. A representation that lists several items imports
every readable item, each at its own placement, and merges them into that mesh. A complete `Body-FallBack` can replace
an incomplete `Body`, and the skipped-item diagnostics still list what the `Body` left out. These item types are read:

| Item | Imported as | Sample file |
|---|---|---|
| `IfcMappedItem` with `IfcRepresentationMap` | The items of the map, placed by the mapping origin and the `MappingTarget` operator (rotation, mirroring and uniform or non-uniform scale). Ordinary maps are cached. Cyclic or deeply nested maps make `IfcModel.Open` throw `InvalidDataException`. | [`mapped-item.ifc`](tests/IfcIO.Tests/Fixtures/Representations/mapped-item.ifc) |
| `IfcPolygonalFaceSet`, `IfcTriangulatedFaceSet` (IFC4 and later) | Triangles; polygons with holes (`IfcIndexedPolygonalFaceWithVoids`) and `PnIndex` remapping are honoured. | [`polygonal-face-set.ifc`](tests/IfcIO.Tests/Fixtures/Representations/polygonal-face-set.ifc) |
| `IfcFacetedBrep`, `IfcFacetedBrepWithVoids` | Planar faces with holes, triangulated without new vertices; void shells are merged facing away from the material. | [`faceted-brep-with-voids.ifc`](tests/IfcIO.Tests/Fixtures/Representations/faceted-brep-with-voids.ifc) |
| `IfcFaceBasedSurfaceModel`, `IfcShellBasedSurfaceModel` | Their faces, like a faceted brep. | |
| `IfcAdvancedBrep`, `IfcAdvancedBrepWithVoids` (IFC4 and later) | Faces on planes, cylinders and cones follow the surface, with circular and elliptical edges at most 15° per segment. Faces on other surfaces become the polygon of their bounds and are listed in `IfcModel.GeometryImportWarnings`. | [`advanced-brep.ifc`](tests/IfcIO.Tests/Fixtures/Representations/advanced-brep.ifc) |
| `IfcSweptDiskSolid`, `IfcSweptDiskSolidPolygonal` | A 16-sided section along a polyline, indexed poly curve, trimmed line or circle, or composite curve, with mitered bends and flat end caps. | [`swept-disk.ifc`](tests/IfcIO.Tests/Fixtures/Representations/swept-disk.ifc) |
| `IfcExtrudedAreaSolidTapered` (IFC4 and later) | Each start vertex moves in a straight line to the matching end vertex (same vertex count; 16 per circle). | [`tapered-extrusion.ifc`](tests/IfcIO.Tests/Fixtures/Representations/tapered-extrusion.ifc) |
| `IfcRevolvedAreaSolidTapered` (IFC4 and later) | Equally oriented rectangular area profiles wholly on one side of a coplanar axis; 24 angular intervals in a partial turn, refined up to 6144 to avoid crossing side faces and keep volume within 1%. Saved as mesh geometry. | |
| `IfcExtrudedAreaSolid`, `IfcRevolvedAreaSolid` | Extruded and revolved profiles, see the profile notes below. Standalone curved sweeps can use 64 segments after the rest of the model fits the geometry budget. Multi-item bodies, mapped sweeps, Boolean operands, openings and elements with openings keep their base resolution. | |
| `IfcBooleanResult`, `IfcBooleanClippingResult` | Evaluated on the meshes of their operands, see the Boolean limits below. | |

[`multiple-items.ifc`](tests/IfcIO.Tests/Fixtures/Representations/multiple-items.ifc) holds one element whose body
combines an extrusion, a polygonal face set and a swept disk. Details of each reader are in the
[public API notes](docs/public-api.md#geometry--representation). The sample files are small synthetic IFC files; the
tests in `tests/IfcIO.Tests/RepresentationSampleTests.cs` open each one and check its bounding box, vertex and
triangle counts, volume and winding, and pin the schema and the `IfcShapeRepresentation` types the files declare.
Each file also passes the EXPRESS rules of its schema (`python -m ifcopenshell.validate --rules <file>`).

### Skipped representations

Any other item type, such as `IfcCsgSolid`, is not imported, and neither is an item that is malformed or exceeds a
limit of its reader. The selected representation keeps its readable items, and the import says what it left out:

- `IfcModel.SkippedRepresentationItems` has one entry per element and skipped item: the element's STEP ID, `GlobalId`,
  name and type, the representation's STEP ID, identifier and type, the item's STEP ID and type, and the reason.
  A representation that a product lists but the file lacks is listed too. An item of a representation map is listed
  for every element that uses the map.
- `IfcModel.RepresentationImportSummary` totals the import: elements with geometry, elements with skipped items,
  items imported, items skipped by entity type, and missing representations. `ToString()` is empty for a clean import.
- `IfcModel.RepresentationImportWarnings` names the same items by representation and item only, and
  `IfcModel.GeometryImportWarnings` lists items that were imported only approximately. `Validate()` reports both as
  warnings (`IFC_GEOMETRY_IMPORT`).
- `ifcio info` prints one `Warning:` line on standard error for each skipped item (the first 100) and a summary line.

```csharp
var model = IfcModel.Open("Building.ifc");
foreach (var skipped in model.SkippedRepresentationItems)
    Console.Error.WriteLine(skipped);   // element, representation, item and reason on one line
Console.Error.WriteLine(model.RepresentationImportSummary);
```

[`unsupported-representation.ifc`](tests/IfcIO.Tests/Fixtures/Representations/unsupported-representation.ifc) shows the
behaviour: a wall lists a box and a CSG solid, and the box is imported while the CSG solid is reported; a second element
has only a CSG solid and ends up without a mesh. `ifcio info` on it prints these lines on standard error, before the
model summary:

```text
Warning: Element #200 'Wall with CSG insert' (IFCWALL, GlobalId 0SmpUN0000000000000009): representation #204 (Body, SolidModel), skipped item #111 (IFCCSGSOLID): unsupported representation item type IFCCSGSOLID. Source: unsupported-representation
Warning: Element #210 'Lone CSG block' (IFCBUILDINGELEMENTPROXY, GlobalId 0SmpUN0000000000000010): representation #214 (Body, CSG), skipped item #112 (IFCCSGSOLID): unsupported representation item type IFCCSGSOLID. Source: unsupported-representation
Warning: 2 representation item(s) skipped (IFCCSGSOLID: 2) on 2 element(s); 2 item(s) imported into 2 element(s) with geometry.
```

## Limitations

- Version 0.12.0 is a preview. The API can evolve before 1.0.
- IFC5 (USD/JSON) is not yet supported.
- Boolean mesh evaluation works on tessellated closed meshes; curved operands are cut as their tessellation, and
  `UNION` with a half-space is not evaluated. In a union of multiple closed shells, an exact bounding-box edge or
  point contact alone does not group shells for welding. Overlapping shells are still evaluated together.

When a tapered Boolean can be saved as an evaluated mesh, repeated bounded half-space clips preserve an
already empty result only if the source cutters are valid. The boundary uses the cutter's projected reference
direction, even when it is nearly parallel to the axis. STEP print-control separators do not change the boundary.

Ordinary extrusions of untapered `IfcTShapeProfileDef` sections retain the web, flange, section placement
and both web-to-flange root fillets. Section area and perimeter include the fillets analytically.
Sections with an unfitting root radius, nonzero edge radii or slopes are not imported by this path.
Independent tapered T-sections with root fillets require corresponding tangent limits.

Untapered-flange `IfcAsymmetricIShapeProfileDef` extrusions retain both flange widths and thicknesses,
the web and profile placement in IFC2x3 and IFC4. In IFC2x3 an omitted top flange thickness inherits
the bottom flange thickness; in IFC4 it must be explicit. In IFC4 an omitted flange fillet, edge radius
or slope stays omitted on export, separately from an explicit zero; both mesh as sharp, untapered
flanges. Root fillets are supported when both radii fit on the flanges and between them.
IFC2x3 imports an omitted top radius as the bottom radius; write both positive radii when the bottom is rounded.
Nonzero edge radii and slopes remain unsupported. Independent tapered outlines require matching fillet tangencies. If an asymmetric I-section
extrusion collapses from coordinate rounding inside a representation map or Boolean result, import reports it
rather than keeping the damaged geometry. When the reader uses a temporary Boolean datum for a mirrored section,
detected loss of operand placement or material edge distortion while rebasing normally skips the Boolean with a diagnostic.
If bounds prove the operands are disjoint, a union can omit the datum components that would move either operand farther from the origin
on those axes, while retaining the useful components on other axes. A difference can keep its host and an intersection can be treated as empty
even when a discarded operand fails placement. IFC export writes the evaluated mesh for these recovered results.
The evaluated result, not discarded cutters, is checked for volume collapse in the final product frame.

IFC4 arbitrary closed profiles can use straight `IfcIndexedPolyCurve` boundaries, with or without explicit
`IfcLineIndex` segments. If the final point does not repeat the first, import closes the boundary only if it can
triangulate the resulting simple, nonzero-area ring within its face limits. Otherwise the swept item is reported
as skipped. Writing these profiles uses the equivalent `IfcPolyline`; indexed arcs are not imported by this path.
Closed 2D `IfcCompositeCurve` outlines made of joined polylines are also written as equivalent polylines,
including in Boolean operands. A closed composite of trimmed arcs on one circle or ellipse is also supported
when the arcs join and cover the basis curve exactly once without reversing. The arcs may reference separate
records with the same radii, centre and parameter axes. Other curved composites, open
outlines and disconnected outlines are not supported by this path.
An arbitrary closed area profile bounded by a full 2D `IfcCircle` or `IfcEllipse` is written as an equivalent
`IfcCircleProfileDef` or `IfcEllipseProfileDef`, including in Boolean operands. For unsupported outline curve types,
disconnected composite outlines and unreadable conics, the Boolean operand keeps a zero-area placeholder so
the file can still be saved. `BooleanImportWarnings` reports the missing geometry; the placeholder does not
reconstruct the original outline.

Ordinary extrusions support `IfcRectangleHollowProfileDef` sections with sharp or independently rounded
inner and outer corners. Wall thickness, both radii, the interior opening and profile placement are preserved,
including IFC2x3/IFC4 parameterized export where the extrusion is represented parametrically.
Section area and perimeter include both fillets analytically; mesh boundaries approximate circular arcs.
Radii must fit without the two loops touching. Revolutions remain unsupported.

`IfcUShapeProfileDef.Position` locates the midpoint of the back of the web, and `RotationRadians` rotates
about that point. IFC2x3 and IFC4 read and write convert between this anchor and the section's bounding-box
centre and preserve the planar rotation. Both inner web-to-flange fillets are meshed and their area
and perimeter are included analytically. A radius that does not fit keeps a sharp section and is
reported; a tapered section with incompatible fillet outlines uses matching sharp outlines when possible.
Edge radii and flange slope still use a sharp-sided approximation.

`IfcDerivedProfileDef` can transform a sharp, untapered U-section with a 2D operator, including
mirroring and unequal scale factors. The derived section is exported as an equivalent closed
polyline, not as a parametric channel. Other parent types, nested derivations, fillets and flange slopes
remain unsupported in this path.
IFC4 and IFC4X3 `IfcMirroredProfileDef` also support sharp rectangles, trapezia, sharp U- and Z-section parents, sharp or root-filleted
L-, I- and T-sections, and sharp or rounded lipped C-sections, in ordinary extrusions (including disjoint composite children). The implicit Y-axis mirror is applied after the
parent profile's placement; the STEP operator is derived, not an explicit reference. Invalid or
collapsed sections reject the sweep. Mirrored rectangles, trapezia, I-, L- and T-sections
are meshed after composing enclosing placements, keeping their section corners local until final placement. Other operands remain subject to ordinary double-precision limits. An explicitly parallel sweep axis and
reference direction are invalid; a nonzero projection determines the section orientation even if it is small.
For lipped C-sections an omitted radius remains sharp; explicit zero
retains rounded outer bends, and fitting positive radii retain concentric bends. Rounded outlines use
128 chords per full turn; unresolved bends are rejected. Mirrored L-, T- and symmetric I-sections
retain their one, two and four fitting root fillets respectively, with the same chord count; edge radii
and slopes remain unsupported. Other mirrored parent shapes, tapered sweeps and revolutions are unsupported.

Constant-thickness `IfcCenterLineProfileDef` sections with simple open 2D straight-segment paths
(up to 256 points) are imported with flat ends and mitered bends. IFC2x3 and IFC4 write the
centerline and thickness without baking the boundary into a closed profile. Curved and
self-intersecting paths, or thicknesses that fold the offset strip, remain unsupported.

Symmetric, untapered I-sections (`IfcIShapeProfileDef`) mesh all four inner fillets and calculate the
section area and perimeter analytically. Flange edge radii and flange slopes remain approximated.
A fillet radius that does not fit between the web and flanges is kept on export, but the section is meshed and
measured with sharp corners; import and validation report it. A tapered extrusion whose end outlines match only
without fillets is also meshed with sharp corners and reported.

`IfcLShapeProfileDef.Position` locates the outer corner of the angle. IFC2x3 and IFC4 read and write convert
between this corner and the section's bounding-box centre, and a placement rotation turns the angle about that
centre. The root fillet is included in mesh geometry and analytic section quantities; edge radii and leg slope
remain approximated. A root radius that does not fit keeps sharp corners and is reported. Tapered angles
whose fillet outlines do not match use the sharp outlines when those match. The
[legacy import option](docs/public-api.md#core-model--hierarchy) preserves the geometry of older IfcIO L-sections.

Composite area profiles in ordinary extrusions can be imported as disconnected closed meshes when all children
are solid or hollow rectangles (with sharp or rounded corners), trapeziums, solid or hollow circles, ellipses, symmetric and asymmetric I-sections, L-sections, T-sections and U-sections (with parallel faces and optional root fillets), lipped C-channels (sharp or rounded), Z-sections (with optional root fillets), open straight-segment centerline strips with constant thickness, or closed 2D polygonal profiles (optionally with
voids) with pairwise disjoint XY bounds. Circular, elliptical and rounded rectangular sections use 128 arc segments per full turn and their full outer bounds
for the separation check; hollow circle and rectangle profiles retain their bores. I-sections, L-sections, T-sections, U-sections, lipped C-channels and Z-sections use a conservative rotated enclosing rectangle and normally 128 arc segments per full turn. L-section root fillets at or below the existing profile length tolerance use the sharp corner; fillets near that tolerance use fewer chords to avoid nearly coincident cap vertices. The legacy L-section corner-placement read option is honored. U-section root fillets at or below the existing profile length tolerance use the sharp outline; small radii above that tolerance use fewer chords when their sagitta stays within the tolerance.
Asymmetric I-sections retain independent bottom and top root fillets; IFC2x3 inherits omitted top thickness and radius, whereas IFC4 requires a known top thickness for geometry. Unsupported edge radii, flange slopes and collapsed children reject the complete extrusion. Very small fillets use the existing outline tolerance and adaptive chord sampling.
Derived sharp U-sections with 2D affine placement (including reflection and unequal scales) are supported as separate children. Their caps are triangulated before placement; unsupported parent shapes, fillets, slopes and collapsed children reject the entire extrusion.
The centerline strips have mitered bends and flat ends; redundant straight samples within coordinate roundoff are removed before cap triangulation. Curved, self-intersecting, and collapsed strips are unsupported.
IFC4 and IFC4X3 support straight indexed curves for these polygonal boundaries and centerlines. The
import is all-or-nothing, supports up to 256 children, and reports invalid placement or direction references
as skipped items. IFC export writes the resulting mesh with round-trip coordinate precision. Composite Boolean
operands and revolutions are not supported.

Z-sections (`IfcZShapeProfileDef`) retain their two opposite flanges and
2D placement in IFC2x3 and IFC4. Flange width includes the web thickness as shown in the
[buildingSMART Z-profile illustration](https://standards.buildingsmart.org/IFC/RELEASE/IFC4/ADD1/HTML/schema/ifcprofileresource/lexical/ifczshapeprofiledef.htm).
Base quantities use the section's overall depth and width, independent of profile rotation.
The two root fillets are meshed and included in analytic section area and perimeter.
An unfitting root radius or nonzero edge radius is reported as unsupported rather than flattened.
Independent tapered Z-section profiles with root fillets need an effective nonzero radius at both ends and matching tangent limits.
In an interoperability check, IfcOpenShell 0.9.0.post1 produced a wider section when
triangulating the parameterized entity directly. Its mesh for the equivalent explicit IFC
polygon matched IfcIO's dimensions, placement and volume.

Lipped C-channel (`IfcCShapeProfileDef`) extrusions retain the opening, lip depths and profile placement.
The optional internal radius defines four concentric inside/outside bends (outer radius = internal
radius + wall thickness), as illustrated in the [IFC specification](https://standards.buildingsmart.org/IFC/RELEASE/IFC4/ADD2_TC1/HTML/schema/ifcprofileresource/lexical/ifccshapeprofiledef.htm).
IFC4 zero radius retains the outer bends; an omitted radius keeps sharp corners. IFC2x3 supports
positive radii or omission; on import a legacy explicit zero is treated as omitted and written as such.
Section area and perimeter include the bends analytically. Independent tapered C-sections with
positive bend radii are not interpolated. IFC4 independent ends with explicit zero radius retain
the previous sharp outline approximation and report a partial-support warning;
scale-only derived ends retain their bends.

## Scope and frozen features

IfcIO reads and writes IFC. The following extras are frozen: they get bug fixes only, no new features or options.

- HTML viewer (`IfcHtmlViewerExporter`, `ifcio view`). [IOViewer](https://github.com/IOExtend/IOViewer) can already open IFC files through the `IfcIO.Scene` adapter.
- GLB and OBJ export (`IfcGlbExporter`, `IfcObjExporter`). The `IOScene.Formats` preview provides shared GLB and OBJ writers.
- Clash detection, measure, grids, diff, and BCF archives (`IfcClashDetector`, `IfcClashGrouper`, `IfcMeasureEngine`, `IfcGridSystem`, `IfcDiffEngine`, `BcfArchive`, `BcfZipExporter`). The `IOCoord` preview implements coordination queries and BCF export.
- IFC work-schedule (4D) sequence logic. It stays in IfcIO.

The [optional IOScene tools](https://github.com/IOExtend/IOScene/blob/main/docs/tools.md) are available as NuGet preview packages.
The frozen features stay available and are removed no earlier than IfcIO 1.0, and only after a published replacement exists.

## Build from source and tests

Use the .NET SDK selected by `global.json`, which specifies 10.0.100 with `latestFeature` roll-forward.

From the repository root:

```sh
dotnet build IfcIO.slnx -c Release
dotnet test
```

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) and the [Code of Conduct](CODE_OF_CONDUCT.md). Release changes are recorded in [CHANGELOG.md](CHANGELOG.md).

## Security

Report vulnerabilities through GitHub private vulnerability reporting in the repository's Security tab. Do not open public issues for security vulnerabilities. See [SECURITY.md](SECURITY.md).

## License and trademarks

IfcIO is licensed under the [MIT License](LICENSE). Copyright &copy; 2026 [IOExtend](https://github.com/IOExtend).

buildingSMART and IFC are registered trademarks of buildingSMART International Ltd.

IfcIO is an independent implementation of the ISO 10303-21 STEP and buildingSMART specifications. No proprietary code or binaries are included.
