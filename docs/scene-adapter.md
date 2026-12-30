---
title: Scene adapter
---

# IfcIO.Scene: IFC to IOScene

`IfcIO.Scene` converts an IFC file read by IfcIO into an `IOScene` `SceneDocument`: one scene model in metres with
Z up, with elements, storeys, property sets, quantities, materials and 4D schedules. Viewers and coordination tools
that read scenes work from it. The scene model and its rules are specified in the
[IOScene contract](https://github.com/IOExtend/IOScene/blob/main/docs/contract.md); property keys are registered in
its [key registry](https://github.com/IOExtend/IOScene/blob/main/docs/keys.md).

Status: preview. The `IfcIO.Scene` package is released with IfcIO, on the same tag, and depends on exactly the same
`IfcIO` version. It references `IOScene` with the range `[0.1.0, 0.2.0-0.0)`: any 0.1 release from 0.1.0 on, and no
preview of the next breaking line except `0.2.0-0`, which IOScene does not publish. Its first release is 0.11.1.

## Usage

```csharp
using IfcIO.Scene;
using IOScene;

var result = IfcSceneReader.Read("house.ifc");
foreach (var diagnostic in result.Diagnostics)
{
    Console.WriteLine($"{diagnostic.Severity} {diagnostic.Code} {diagnostic.SourceId}: {diagnostic.Message}");
}
SceneJson.Save(result.Document, "house.ioscene.json");
```

`IfcSceneReader.Read(path, options)` opens `.ifc` and `.ifczip` files with `IfcModel.Open`. A model already in memory
is converted with `IfcSceneReader.Read(model, options)`; it has no file name, so `IfcSceneOptions.ModelKey` is
required. An empty `ModelKey` throws `ArgumentException` in both methods. `IfcSceneOptions.IncludeSpaces` also converts spaces (off by default, because closed room volumes hide the
elements inside them).

`IfcSceneResult` holds the `Document`, the `Diagnostics` of the conversion, the model's `LengthUnit` and the exact
`MetresPerUnit` factor, and the counts `ElementCount`, `ElementsWithGeometry`, `GeometryCount` and `SkippedTasks`.

## Mapping

| IFC, as IfcIO reads it | Scene |
|---|---|
| the file | one `SceneModel`: `Key` = `ModelKey`, else the file name without directory (`house.ifc`); `SourceFormat` `ifc`; `SourceLengthUnit` `mm`, `m`, `ft` or `in`; `Producer` `IfcIO.Scene <version>` |
| storey | a `SceneLevel` (elevation in metres) and a tree node of kind `Level` with the storey's GlobalId |
| element (`IfcModel.AllElements`) | a `SceneElement` of kind `Element`, child of its storey node: `Id` = STEP id, `SourceId` = `IfcGuid` = GlobalId, `Category` = IFC class in upper case, `TypeName` = type product name |
| property set, quantity set | a `ScenePropertySet` with key `ifc:<SetName>`, properties `ifc:<SetName>.<Name>`; a property of a kind other than a single value has its `ToString` text, and each leaf of a complex property is a scene property `ifc:<SetName>.<Complex>.<Name>`. When flattened paths collide, keys are assigned in ordinal order of the original path segments, using the first free suffix ` (2)`, ` (3)`, etc. as needed; top-level keys do not change. Cyclic edges back to an ancestor are skipped. A set shared by elements in the file is one scene set. `PropertySetIds` lists the element's property sets, then its quantity sets |
| property value | `Text`, as IfcIO reads it |
| count quantity | `Number` with `Unit` null (dimensionless) |
| length, area, volume, weight quantity | `Text` only: the number as IfcIO reads it, in the file's units, not converted |
| element mesh | one `SceneGeometry` (triangles, metres, world coordinates) placed once by a `SceneInstance` without transform; the bodies of the element's openings (`IfcRelVoidsElement`) are subtracted |
| surface style colour | a `SceneMaterial` (alpha is the opacity); elements without one get a colour for their IFC class on the instance |
| work schedule | a `SceneSchedule` per work schedule with tasks; task `Id` = task GlobalId, elements by scene id |

`(SceneModel.Key, SourceId)` is the identity that may be stored outside the scene. How this adapter derives both, and
`IfcGuid`, the `ifc:` key format and the value form (`Text`, `Kind`, `Unit`) it writes under each key, are frozen and
covered by a golden identity test (`tests/IfcIO.Scene.Tests/Fixtures/placement.identity.txt`); changing any of them
is a breaking release.

IfcIO reads work schedule times in IFC4 and IFC4X3, using early start and finish when the corresponding scheduled
dates are absent. The [buildingSMART construction scheduling example](https://github.com/buildingSMART/IFC4.x-specification-models/blob/6ccd7b3991ae44255e82dd6f73b150389ca55637/models/construction-scheduling/construction-scheduling-task/construction-scheduling-task.ifc)
provides eight dated tasks and five physical element assignments in the scene. Its seven sequence dependencies are
available on the native IfcIO tasks through `Predecessors` and `Successors`; IOScene has no dependency field.

The optional `ReadBuildingSmartConstructionSchedule` test checks both the native model and the scene adapter against
the linked revision of the model. Download the raw IFC file, set `IFCIO_BUILDINGSMART_SCHEDULE_FILE` to its path, and run:

```sh
dotnet test tests/IfcIO.Scene.Tests -c Release --filter FullyQualifiedName~ReadBuildingSmartConstructionSchedule
```

The optional `ReadBuildingSmartLinearPlacementOfSignal` test checks the
[buildingSMART IFC4X3 linear-placement-of-signal example](https://github.com/buildingSMART/IFC4.x-specification-models/blob/56660530270b5b4b778362719ba6db5ecc9846c1/models/alignment-geometries-and-linear-positioning/linear-placement-of-signal/linear-placement-of-signal.ifc).
It checks the two signal occurrences (STEP #3020 and #3031), their GlobalIds, triangle counts and world bounds in
metres, both on the native IFC model and through IOScene. The bounds are calculated from the source polygonal
face sets, mapped-item axes and explicit CartesianPosition frames (#6303 and #6307); this tests the explicit
Cartesian fallback, not positioning from the alignment curve alone.

Download the unmodified sample from that revision (SHA-256
`3c6b97f7a82f1a1d114233702e876f387a03701be0d8a621685e5773ce664c97`), keep it outside the repository,
set `IFCIO_BUILDINGSMART_LINEAR_PLACEMENT_FILE` to its path, and run:

```sh
dotnet test tests/IfcIO.Scene.Tests -c Release --filter FullyQualifiedName~ReadBuildingSmartLinearPlacementOfSignal
```

### Values

When a `SceneValue` has a `Number`, its `Unit` is authoritative and a null `Unit` means dimensionless. The adapter
converts no property or quantity value to SI, so it writes a number only when the value is dimensionless:

- A count quantity (`IfcQuantityCount`) is `Number` with `Unit` null; `Text` is the same number.
- Length, area, volume and weight quantities are in the file's units, which IfcIO does not report for quantities, so
  they are `Kind = Text` with the number only in `Text` (invariant culture, as IfcIO reads it). IfcIO does not read
  time quantities.
- Property values are `Text` as IfcIO reads them. IfcIO keeps a value read from a file as text without its measure
  type (`IfcLengthMeasure`, `IfcInteger`, ...), so the adapter cannot tell a dimensionless value from a dimensioned
  one and does not type it.

The value form written under each key (`Text`, `Kind`, `Unit`) is frozen with the key format.

### Coordinates

Vertices are in world coordinates, in metres, and every instance has no transform, which the contract allows. A file
placed far from the origin (for example at map coordinates) therefore gives large vertex coordinates; a consumer
rebases them, for example on `ComputeBounds().Center`, before narrowing them to float32.

## Limits

- Mapped items (`IfcMappedItem`) are baked into each element's world mesh, so shared geometry is not shared in the
  scene.
- Openings are subtracted from their host with `IfcElement.GetCutMesh`, which needs closed, consistently oriented
  meshes. An opening without a body, or one that cannot be subtracted, gives an `uncut-opening` warning and the host
  keeps its full body there. The cut faces are split along the openings' planes, so a cut element has more
  triangles than its uncut body.
- `skipped-representation-item` warnings identify unreadable IFC items by source STEP IDs, including when the
  remaining items or a fallback still produce geometry. `missing-representation` reports unresolved representation references.
- IfcIO uses `IfcRelContainedInSpatialStructure` and passes known storey assignments to aggregated parts
  (`IfcRelAggregates`). Products with no storey assignment are in the first storey. A file without storeys
  gets IfcIO's default storey `Level 1`, which has no GlobalId. Site, building and project are not tree nodes.
- IfcIO excludes type objects (`IfcWallType`, `IfcDoorStyle`) and door and window lining and panel properties from
  the occurrence list. Type property sets are not read yet; when they are, they will use the same
  `ifc:` keys and come after the occurrence sets in `PropertySetIds`, so a lookup by key finds the occurrence value
  first.
- Property values are text even when the IFC value is a number or a boolean: IfcIO keeps only the text.
- Scene projection omits a whole property set with a `property-set-omitted` warning if expanding complex properties
  would visit more than 10,000 entries or descend beyond 32 complex property levels. A shared child counts at each
  path that reaches it. Flat property sets do not use this expansion budget.
- Length quantities are text in the model's length unit, which may be metres for a file in a different length
  unit (for example centimetres). Area, volume and weight quantities retain the file's values.
- An element without a GlobalId in the file gets a new random GlobalId from IfcIO each time it is read, so its
  `SourceId` is not stable.
- Colours and transparency from IFC surface styles are read separately from physical materials. The imported mesh
  still uses one colour per element: the first readable styled item takes precedence over an associated material or
  the material of a single layer/profile.
- Tasks without planned start and finish are left out; their subtasks
  are kept. Task costs and progress are not converted. Openings, ports, grids, zones, systems and cost schedules are
  not converted.
- The application, author and creation date of the file are not read by IfcIO, so the scene model leaves them empty.
