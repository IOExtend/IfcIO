# Changelog

All notable changes to the `IfcIO` library are documented in this file.

## [Unreleased]

### Added

- Read IFC4.3 triangulated irregular networks (`IfcTriangulatedIrregularNetwork`) as terrain meshes. Triangle flags below zero suppress the corresponding faces; breakline flags keep the triangles visible. Point-number indices and placements are preserved. A completely read body does not substitute a fallback, even when its network is entirely hidden. A fallback body that replaces an incomplete one can fill holes (`-1`) but not voids (`-2` and lower). Terrain surface merging and breakline metadata are not imported.

- Read, write and edit enumerated, list, bounded, table and complex properties: `IfcPropertyEnumeratedValue` with a shared `IfcPropertyEnumeration`, `IfcPropertyListValue`, `IfcPropertyBoundedValue`, `IfcPropertyTableValue` and `IfcComplexProperty`, with values as `IfcValue`. Unchanged imported values keep their types and units on re-save in IFC2X3 and IFC4, lengths, areas, volumes and plane angles in the written project unit, and nested properties keep their order. Each enumeration is written once. Element types keep them in their property sets too. Merge and Extract copy every kind. Properties of these kinds were dropped on import before, and a property set holding only such properties was written empty. The descriptions of properties are now read and written too.
- Read and write IFC4 georeferencing: `IfcModel.MapConversion` holds the map operation of the model context with its `IfcProjectedCRS`. Import adjusts the scale when it converts project lengths, keeping map coordinates in the CRS units. Mapped saves keep supported site, building and storey datums and compensate baked geometry at its written spatial parent. IFC2x3 has no map conversion; omission of an unsupported or invalid conversion is reported.
- Read and write the materials of an element made of several as `IfcElement.MaterialConstituentSet`: an IFC4 `IFCMATERIALCONSTITUENTSET` with each constituent's name, material, fraction and category, and an `IFCMATERIALLIST` of either schema, which IFC2X3 is written as. They were dropped on reading, so a re-save left such an element without materials.
- Read and write the classification references of element types as `IfcTypeProduct.Classifications`, in the same `IFCRELASSOCIATESCLASSIFICATION` relations as those of elements. A type's classifications were dropped when it was read and when it was saved. A relation relates a set of objects, so a reopened type or element may list its references in another order.
- Read and write the material of element types as `IfcTypeProduct.MaterialLayerSet`, `MaterialProfileSet` or `Material`, as IFC associates them: a wall type with its layer set and each wall with a usage of that same set, as Revit exports them. A type's material was dropped when it was read and when it was saved. The `Category` and `Priority` of IFC4 material layers are kept as well, and zero-thickness layers, which IFC2X3 does not allow, are left out of IFC2X3 files with a warning.
- Write an IFC2X3 material profile set, which that schema does not have, as its material, or as an `IFCMATERIALLIST` of its materials, for the type or element it belongs to. `IFCMATERIALPROFILESET` and `IFCMATERIALPROFILESETUSAGE` were written in IFC2X3 files, and readers such as IfcOpenShell dropped the element's material association with them.

### Changed

- `IfcModel.Open` keeps the records of the file as compact text while it reads them. Files with many small records, such as faceted breps, need about half the memory and open in about half the time.

- Imported property measures whose units cannot be preserved during schema migration are written as text where permitted; representable monetary currencies are translated to the target syntax. `SaveWarnings` reports when enumeration values fall back to text and lose their unit, including values with generic numeric types. IFC4 export also reports enumeration names shortened to meet its 255-character label limit.
- Breaking: `IfcPropertySet.Properties` is a `List<IfcProperty>`. Code that reads `Value` or `Type` of an item checks for `IfcPropertySingleValue` first; `IfcPropertySet.GetValue` still returns the text of a single value, and `IfcPropertySet.Find` returns a property of any kind. To migrate, read `pset.Properties.OfType<IfcPropertySingleValue>()` where only single values are wanted, or `property.ToString()` for the text of any kind. CSV import and `IfcPatch.SetProperties` replace a property of another kind with the same name by a single text value. Elements can hold the same property object, and setting its `Value` directly changes it for all of them; `IfcPatch.SetProperties` and CSV import change only the elements they are applied to. A property set with no property that can be written is no longer written, as IFC requires at least one. The scene adapter names each property nested in a complex property after it, as `<Complex>.<Name>`; the diff compares structured values by type and unit, treating equivalent magnitudes as equal where conversion is supported.

### Fixed

- Evaluate Boolean unions of closed shells with a separate weld tolerance for each nearby group. A distant solid no longer coarsens the tolerance enough to erase or open unrelated small solids on import or reopen. Mixed groups that produce open edges are retried at finer tolerances and reported in `BooleanImportWarnings` if they still cannot be closed. Grouping chooses the axis with the fewest candidate shell pairs and reports a failed union if the candidate limit is exceeded.

- Keep sharp mirrored L- and T-section corners local until the parent and sweep placements are combined. Large cancelling offsets could otherwise distort or drop the extrusion. As with filleted sections, the result is retained as a mesh.

- IDS property facets check enumerated, list, bounded and table properties: a value matches when it equals one of the enumerated or list values, a bound or the set point, or a value of the table column whose type is the facet's `dataType`, as IfcTester checks them. A complex property, which IDS 1.0 does not cover, fails a required facet. These properties were not found before.
- IDS property facets check `dataType` against the IFC value type. They require a populated value, so `IfcLogical` unknown does not count. Compatible text edits to structured properties keep the imported type and unit, as on save. Properties of the element's type count too, unless the element has its own property of that name. Property set names, property names and text values are matched as written, with their case and spaces. XML Schema restrictions on a property facet are reported as unsupported, not treated as an omitted value; in requirements, the other facets are still checked.
- IDS property facets compare measures in SI units. An enumeration without an explicit unit uses the project unit for its measure type, even when it has no enumeration reference. Conversion factors are applied before rounding the result, and Fahrenheit uses the factor convention of the source IFC edition. A length, area, volume or plane angle selection without an enumeration reference in a derived or offset unit is saved converted to the project unit, or as text with a save warning when it cannot be converted. A declared unit that cannot be converted is reported instead of comparing the raw value. Amounts of money are compared in their own currency. Unit-bearing `IfcNumericMeasure` values use real-number equality even when the unit is already SI. Unscaled integer count rates are compared exactly; scaled count rates can be fractional in SI.
- Read an entity reference with a STEP print control `\N\` or `\F\` beside it. It was taken as omitted, which could move the profile of a composite section.
- Read a trim of an `IfcTrimmedCurve` with a STEP print control `\N\` or `\F\` inside it. A swept disk along such a directrix was skipped.
- Check IDS material facets as IDS defines them. A material value matches a whole name or category, case-sensitively, instead of any part of the material's name; it is looked for in every assigned layer, profile and constituent, with their names and categories, instead of only in a single material; and several material facets in one applicability must all match instead of any one of them. An unsupported material restriction makes `IsCompliant` false and is listed in `UnsupportedSpecifications`.
- `IfcPatch.Extract` and `IfcPatch.Merge` keep the material layer sets and profile sets of elements, which they dropped. `Merge` converts layer lengths and profile dimensions to the first model's length unit, together with the element's geometry.
- Write a material profile set that cannot be written whole as the materials of its members, with a `SaveWarnings` entry: a constituent set in IFC4 when a member is missing or unsupported, such as an `IFCMATERIALPROFILEWITHOFFSETS`, and an `IFCMATERIALLIST` in IFC2X3. IFC2X3 files contained profile entities that the schema does not have.

## [0.14.0] - 2026-12-29

### Added

- Keep the project, site and building of an opened file when saving: their GlobalIds, the project's description, long name and phase, the site's name, description, long name, reference latitude, longitude and elevation and land title number, and the building's description, long name and elevations of reference height and terrain. New `IfcModel` properties hold them. Saving wrote new GlobalIds, the site name `Site` and none of these attributes. `IfcPatch.Extract` and `IfcPatch.Merge` keep the site and building of the source or first model. A building that the file keeps beside its site stays there. The `IfcSite` keeps its GlobalId when its body was read as terrain, and the terrain proxy gets one derived from it, reported in `SaveWarnings`. A GlobalId that is not a valid IFC GUID or repeats the project's or site's, and a reference angle that `IfcCompoundPlaneAngleMeasure` does not allow, are not written. `IfcBuilding` is written with the 12 attributes that IFC2X3 and IFC4 declare; it had 13.
- `IfcPatch.Extract` and `IfcPatch.Merge` copy spaces with their boundaries, openings with their fillings, the ports of both, grid locations, and the groups, systems and zones of the copied elements and spaces. They dropped all of these. A link to something that `Extract` leaves out (a filling, a bounding element, a group member) is left out too, and `Extract` keeps a group only when it keeps one of its members. The predicate or selector of `Extract` now also chooses the spaces. Each merge input keeps its own links, even if the same input appears twice, and repeated GlobalIds get new IDs. `Merge` converts spaces, openings and fillings from another length unit as it does other elements. Material layer and profile sets, work schedules and cost schedules are still not copied.
- Contain elements that a file contains directly in its `IfcSite` or `IfcBuilding` there again when saving, also through `IfcPatch.Extract` and `IfcPatch.Merge`. They are still read into the first storey, as before, and saving contained them in that storey. An element that is moved to another storey, or assigned to a storey with `AddElement` or `IfcApi.Spatial.AssignContainer`, is contained in that storey. The element's placement is relative to the same site or building, not its storey; a filling keeps its opening-relative placement, also in `Extract` and `Merge` results that keep its host. Parts attached with `IfcRelNests` follow their host, as aggregated parts do, also when `Extract` or `Merge` copy them and the copied host is moved. The model writes one site and one building, so an element from another site or building of its file is saved in its storey and reported in `SaveWarnings`. A merged model has one building as well, and one site if the first input's model writes one, which contain such elements of every input; without a site, elements of another input's site are saved in their storeys and reported in `SaveWarnings`.
- Keep the type of supported, unchanged imported property measures such as thermal transmittance, thermal conductivity, mass, temperature, power, time and money when saving in the original schema. In another schema such a measure is written as text, as before. The reader copies the property's explicit unit, or the source project's default unit, and writes it as the property's `Unit`. This includes explicit user-defined and derived units whose dimensions match the measure, conversion factors given as context-dependent numbers, and an IFC4 sound power or sound pressure given in watts or pascals. A unit shared by several properties, as their explicit unit or as the project's default, is written once. If neither the source nor the output project declares a default for the measure, it can stay typed without a unit. Unreadable assignments, ambiguous defaults malformed unit graphs, and values or conversion factors that a double rounds to zero or infinity, fall back to `IFCTEXT`. So does a unitless monetary or time measure that would otherwise inherit a new currency or time unit from the written project.
- Keep the property and quantity sets of a door or window that only its opening holds, as `AddOpening` makes it. Saving wrote such a filling without them.

- Read and write classification references (`IFCRELASSOCIATESCLASSIFICATION`, `IFCCLASSIFICATIONREFERENCE`, `IFCCLASSIFICATION`) of elements and spaces as `IfcElement.Classifications`, such as Uniclass `EF_25_10`. A reference chain is followed to its system, and a classification associated without an item is read as a reference to the system. They were dropped on reading, so a re-save lost them.

- Import partial IFC4/IFC4X3 tapered revolutions of equally oriented rectangular profiles on one side of the axis. Repair roundoff-scale Boolean triangulation slivers at ordinary site coordinates and diagnose rebased results that materially distort volume or create component contact after placement. Prune disjoint face bounds hierarchically and distinguish an exhausted separation-check budget from lost component separation. Validate tapered Boolean results even when the datum is zero, and save the evaluated closed mesh whenever a retained tapered or extruded operand would lose geometry at export placement, or the tree clips a taper with a half-space. Validate nonempty local results with degenerate faces, and distinguish lost shell contact from an axis interval gap that disappears while the shells stay disjoint. Preserve strict ideal interval separation even below the triangle-contact tolerance, and serialize retained Boolean sweep dimensions and placement parameters with round-trip precision. Resolve ambiguous oblique triangle contacts using exact dyadic predicates within a bounded check budget, and validate retained ordinary revolution geometry in the frame reconstructed by the writer.

- Import IFC4/IFC4X3 mirrored L-section profiles with fitting root fillets in ordinary and disjoint composite extrusions.
- Import IFC4/IFC4X3 mirrored symmetric I-section profiles with fitting root fillets in ordinary and disjoint composite extrusions.
- Import IFC4/IFC4X3 mirrored T-section profiles with fitting root fillets in ordinary and disjoint composite extrusions.
- Diagnose loss of precision in rebased mirrored-section Boolean operations, reuse their operand tessellations within the geometry budget, and keep analytical sibling bounds local in composed composite profiles.
- Import IFC4/IFC4X3 mirrored sharp symmetric I-section profiles in ordinary and disjoint composite extrusions.

- Import IFC4/IFC4X3 mirrored sharp T-section profiles in ordinary and disjoint composite extrusions.

- Import mirrored lipped C-sections with explicit zero or fitting positive bend radii in ordinary and disjoint composite extrusions.

- Import IFC4/IFC4X3 mirrored sharp lipped C-section profiles with omitted bend radius in ordinary and disjoint composite extrusions.

- Import IFC4/IFC4X3 mirrored sharp Z-section profiles in ordinary and disjoint composite extrusions.
- Import IFC4/IFC4X3 mirrored sharp L-section profiles, preserving their reflected parent placement in ordinary and composite extrusions.

- Import IFC4/IFC4X3 mirrored sharp U-section profiles in ordinary and composite extrusions, applying the implicit mirror after parent placement.

- Import separated derived sharp U-sections in composite extrusions, preserving reflection, unequal scale and parent placement.

- Import separated asymmetric I-sections in composite extrusions with independent root fillets and conservative rotated bounds.

- Import separated constant-thickness straight-segment centerline profiles in composite extrusions, with mitered bends and flat ends.

- Import separated U-section profiles in composite extrusions with optional root fillets, exact tangent junctions and conservative rotated bounds.

- Import separated L-section profiles in composite extrusions with optional root fillets, equal-leg defaults and conservative rotated bounds.

- Import separated symmetric I-section profiles in composite extrusions, including all four root fillets and conservative rotated bounds.

- Import separated Z-section profiles in composite extrusions with opposite flanges and optional root fillets.

- Import separated lipped C-channel profiles in composite extrusions, preserving their open lips and rounded bends.

- Import separated T-section profiles in composite extrusions, including root fillets and the rotated enclosing bounds.

- Import separated hollow rectangular profiles in composite extrusions, retaining the bore and checking full outer bounds.

- Import separated rounded rectangular profiles in composite extrusions using the true rotated bounds.

- Import separated trapezium profiles in composite extrusions with their authored offset and placement.

- Import separated elliptical profiles in composite extrusions, checking the true rotated ellipse bounds before
  meshing with 128 segments.

- Import separated circular and circular hollow profiles in composite extrusions, retaining tube bores and
  checking the full circular bounds before meshing (128 segments per circle).

- Small synthetic sample IFC files in `tests/IfcIO.Tests/Fixtures/Representations` for mapped items, polygonal face
  sets, faceted breps with voids, swept disks, tapered extrusions, advanced breps, an element with several item
  types, and a deliberately unsupported CSG solid, with integration tests of their meshes and import diagnostics.
  Each file passes the EXPRESS rules of its schema (IfcOpenShell `--rules`); the tapered extrusion is IFC4, as
  `IfcExtrudedAreaSolidTapered` does not exist in IFC2x3.
  The README lists the supported representation items and describes the skipped-representation diagnostics.

### Fixed

- In IFC4, write an `IFCVIRTUALELEMENT` for a virtual space boundary without a bounding element, and leave out a physical one with a `SaveWarnings` entry. IFC4 requires the element, which IFC2x3 does not, so `MigrateSchema` and `Merge` produced invalid boundaries.
- Write IFC2X3 work and cost schedules as IFC2X3 declares them. Dates are `IFCDATEANDTIME` entities instead of text, in UTC or, for a date of unspecified kind, without a time zone, a task's times are an `IFCSCHEDULETIMECONTROL` with all 23 attributes, given to the task through `IFCRELASSIGNSTASKS`, and a sequence gives its lag in seconds and its description in `Description` instead of `Name`. `IFCTASK`, `IFCWORKSCHEDULE`, `IFCCOSTSCHEDULE` and `IFCCOSTITEM` have their IFC2X3 attributes, with an empty identifier where IFC2X3 requires one and the model has none, the task type and the cost code in `ObjectType`, which IFC2X3 offers for them. Cost values are `IFCCOSTVALUE`, associated with the item through `IFCRELASSOCIATESAPPLIEDVALUE` instead of the abstract `IFCAPPLIEDVALUE` assigned to it as an object, and quantities an `IFCELEMENTQUANTITY` defined on the item. Reading takes these back, IFC2X3 dates in their time zone and daylight saving offset included, or of unspecified kind where the file gives no time zone, seconds written without rounding into the next minute, tasks in the order of the file's assignments, and still reads files from earlier IfcIO versions. A cost schedule's items are linked with `IFCRELSCHEDULESCOSTITEMS`, each schedule keeps its imported `ID` or gets its `GlobalId` as its required unique `ID`, the project's currency is an `IFCMONETARYUNIT` and a value in another currency names its own, and a unit rate gives its basis as one metre, square metre or cubic metre. A schedule in a currency other than the project's keeps it in an `IfcIO_CostSchedule` property set, so each schedule reads back in its own currency, and `ObjectType` keeps the schedule's label. Reading resolves values given as a measure with a unit, prices a value with a unit basis by the item's quantity converted to the basis's unit, picks quantities of the rate's kind and reports what it cannot choose, reads time measures in the project's time unit, which saving now names, reports a time measure too large for the model instead of failing to open, and keeps a schedule's creation date, a cost schedule's status and update date and a work schedule's total float. A task not started is saved without a completion, since IFC requires a positive ratio, and reopens with none. A lag that IFC2X3 cannot give as elapsed time, in work time or as a ratio of a predecessor without a duration, is saved as no lag and named in the new `IfcModel.SaveWarnings`; a ratio of a predecessor with a duration is converted. A task timed in two IFC2X3 schedules keeps the first time, and `IfcModel.ScheduleImportWarnings` names the other. Each rate is priced by the quantity of its own kind, an amount that overflows for its quantity is refused with a warning, and a rate without a quantity of its kind, even beside a quantity of another kind, keeps its basis, a named unit without a conversion included, instead of losing it on saving. An imported value is saved with its own amount and basis only while its item keeps the quantity and unit it was priced for; after an edit it is saved as its extended amount. A currency that IFC2X3 has no monetary unit for is named in `SaveWarnings`. A task in two schedules is assigned to each with a time control of its own, since a time control belongs to one assignment, and its time is read from the first imported schedule that gives one in file order; another control giving the same time is no conflict. Time measures, completions, lags and quantities are written to their full precision, so a duration of one tick and the longest total float read back. A value named `UnitRate` is the item's unit rate only when it is the item's only value and the item has no quantity or one of its kind, and a native one without a unit basis is a flat amount; among others it is billed like them, and a rate the model does not bill is kept in the `IfcIO_CostItem` property set. A rate of a schedule of rates is not billed, an item with amounts in several currencies is reported in both schemas, an unlabelled quantity keeps its kind and unit, a schedule's `ObjectType` is read as its currency only in the layout of earlier IfcIO exports, and a milestone without a `ScheduleDuration` keeps the duration of its dates. Mass and time quantities are written as `IFCQUANTITYWEIGHT` and `IFCQUANTITYTIME`, which IFC2X3 declares, with a rate basis of one kilogram or second, and a rate in a context-dependent unit of the quantity's own is read per unit of that quantity. A quantity in a named context-dependent unit keeps that unit when no rate prices it.
- Write IFC4 work and cost schedules as IFC4 declares them, and read cost schedules from other programs. `IFCWORKSCHEDULE`, `IFCTASK`, `IFCTASKTIME`, `IFCCOSTSCHEDULE` and `IFCCOSTITEM` had too few or too many attributes, so the task type, the cost schedule type and the values after them sat at the wrong positions; a schedule without a start time gets the earliest planned task start, or else its creation date, since IFC4 requires one. Subtasks are written with `IFCRELNESTS` and kept on reopening instead of becoming root tasks, sub cost items use `IFCRELNESTS` instead of `IFCRELNESTING`, which IFC does not define, and an item's cost values are written as `IFCCOSTVALUE`. Reading takes an IFC4 cost item's values, quantities and sub-items as IfcOpenShell and other programs write them, which were dropped before, and still reads files from earlier IfcIO versions. A safety task, which IFC4 has no type for, is written as user-defined with `SAFETY` in `ObjectType` and read back as one. `IfcWorkSchedule.AllTasks` and `IfcCostSchedule.AllCostItems` list root tasks and items in their own order instead of reversed, so a saved schedule keeps its order. An IFC4 cost item keeps its total: cost values are listed with quantities only for a unit rate, which IFC4 multiplies by them, and otherwise as totals, with the quantity in an element quantity and the rate in an `IfcIO_CostItem` property set. Reading multiplies the values of an item with quantities by their total, reads values given as a measure with a monetary unit or as components, takes the currency from the project's monetary unit, which is now written, and reports what it cannot read in `IfcModel.CostImportWarnings`, as it does an item nested twice or under itself. Dates are written in UTC for local times and without a zone for unspecified ones, a user-defined task or cost schedule type is named in `ObjectType`, and a work schedule's total float is read back. A roll-up of one category sums only the sub-items' values of that category and is written back with it, and a roll-up of amounts in several currencies is reported. A rate of a schedule of rates is written as a cost value with its unit basis and no quantity, and a value without quantities keeps its length, area or volume basis on saving. A line priced by another cost item through `IFCRELASSIGNSTOCONTROL` is reported, since that price is not read. Dates keep their fraction of a second, and a task in several schedules is written once, declared and nested once, and assigned to each. An item read from IFC4 bills its own values and adds its sub-items only through a roll-up value, as IFC4 defines it, and keeps both on saving; a category roll-up counts a sub-item's sub-items only where that sub-item rolls up the same category or every one. `ifcio cost` prints the reader's warnings to standard error. A unit rate is taken from a value only when it is named and categorised `UnitRate`, as IfcIO writes it, and only when its rate per unit is finite. A basis of mass or time is kept like one of length, area or volume, an unpriced line keeps its quantities and their kind, and a cost item in several schedules is written once. A unit rate set on an imported line is billed, an item in a schedule of rates keeps its rate in every schedule it is in, a cost value limited to dates keeps them and is reported, a count basis is read whatever the spacing of its measure, a user-defined task keeps its `ObjectType` label, and a task without a time keeps its milestone flag.
- Write the attributes each schema declares for the entities `Save` emits, which other readers check by position: `IFCBUILDING` had one attribute too many in both schemas; in IFC4, `IFCWALL`, `IFCCOLUMN`, `IFCBEAM`, `IFCPIPESEGMENT` and `IFCDUCTSEGMENT` lacked `PredefinedType`, `IFCWINDOW`, `IFCDOOR` and `IFCREINFORCINGBAR` lacked their IFC4 attributes, area, volume, count and weight quantities lacked `Formula`, and `IFCMATERIALLAYER`, `IFCMATERIALLAYERSETUSAGE`, `IFCZONE` and `IFCDISTRIBUTIONSYSTEM` had the wrong number; in IFC2X3, `IFCDOOR`, `IFCREINFORCINGBAR`, `IFCMATERIALLAYER` and `IFCMATERIALLAYERSET` had attributes from IFC4, and pipe and duct segments, which IFC2X3 does not have, are written as `IFCFLOWSEGMENT`. `IFCGROUP` had no `ObjectType`, and `IFCSPACE` wrote `InteriorOrExteriorSpace` before `CompositionType`. A space's interior or exterior classification is written as not defined when it is, instead of internal, and read back on opening, also from files of earlier IfcIO versions, which wrote it before the composition; an IFC4 space keeps a declared type such as `.GFA.`, an omitted one, or a user-defined one with its `ObjectType`, until its classification is set, and an `IFCFLOWSEGMENT` that an IFC2X3 file reopens with keeps its class on the next save instead of becoming a proxy. IFC2X3 has no layer names or layer set descriptions, so those are left out there.
- Ignore tabs and other raw control characters when reading a STEP file, as ISO 10303-21 requires: like a line break, one inside a token or a string is no longer part of it, while an encoded `\X\09` is kept.
- Decode `\S\` in STEP strings using the ISO 8859 tables for the declared STEP implementation level. For example, Hebrew page byte AF reads as an overline in `2;1` and a macron in `4;1`. Unassigned bytes stay as written instead of becoming private-use characters.
- Ignore STEP print controls `\N\` and `\F\` within extended Unicode runs, so they do not invalidate IFC4 space labels or alter the decoded text.
- Aggregate each saved space under its storey with `IFCRELAGGREGATES` instead of listing it in the storey's `IFCRELCONTAINEDINSPATIALSTRUCTURE`. A space is a spatial structure element, which that relation may not contain (its WR31), and which must decompose a storey or another spatial element; IfcOpenShell's validator, with the schema rules on, rejected every saved model with a space. IfcIO already read aggregated spaces, so a reopened model keeps each space on its storey.
- `BcfArchive.Open` and `BcfZipExporter.Read` refuse an archive whose `bcf.version` names a BCF version other than 2.0 or 2.1 with `NotSupportedException` instead of reading it as 2.1. A BCF 3.0 archive keeps its comments under the topic, so they were dropped without a word. An archive without `bcf.version`, or with one that declares no version (no unqualified `Version` root element, or a member that cannot be read or decoded), is read as before (#33). A member that goes past 65,536 bytes is read as before unless it has already declared an unsupported version by then, which is still refused. BCF 2.0 archives are read as far as they match 2.1.
- Write characters outside the Basic Multilingual Plane, such as emoji and musical symbols, in STEP strings as `\X4\` code points instead of as UTF-16 surrogate pairs inside `\X2\`, which holds 16-bit characters. IfcOpenShell dropped such characters from files that IfcIO wrote; IfcIO reads both forms. An isolated surrogate is not an ISO 10646 character and is now written as U+FFFD.
- Save every element class that the schema declares as itself, such as `IfcMember`, `IfcPlate`, `IfcCovering`, `IfcCurtainWall`, `IfcFurniture` and the distribution classes, with the attributes the schema declares after `Tag`; save a class of the other schema as its nearest supertype there, such as an IFC4 `IfcAirTerminal` as an IFC2X3 `IfcFlowTerminal`. Those classes, and `IfcWallStandardCase`, were saved as `IfcBuildingElementProxy`. An element saved again in its file's schema keeps its predefined type and the other attributes after `Tag`: areas are converted to square metres, and a mass, force or pressure is left out, as the saved file declares no unit for it. A standard or elemented case is saved as its parent class. An IFC4 occurrence omits its predefined type, door operation, window partitioning or bar surface when the written type sets it, a door or window turned against the world axes is saved without an operation or partitioning read along them, and so is a mirrored door or window while its body stays mirrored, and the offset of a material layer usage is measured from a placement or Axis representation that is not kept, all of which `SaveWarnings` reports, and changing `LengthUnit` leaves retained occurrence lengths in the coordinate convention written with them. A projection element, an element assembly, a surface feature, and an element without a body that `Open` would skip, are still saved as proxies.
- Read element types (`IFCRELDEFINESBYTYPE`) with their property sets into `TypeProducts` and each element's `TypeProduct`, and write a type with the attributes its schema declares and with its property sets. Types were written with eight attributes where the schema has more, without their property sets, and dropped on reading, so a re-save lost them. A type keeps its predefined type and the other attributes IfcIO does not model when it is saved again in its file's schema; a type the schema lacks is written as the IFC2X3 door or window style or as a building element proxy type, and a door or window style as the IFC4 door or window type with the same operation. A type that only an element refers to is written too. Merged types that share a `GlobalId` are written once when their definitions agree, and each other definition gets a new `GlobalId`. `TypeProductWriteWarnings` lists type data and links that a save leaves out or changes; the CLI prints them to standard error.
- Write BCF archives that the buildingSMART BCF 2.1 schemas accept, except that a perspective `FieldOfView` outside 45 to 60 degrees is written as it is, which a strict check against those schemas reports; the schema still names that limit, but its documentation tells programs to expect other values. Markup and viewpoint files were in a namespace the schemas do not declare, `bcf.version` gave `DetailedVersion` as an attribute instead of an element, a topic's `Viewpoints` were inside `Topic` instead of after the comments, and a viewpoint's components came after the camera, with `Visibility` after `Selection` or missing. Snapshots stay linked to their viewpoints through reopen and save, including a viewpoint that has only a snapshot and viewpoint files without a `Guid`, as in BCF 2.0. Camera coordinates are written to round-trip precision. Non-finite camera values, a `FieldOfView` that is not greater than 0 and less than 180 degrees, unrepresentable component IDs and a viewpoint GUID used twice in a topic are rejected before the destination is changed; validation reports keep an issue whose element id is not an IFC GlobalId, without a viewpoint.
- Reuse a revolved Boolean operand built for the source-bounds proof instead of tessellating and charging it twice.
- Read a profile boundary whose last point does not repeat its first as closed, as IfcOpenShell does: an `IfcIndexedPolyCurve` outer boundary, and an indexed or `IfcPolyline` void. IfcIO dropped such a profile's body without a warning; IfcOpenShell's own API writes slab outlines that way.

- Keep whitespace-only text in BCF topic and comment fields under an `xml:space="preserve"` on the element or an ancestor, as the reader did before it loaded markup with whitespace preserved; ordinary whitespace-only text is still left out.
- Write real-valued properties as STEP REALs with a decimal point: `IFCREAL(2.)` and `IFCREAL(1.E-05)` instead of `IFCREAL(2)` and `IFCREAL(1E-05)`, which strict readers take as an INTEGER or an invalid token. The stored text keeps its digits, and `IfcPropertySet.Add(name, double.MaxValue)` no longer stores a value that reads back as infinity.
- Write BCF dates in UTC: a creation, due or comment date with an offset kept its local clock time under a `Z` label and moved by the offset on every save. Keep fractional seconds of BCF dates, read the topic `DueDate` back from a BCF archive, read `24:00:00` as midnight of the next day, read dates near the ends of the supported range (including `-0001-12-31` with a negative offset) by their UTC instant, leave a `DueDate` that is not a full date and time (such as `18:30:00`), or that is padded with a no-break space or holds a space between XML comments, unset instead of filling in the day it is opened (an invalid creation or comment date keeps its default), round a due date's fraction the same way however its instant is spelled, and write `DueDate`, `AssignedTo` and `Description` in BCF 2.1 topic order.
- Avoid degenerate cap triangles for composite I-section root radii within the profile length tolerance.

- Avoid degenerate cap triangles when rotating T-sections in composite extrusions.

- `IfcPatch.Merge` and `IfcModel.Merge` convert the elements of a model in another length unit to the merged model's: their geometry, their storeys' elevations and their length quantities. Boolean results keep their operands at the new scale, including edits made after opening the model, so cuts smaller than the facets of a curved body are saved too. A polygonal bounded half-space becomes a prism around the first operand, which can be written. Sweeps that cannot stay parametric become meshes with 64 segments around a full turn. Conversion reports the affected element when a Boolean lost operands, when only a mesh of a curved operand is left, when rounding at the new scale would flatten a closed shell or bring a void into contact with another shell, or when checking that exceeds its work limit. Complete evaluated meshes from planar multi-item Boolean bodies still convert as meshes. A retained Boolean that could not be evaluated for display does not cause `Open` to substitute `Body-FallBack`; ordinary IFC save can still write the retained tree. A faceted body writes its enclosed inward-wound shells as voids, not as separate solids. The writer refuses faceted output if it detects contact between a void and its outer shell or another void, or if its classification work limit is reached. An IFC2x3 file with faceted voids does not declare the Coordination View V2.0.
- `IfcPatch.Merge` keeps converted extrusions and revolutions parametric for STEP export unless the destination schema cannot write the profile or rounding would alter the placed geometry. IFC2x3 and IFC4 write sweep parameters at round-trip precision and explicitly close arbitrary profile polylines. Standalone curved sweeps reopen with finer tessellation when the geometry budget allows it. Openings and elements with openings keep the base resolution.
- `IfcPatch.OffsetCoordinates`, `ResetCoordinates` and `ScaleModel` also move or scale the extrusions, revolutions and Boolean operands that saving writes, and the bodies of spaces, openings and their fillings. `ScaleModel` converts bodies as `Merge` does and leaves the model unchanged when a body cannot be converted.
- `ifcio patch --scale` rejects non-finite factors and refuses to write when scaling produces non-finite coordinates or storey elevations.
- Triangulate C-channel composite extrusion caps before section placement to avoid degenerate cap triangles.

- `IfcPatch.Merge` and `IfcModel.Merge` reconcile differently named storeys whose recorded elevations are less than 50 mm apart after conversion to the merged model's length unit. A storey with the same name still matches whatever its elevation. One input model never has two of its storey names brought together by elevation, and a name matched that way also finds the storey for later inputs. A storey without a recorded elevation is matched by name only, and is saved without one instead of as 0.
- Calculate elliptical profile perimeter from its parametric curve rather than a 32-sided polygon,
  preserving the surface quantities under rotation and large coordinate offsets. The arithmetic-geometric mean
  avoids rare quadrature error-estimate cancellations and reduces calculation time.

- `IfcModel.CalculateAllBaseQuantities` gives areas in square metres and volumes in cubic metres in a model whose length unit is not the metre, as the model writes and reads them. In a millimetre model, the default, a 1 m cube was saved with a volume of 1,000,000,000 cubic metres. Lengths stay in the model's unit, and `IfcQuantityCalculator.CalculateBaseQuantities` still works in it.
- Preserve lipped C-channel bend radii, placement, analytic area and perimeter in IFC2x3 and IFC4.
  IFC4 distinguishes an explicit zero internal radius from an omitted radius.

- Preserve inner and outer corner fillets of rectangular hollow profiles in IFC2x3 and IFC4,
  including the opening, profile placement, analytic area and perimeter, and parameterized round trips.

- Keep a successfully evaluated empty tapered Boolean operand empty when clipped again by a valid polygonal bounded half-space, preserving a disjoint solid in a subsequent union.

- In IFC4, nest a distribution port in its element with `IFCRELNESTS`, as IFC4 does for ports of any element, instead of `IFCRELCONNECTSPORTTOELEMENT`, which IFC4 allows only for a distribution element, so a port on a proxy or a wall broke the schema. A port dynamically attached to a distribution duct or pipe segment keeps `IFCRELCONNECTSPORTTOELEMENT`. IFC4 ports have their ten attributes, with `PredefinedType` and `SystemType` written as enumerations; the `IfcDistributionPort` model gains `Attachment` and `PredefinedType`. IFC2X3 keeps `IFCRELCONNECTSPORTTOELEMENT`. Opening a file reads ports from either relation, so ports nested by IfcOpenShell or recent exporters are no longer lost.
  Native IFC4 port `ObjectType` labels are kept separately from those enumerations. Older eight-field IFC4 port
  records recover their system label; a custom label becomes `ObjectType` with `SystemType` set to `USERDEFINED`.
  IFC4 duct and pipe segments write the required `PredefinedType` slot, left unset when no value is written.
  A generic IFC4 `IfcFlowSegment` also keeps its class and dynamic ports.
  A dynamic port of a distribution element that is written as a proxy, such as a fitting or a tank, is nested in that proxy.
  An element that fills an opening and also belongs to a storey is written once, placed relative to its opening, and
  a space boundary keeps its element when that element is on a later storey. Ports of a filling outside the storeys are written too.
  An element with ports is read even when it has no Body, so its ports are no longer lost.
  `IfcPatch.Extract` and `Merge` copy the ports of the elements they keep, and `Merge` converts port positions with their hosts.
  They do not copy spaces, and report the ports of spaces as omitted in `SaveWarnings`.
  Ports nested in an element type are not imported and are reported in `SaveWarnings`.
  The CLI now prints `SaveWarnings` on standard error after writing IFC or IFCZIP.
- Import, export and measure asymmetric I-section root fillets in IFC2x3 and IFC4.

- Z-section profiles preserve both root fillets, with analytic section quantities and IFC2x3/IFC4 round trips.
  Edge radii remain unsupported.

- T-section profiles preserve both root fillets in IFC2x3 and IFC4, including mesh and analytic section quantities.
  Nonzero edge radii and slopes remain unsupported.

- L-angle profiles now mesh the root fillet and calculate analytic area and perimeter. As for symmetric I-sections,
  an unfitting radius or mismatched tapered fillet outlines use sharp corners and report the approximation.

- U-section profiles mesh both inner fillets and calculate their section quantities analytically, preserving
  the radius at round-trip precision. Invalid or incompatible tapered fillets retain matching sharp geometry
  when possible and are reported.

- Symmetric I-section profiles now include the four web-to-flange fillets in the mesh and analytic section quantities.
  A radius that does not fit, or a tapered extrusion whose end outlines match only without fillets, keeps sharp
  corners and is reported in `IfcModel.GeometryImportWarnings`.

- `Extract` and multi-input `Merge` keep the first occurrence of each element GlobalId and assign fresh IFC GlobalIds to later duplicates and to elements with null or empty IDs. The output model retains these IDs across saves, so independent outputs no longer reuse IDs based on the elements' new positions. A single-input `Merge` still returns the original model without repairing IDs.
- CSV import reads quoted fields that contain line breaks, in data rows and in the header, instead of dropping the
  row (#126). A quoted field that is never closed, or one with a line break and text after its closing quote, throws
  `FormatException` with its starting line, and the model is left unchanged. A `"` inside an unquoted field is an
  ordinary character. CSV export quotes values that contain the chosen delimiter.

- `IfcClashDetector` runs the `Clearance` and `Duplicates` clash types (#21). They used to run the hard clash
  test and only copy the type onto the results. `Clearance` reports elements whose surfaces are at most
  `IfcClashOptions.Tolerance` apart, with the gap as `Distance` (zero when they touch or intersect) and its midpoint as
  `ClashPoint`. `Duplicates` reports elements with the same mesh, each vertex within the tolerance. Clash reports and
  BCF topics label the distance as a gap or a duplicate instead of a penetration depth. An undefined
  `IfcClashType` value is rejected.

- Write a distribution port's placement relative to its element's placement, as `IfcPort` requires, with a unit axis from any finite nonzero direction and a reference direction beside it. It was placed relative to an `IfcAxis2Placement3D`, which `PlacementRelTo` does not accept, and had an axis without a reference direction, which `IfcAxis2Placement3D` does not allow; ifcopenshell rejected both. A zero direction uses the default axes; saving a port with a non-finite direction throws `InvalidDataException`.
- Tapered IFC extrusions with a uniformly scaled end now retain holes in polygonal, sharp rectangular
  hollow and circular hollow profiles, instead of dropping the solid.
- `ifcio schedule --export-csv` and `ifcio cost --export-csv` now quote text fields that contain `;`, `,`, `"` or
  a line break, as `ifcio export-csv` does, so such a name no longer breaks its row.

- Keep supported types of unchanged imported property values, including through `IfcPatch.Extract` and `IfcPatch.Merge`, when saving in the original schema. Length, area, volume and plane-angle properties with recognized source units are converted to the written project units before rounding to double precision. A valid explicit property unit takes precedence over project defaults. A measure falls back to `IFCTEXT` if its project unit is ambiguous and no override is supplied, its SI unit has malformed dimensions or prefix fields, its conversion unit has an invalid factor or missing or mismatched dimensions, or its magnitude cannot be preserved. Other malformed or unsupported typed values also fall back to text. A kept string is written again with the writer's escapes, so a raw non-ASCII character or a surrogate pair in `\X2\` reads back the same elsewhere. Valid IFC4 temporal values stay typed, including dates with a timezone and `24:00:00` at midnight. Invalid temporal values, binary values with nonzero padding bits and normalised ratios whose original decimal value exceeds 1 fall back to text. Spaces and the print control directives `\N\` and `\F\` around a value, its literal, its unit or a token of a unit record are token separators, a string keeps its type only when its escapes decode to Unicode (a lone surrogate falls back to text), a project unit assignment with a member that cannot be resolved gives no default, a conversion factor is trusted only from well-formed records, where a trailing comma marks a missing member, a factor may be given as a ratio, and a degree factor that is π/180 rounded to its own precision is read as the degree IfcIO writes, while any other declared factor converts as written.

## [0.13.0] - 2026-12-19

### Added

- IFC import lists every representation item that it leaves out, per element, in the new
  `IfcModel.SkippedRepresentationItems` (product STEP ID, `GlobalId` and name, representation, item entity type and
  the reason) and totals the import in `IfcModel.RepresentationImportSummary`. An element whose body holds several
  items already imported all readable items into one mesh; an unreadable item is now named with its reason instead
  of only counted. The CLI prints one line per skipped item (at most 100) and a summary line on standard error.
  Swept disks that cannot be read, and mapped items without a usable map, now state why.

- IFC import reads `IfcFacetedBrepWithVoids` (the void shells are merged with the outer shell, facing away from the
  material), `IfcAdvancedBrep` and `IfcAdvancedBrepWithVoids` (planar, cylindrical and conical faces follow their
  surface; other surfaces are tessellated as their bound polygons) and `IfcExtrudedAreaSolidTapered` (profiles with
  the same number of vertices are interpolated). Items that are only partly supported or cannot be read are listed in
  the new `IfcModel.GeometryImportWarnings`, which the CLI and `Validate()` report.

- Tapered extrusions can use a uniformly scaled copy of the start profile as their end profile.
  This covers scale-only 2D operators on profiles without voids.

- IFC import retains transformed sharp U-sections defined by `IfcDerivedProfileDef`. IFC2x3
  and IFC4 export their equivalent polygonal boundaries.

- IFC4 and IFC4X3 import supports straight indexed outer and inner rings in voided area profiles.
  Indexed arc segments are still reported as unsupported rather than flattened or ignored.

- Boolean import evaluates `DIFFERENCE`, `INTERSECTION` and `UNION` with solid and nested Boolean second operands,
  and clips with `IfcBoxedHalfSpace` and `IfcPolygonalBoundedHalfSpace` (polyline or straight indexed-curve
  boundaries). Half-space clips of closed meshes are capped and stay closed. Operations that still cannot be evaluated
  (open operands, `UNION` with a half-space, arc or composite-curve boundaries) keep the first operand and are reported
  in `BooleanImportWarnings`. IFC export of polygonal bounded half-spaces is still rejected.
- `IfcElement.GetCutMesh` subtracts the bodies of an element's openings (`IfcRelVoidsElement`) from its mesh and
  counts the openings it could not subtract. The scene adapter draws hosts with their openings cut and reports an
  `uncut-opening` warning for each element with openings left uncut. The stored body, IFC export and the frozen
  exporters are unchanged.

### Changed

- Clash detection and proximity grouping use an AABB tree instead of comparing every pair, with identical results:
  the same clashes in the same order, with the same clash points, distances and groups.
  `IfcClashDetector.DetectClashes` (both overloads) queries a tree of the element boxes,
  `IfcClashDetector.CheckMeshIntersection` queries a tree of the triangles of the second mesh where that tree can prune
  (fine meshes) and otherwise tests every triangle pair with a faster first rejection, and
  `IfcClashGrouper.GroupByProximity` queries a tree of the clash points. Only malformed input behaves differently:
  a filter that throws (for example `ExcludeSameType` on an element with a null `IfcType`) is no longer
  evaluated for pairs whose boxes do not overlap, and a second mesh with an out-of-range triangle index can throw when
  its triangles are indexed, not when the all-pairs loop first reaches the index. An infinite squared cluster distance
  keeps the all-pairs loop in `GroupByProximity`, and one cluster in which every clash is within the cluster distance
  of every other still costs O(n²). `tools/ClashBenchmark` measures the phases against the old all-pairs code.

### Fixed

- Nearly complete revolutions retain their cut faces; STEP export preserves the angle precision near a full turn.

- Revolved solids whose profile touches the rotation axis reuse stationary vertices and omit collapsed side triangles.
  STEP import and export preserve the direction ratios used to identify contact with oblique axes.

- Profile area and extrusion quantities no longer lose precision from large offsets in polygon coordinates.

- `IfcLShapeProfileDef` sections are placed with their bounding-box centre on the IFC profile position, as IFC2x3
  and IFC4 define it, and rotate about it. Previously imported angles were shifted by half their width and depth,
  and exported angles were written with their outer corner as the profile position. The public `Position` still
  locates the outer corner.
- IFC STEP output starts directly with `ISO-10303-21;`, without a UTF-8 byte-order mark. This applies to plain
  files, IFCZIP entries and streams. Reading existing files with a UTF-8 byte-order mark still works.
- The IDS validator reads the IDS 1.0 `cardinality` attribute of property, material and attribute requirements.
  `optional` requirements are checked only when the property, material or attribute is present, and `prohibited`
  requirements fail when it is present (with the given value, if one is specified). Previously only the pre-1.0
  `minOccurs` attribute was read, so `optional` and `prohibited` requirements were treated as required; pre-1.0
  `minOccurs`/`maxOccurs` on facets are still read when `cardinality` is absent.
- The IDS validator applies the specification occurrence given by `minOccurs`/`maxOccurs` on `applicability`. A
  required specification (the IDS default) now fails when no element is applicable, an optional one passes, and a
  prohibited one fails for each applicable element without evaluating its requirements.
- Real-valued IFC properties use the IDS 1.0 tolerance (1e-6 relative plus 1e-6 absolute). Integer properties use
  exact numeric equality, and identifiers use text comparison.

## [0.12.0] - 2026-12-07

### Added

- Read IFC4 and IFC4X3 construction schedules with task dates, nested tasks,
  sequence dependencies, and task outputs assigned to physical elements.
  The scene adapter retains the task hierarchy and element assignments.

### Fixed
- Import reports missing or unreadable shape representation items, including items in partially readable
  and mapped bodies, through the model, validation, CLI and scene adapter.
- Import meshes swept disks along open 3D polylines and linear indexed curves, including optional trimming,
  mitered joints and hollow sections.
- Swept disk import follows curved directrices: `IfcIndexedPolyCurve` arc segments, `IfcTrimmedCurve` of an
  `IfcLine` or `IfcCircle`, and `IfcCompositeCurve` of those (IFC2x3 too, except the indexed curve), with the
  swept disk's `StartParam` and `EndParam` read in the curve's parameter space. `IfcSweptDiskSolidPolygonal`
  rounds its bends with `FilletRadius`. A path that returns to its start becomes a closed ring. Items that cannot
  be read are still reported as skipped.
- Import reads IFC4 and IFC4.3 `IfcPolygonalFaceSet` geometry, including concave polygons, holes and `PnIndex`
  point reindexing. Invalid faces are omitted without altering the other faces.
- Import reads additional concrete IFC products with a `Body` representation, including curtain walls, piles,
  ramps, furniture, distribution equipment, and IFC4.3 infrastructure elements.
- Boolean import preserves nested operands and evaluates chains of plane clips. It reports skipped bounded
  half-spaces and Boolean operations not evaluated in the mesh, and rejects cyclic or excessive trees.
- Swept-solid import applies the profile, solid and object placements to inclined extrusions, revolutions and
  both Boolean operands. IFC re-export preserves world placement and multiple swept body items when a single
  parametric solid cannot represent the result. Mesh export distinguishes open surfaces from closed shells.
- IFC export rejects unsupported compound or incomplete Boolean bodies instead of silently dropping operations
  or writing missing operand references.
- IFC4 `IfcTriangulatedFaceSet` import reads nested coordinate and triangle lists, including `PnIndex`.
- STEP import indexes entities by type once, reuses repeated type names, and reads typed arguments from lazy slices.
- Faceted face import triangulates concave polygons and holes, keeps disjoint bounds as separate regions,
  and omits invalid contours rather than substituting zero coordinates.
- IFC import reads wrapped and direct surface colours, rendering transparency and material definition styles.
  Explicit geometry styles take precedence over associated material colours.
- IFC import recognizes IFC4.3 separately and reports unknown, missing and multiple schema identifiers. IFC4.3
  is read as a subset and is not silently rewritten as IFC4.
- Element factories allocate IDs across the model rather than per storey; the writer avoids generated GlobalId
  collisions, and clash storey filters no longer confuse distinct elements that share a caller-assigned ID.
- IFC export declares feet and inches as conversion-based length units and respects the selected plane angle unit.
  Revolved-solid geometry converts between the file's angle unit and radians in memory. The CLI labels storey elevations in the model's units.
- Length quantities follow the model length unit after import, and metre-based cost quantities retain their explicit unit.
- Read options and `ifcio patch --legacy-ifcio-radian-sweeps` let callers repair older IfcIO files with mislabeled sweep angles.
- IFC import no longer treats type definitions, styles, or lining properties as building element occurrences.
- IFC2x3 and IFC4 exports write the profile attributes expected by each schema for I, L and U sections. IFC2x3
  parameterized profiles also get the required local placement, including at the origin.
- `ifcio validate` returns a non-zero exit code if model validation cannot complete or a requested BCF report cannot
  be written. The model verdict and report-writing errors are reported separately.
- `ifcio` documents the schedule, cost, viewer and grid options on the commands that accept them, sends validation
  diagnostics to standard error, and rejects invalid `patch --offset` values and missing grid inputs.
- `StepReader` splits statements outside quoted strings and comments rather than at physical lines. It reads multiline
  headers and strings, keeps significant spaces, and reports incomplete statements.
- STEP strings decode ISO 8859 page switches and shifted bytes, and four-byte Unicode escapes.

## [0.11.1] - 2026-11-13

### Fixed
- **`IfcIO.Scene` NuGet package**: published for the first time. nuget.org refused `IfcIO.Scene` 0.11.0 because the
  upper bound of its `IOScene` range, `0.2.0-0`, is a version it does not accept in a dependency (a prerelease label of
  one part must start with a letter). The range is now `[0.1.0, 0.2.0-0.0)`, which keeps out every 0.2.0 preview
  except `0.2.0-0`, a version IOScene does not publish.
  `IfcIO` and `IfcIO.Cli` 0.11.1 have the same code as 0.11.0.
- `tools/pack-release.ps1` fails a release whose `IfcIO.Scene` dependency bounds nuget.org would refuse, and one whose
  `IOScene` range has no lower bound.

## [0.11.0] - 2026-11-13

### Added
- **`IfcIO.Scene`**: `IfcSceneReader` converts an IFC file or `IfcModel` into an `IOScene` `SceneDocument` in metres with Z up (GlobalIds as `SourceId` and `IfcGuid`, storeys as levels and tree nodes, property and quantity sets keyed `ifc:`, materials, 4D schedules), with diagnostics for elements without geometry. See `docs/scene-adapter.md`.
- **`IfcIO.Scene` NuGet package**: published on the `IfcIO` release tag and depends on exactly the same `IfcIO` version (`[X.Y.Z]`). It references `IOScene` with the range `[0.1.0, 0.2.0-0)`; a release that would depend on an `IOScene` preview fails. Not published with 0.11.0: nuget.org refused the package because of that range (see 0.11.1).

### Fixed
- **World placement of geometry read from IFC (`IfcModel.Open`)**: element meshes are now in world coordinates. Previously object placements were ignored and every element sat at its local origin.
  - `IfcLocalPlacement` chains (`PlacementRelTo`) are resolved up to the root, relative to the `WorldCoordinateSystem` of the 3D `Model` representation context.
  - `IfcMappedItem` applies `MappingOrigin` and `MappingTarget` (`IfcCartesianTransformationOperator` 2D/3D, uniform and non-uniform scale, mirroring).
  - The full `IfcAxis2Placement3D` of extruded and revolved solids is applied (it was location only), as are rotated `IfcAxis2Placement2D` profile positions of extrusions and non-vertical extrusion directions. `IfcAxis1Placement` locations of revolution axes are read (they were always zero).
  - The first operand of `IfcBooleanResult` / `IfcBooleanClippingResult` honours a rotated `Position`; such an operand is kept as `FirstMesh` instead of a misoriented `FirstSolid`.
  - All items of the `Body` representation are merged (only the first item was read). `IfcFaceBasedSurfaceModel` and `IfcShellBasedSurfaceModel` are read.
  - `IfcDistributionPort.Position` and `Direction` are the port's world placement (they were always the origin and +Z).
- **Length unit read from IFC**: `IfcModel.LengthUnit` comes from the project's `IfcUnitAssignment` (`IfcSIUnit` with any prefix, `IfcConversionBasedUnit`). It was always `Millimetre`. Units with no `IfcLengthUnit` value (for example centimetres) are converted to metres while reading, together with storey elevations.
- **MEP elements are read**: IFC2x3 `IfcFlowSegment`, `IfcFlowFitting`, `IfcFlowTerminal`, `IfcFlowController`, `IfcFlowMovingDevice`, `IfcFlowStorageDevice`, `IfcFlowTreatmentDevice`, `IfcEnergyConversionDevice`, `IfcDistributionChamberElement`, `IfcDistributionControlElement` and IFC4 `IfcPipeFitting`, `IfcDuctFitting` were skipped.

### Changed
- **GLB export follows glTF 2.0 units and axes**: positions are written in metres (converted from `IfcModel.LengthUnit`) with +Y up (IFC `(x, y, z)` becomes `(x, z, -y)`). Vertices are stored relative to the centre of the model, and the root node carries that centre as `translation`, so georeferenced models keep millimetre precision in 32-bit floats. GLB files of millimetre models were previously 1000 times too large and lying on their side.
- OBJ export is unchanged: model length units, Z up, now with world-placed geometry.
- `IfcElement.Solid`, `RevolvedSolid` and `BooleanResult` of read elements still describe the first body item in its own coordinates (only the `Mesh` is world-placed). Writing a read model back therefore still places those solids without the element placement, as before.
- Malformed placement data (a `PlacementRelTo` cycle, an `IfcMappedItem` cycle or mapping nested deeper than 64 levels) makes `IfcModel.Open` throw `InvalidDataException`. So does geometry that expands to more than 1,000,000 + 256 vertices per STEP entity, which guards against nested `IfcMappedItem` amplification.
- For length units without an `IfcLengthUnit` value, only geometry and storey elevations are converted to metres; quantities and property values stay in file units. Such elements get no `Solid` / `RevolvedSolid` / `BooleanResult` (those would stay in file units), so saving writes the metre `Mesh`.
- **Documentation**: the README lists the frozen extras (HTML viewer, GLB/OBJ export, clash, measure, grids, diff, BCF), which get bug fixes only, and their planned replacements.

## [0.10.0] - 2026-11-11

### Major Additions & Capabilities
- **4D Construction Sequencing & Temporal Simulation (`IfcWorkSchedule`, `IfcTask`, `IfcTaskTime` / `IfcIO.Model.Sequence`)**:
  - Full support for construction work schedules (`IFCWORKSCHEDULE`), WBS hierarchies, task durations, milestones, and predecessor/successor relationships (`IFCRELSEQUENCE` with `FinishToStart`, `StartToStart`, `FinishToFinish`, `StartToFinish`).
  - Elements assigned to construction tasks via `IFCRELASSIGNSTOPROCESS`.
  - Temporal 4D simulation engine: query active tasks (`GetActiveTasksAt`), element simulation states (`GetElementStateAt`: `NotStarted`, `Planned`, `InProgress`, `Completed`), and overall schedule progress (`GetProgressAt`) at any given simulation date.
  - Interactive 4D timeline simulation playback integrated into the standalone 3D HTML viewer (`IfcHtmlViewerExporter`).
- **5D Cost Planning & CBS Budgeting (`IfcCostSchedule`, `IfcCostItem`, `IfcCostValue` / `IfcIO.Model.Cost`)**:
  - Hierarchical Cost Breakdown Structure (CBS) supporting predefined schedule types (`Budget`, `CostPlan`, `Estimate`, `Tender`, `Actual`, `Valuation`, `Pricing`).
  - Unit rates, quantities, and automatic cost rollups across hierarchical tree nodes (`item.TotalCost`, `cs.GetTotalCost()`).
  - Applied monetary value breakdown components conforming to `IFCAPPLIEDVALUE`.
  - Element assignments and physical quantity bindings via `IFCRELASSIGNSTOCONTROL`.
  - Full STEP physical file roundtrip serialization and deserialization for IFC4 and IFC2x3.
- **Spatial Zones (`IfcZone` / `IfcIO.Model`)**:
  - Functional spatial zone grouping conforming to `IFCZONE` (inherits `IfcGroup`) for architectural spaces and rooms.
  - Support for thermal, fire safety, acoustic, security, and ventilation zone classifications.
- **Bi-directional buildingSMART BCF 2.1 Archive Container (`BcfArchive` / `IfcIO.Bcf`)**:
  - Full in-memory or stream-based container for reading, querying, editing, and saving `.bcfzip` archives.
  - High-level queries by element GUID (`archive.FindTopicsByElement`), status (`archive.FindTopicsByStatus`), and topic manipulation (`AddTopic`).
  - Complete snapshot image encoding/decoding (`snapshot.png`) and viewpoint camera handling.
- **High-Level IfcOpenShell-Compatible API Facade (`IfcApi` / `IfcIO.Api`)**:
  - High-level, script-like API facade inspired by IfcOpenShell API conventions:
    - `IfcApi.Sequence`: `AddWorkSchedule`, `AddTask`, `AssignProcess`, `AddSequence`.
    - `IfcApi.Cost`: `AddCostSchedule`, `AddCostItem`, `AssignCostControl`, `AssignQuantity`.
    - `IfcApi.Spatial`: `AddZone`, `AssignContainer`.
    - `IfcApi.Root`: `CreateProject`, `CreateStorey`, `CreateWall`, `CreateSlab`, `CreateColumn`, `CreateBeam`.
- **CLI Command Expansion (`IfcIO.Cli`)**:
  - `ifcio schedule`: temporal 4D construction schedule simulation with `--sim-date <date>` and `--export-csv <file.csv>`.
  - `ifcio cost`: 5D cost breakdown and budget reporting with `--export-csv <file.csv>`.
  - `ifcio bcf`: inspect BCF 2.1 coordination archive topics, status, and viewpoints.

## [0.9.0] - 2026-11-11

### Major Additions & Capabilities
- **Spatial Grid System (`IfcGridSystem`, `IfcGridAxis`, `IfcGridIntersection` / `IfcIO.Grids`)**:
  - Full support for straight and multi-axis spatial grids, 2D/3D intersections, nearest grid axis/intersection lookup, and signed directional offset formatting (e.g. `"A (+0.50m) / 1 (-0.20m)"`).
  - Automatic extraction of grid systems from `IFCGRID` and `IFCGRIDAXIS` entities (`model.ExtractGridSystem()`).
  - Element and clash location assignment (`model.AssignGridLocations()`, `report.AssignGridLocations()`).
  - Standalone XML grid definition roundtrip serialization (`grids.SaveXml`, `IfcGridSystem.ReadXml` / `LoadXml`).
- **3D Geometric Measurement Engine (`IfcMeasureEngine` / `IfcIO.Measure`)**:
  - Point-to-point 3D measurement with $\Delta X, \Delta Y, \Delta Z$, horizontal distance, pitch, and azimuth projections (`IfcMeasureEngine.MeasureDistance`).
  - Point-to-mesh shortest distance using Christer Ericson's Voronoi region algorithm (`IfcMeasureEngine.MeasurePointToMesh`).
  - Mesh-to-mesh clearance measurement (`IfcMeasureEngine.MeasureMeshToMesh`).
  - Polyline path cumulative length and segment breakdowns (`IfcMeasureEngine.MeasurePath`).
  - Triangle surface area, normal, and closest point calculations.
  - Mesh surface area, closed volume (tetrahedron divergence theorem), and 3D centroid calculation.
- **Intelligent Clash Grouping & Clustering (`IfcClashGrouper` / `IfcIO.Clash`)**:
  - Spatial 3D proximity grouping using Disjoint-Set (Union-Find) clustering (`report.GroupByProximity`).
  - Primary MEP/structural element grouping (`report.GroupByPrimaryElement`).
  - Building storey grouping (`report.GroupByStorey`).
  - Structural grid location grouping (`report.GroupByGrid`).
  - Group dissolving (`report.UngroupAll`).
  - Grouped buildingSMART BCF 2.1 zip archive export with cluster camera viewpoints.
- **Enhanced Model Repair & Patching Recipes (`IfcPatch` / `IfcIO.Patch`)**:
  - `MigrateSchema`: upgrades IFC2x3 models to IFC4 and enables modern tessellated geometries.
  - `ScaleModel`: uniformly scales model geometry (e.g. converting mm to meters).
  - `SetProperties`: batch property assignment across elements matching an `IfcSelector` query.
- **Standalone 3D WebGL HTML Viewer Enhancements (`IfcHtmlViewerExporter` / `IfcIO.Exporters`)**:
  - Interactive 2-point 3D measurement tool with live distance, delta coordinates, and pitch overlay.
  - 2D canvas overlay drawing of architectural grid axes and bubble labels.
- **CLI Enhancements (`IfcIO.Cli`)**:
  - `ifcio clash`: added `--group <proximity|element|storey|grid>`, `--radius <meters>`, and `--grids <grids.xml>`.
  - `ifcio patch`: added `--recipe <migrate|scale|offset|purge|reset>`, `--scale <factor>`, and `--migrate <schema>`.
  - `ifcio view`: added `--grids <grids.xml>` and `--export-grids <out.xml>`. These options are not available in `ifcio info`.

## [0.8.0] - 2026-11-10

### Major Additions & Capabilities
- **IfcOpenShell-Compatible 3D Geometric Clash Detection (`IfcClashDetector` / `IfcIO.Clash`)**:
  - High-performance collision engine executing broad-phase AABB bounding box pruning and narrow-phase Möller triangle-to-triangle intersection testing in pure managed C#.
  - Cross-model clash detection between contributing discipline models (e.g. Structure vs MEP) and intra-model self-clash detection.
  - Configurable clearance and penetration tolerance, discipline filtering via `IfcSelector` queries, and storey/type exclusions.
  - Direct export of clash reports to structured JSON (`report.SaveJson`) and buildingSMART BCF 2.1 zip archives (`report.SaveBcf`) with perspective camera framing and selected IFC GUIDs.
  - Integrated into `IfcModel.DetectClashes(...)`.
- **IfcOpenShell-Compatible Revision Diff & Comparison (`IfcDiffEngine` / `IfcIO.Diff`)**:
  - Full semantic and geometric comparison between two IFC model revisions (baseline vs revision).
  - Detects Added, Deleted, and Modified elements with detailed change sub-categorization:
    - 3D Geometry changes: vertex differences, bounding box shifts, translation vectors.
    - Property changes: added, removed, and modified property set parameters with old and new values.
    - Quantity changes: delta in physical base quantities (lengths, areas, volumes).
    - Spatial container re-assignments (moved between building storeys).
    - Type changes: modified `IfcTypeProduct` definitions.
  - Direct export of diff reports to structured JSON (`report.SaveJson`) and buildingSMART BCF 2.1 archives (`report.SaveBcf`).
  - Integrated into `IfcModel.Compare(...)`.
- **Standalone 3D WebGL HTML Viewer Export (`IfcHtmlViewerExporter` / `IfcIO.Exporters`)**:
  - Direct export of any IFC model to a self-contained, interactive single-file 3D HTML application (`.html`) with zero external dependencies, CDNs, or server requirements.
  - WebGL rendering with orbit camera controls (rotate, pan, zoom), mesh instancing, and material colors.
  - Live fragment-shader section clipping planes (Cut X, Cut Y, Cut Z sliders).
  - Spatial Tree Navigator (Storeys &rarr; Elements) with isolate / highlight.
  - Property Inspector displaying full element identity, property sets, and physical quantities.
  - Integrated into `IfcModel.SaveHtmlViewer(...)`.
- **CLI Enhancements (`IfcIO.Cli`)**:
  - `ifcio clash <modelA.ifc> [modelB.ifc] [-o <clashes.json>] [--bcf <clashes.bcfzip>] [--tolerance <meters>]`: run geometric clash detection.
  - `ifcio diff <baseline.ifc> <revision.ifc> [-o <diff.json>] [--bcf <changes.bcfzip>] [--tolerance <meters>]`: compare two model revisions.
  - `ifcio view <model.ifc> [-o <model.html>]`: export standalone 3D WebGL HTML viewer.

## [0.7.0] - 2026-11-10

### Major Additions & Capabilities
- **IfcOpenShell-Compatible Query Selector Engine (`IfcSelector` / `IfcIO.Query`)**:
  - Declarative filtering syntax matching IfcOpenShell query selectors:
    - Entity types (`IfcWall`, `IFCWALLSTANDARDCASE`, `*`).
    - Spatial hierarchy containers (`#Level 1`, `@Level 2`).
    - Property, attribute, and quantity filters with operators: `=`, `!=`, `*=`, `^=`, `$=`, `>`, `<`, `>=`, `<=`, and existence checks (`[LoadBearing=TRUE]`, `[FireRating>=60]`, `[Name*='Conc']`).
    - Comma-separated union lists (`IfcWall, IfcColumn`).
  - Native integration: `model.Select(query)` and element extension method `element.Matches(query, model)`.
- **Model Repair, Cleanup, Coordinate Shifting & Merging Recipes (`IfcPatch` / `IfcIO.Patch`)**:
  - Direct 100% managed .NET implementation of IfcOpenShell `ifcpatch` recipe architecture.
  - `Purge`: removes unreferenced, empty, and duplicate property sets, quantity sets, and orphaned empty storeys.
  - `ResetCoordinates`: detects large absolute UTM/Civil coordinates (> 10,000m) and centers geometry at local (0, 0, 0) to eliminate 32-bit/64-bit floating point precision jitter.
  - `OffsetCoordinates`: translates all 3D mesh vertices by an offset vector.
  - `Extract`: slices a subset of elements matching an `IfcSelector` query into a new, self-contained IFC model preserving spatial hierarchy, units, and materials.
  - `Merge`: combines multiple IFC models into a single coordinated model, reconciling storeys by name and elevation and re-indexing IDs sequentially.
- **buildingSMART Information Delivery Specification (IDS 1.0) Audit Engine (`IfcIdsValidator` / `IfcIO.Validation.Ids`)**:
  - Implements the buildingSMART IDS 1.0 specification standard mirroring IfcOpenShell / IfcTester audit pipelines.
  - Validates `<applicability>` criteria (entities, properties, materials) and `<requirements>` facets (properties with minOccurs/values, materials, attributes like Name, Tag, Description).
  - Direct BCF 2.1 integration: `report.SaveBcf(path)` exports compliance issues and failed element GUIDs into a standard `.bcfzip` for BIM issue tracking in Revit, Solibri, and BIMcollab.
- **Tabular Property CSV Roundtrip Bridge (`IfcCsvBridge` / `IfcIO.Model`)**:
  - Mirroring `ifccsv` functionality in pure managed .NET.
  - `ExportCsv`: exports element metadata and custom property set parameters to delimiter-separated spreadsheets (`.csv`).
  - `ImportCsv`: bulk property updates and additions back into IFC model elements matched by `GlobalId` or `Id`.
- **CLI Enhancements (`IfcIO.Cli`)**:
  - `ifcio query <model.ifc> <selector>`: inspect elements matching selector query.
  - `ifcio patch <model.ifc> -o <out.ifc> [--purge] [--reset-coords] [--offset X,Y,Z] [--extract <query>]`: run model repair and coordinate recipes.
  - `ifcio validate-ids <model.ifc> <audit.ids> [--bcf <issues.bcfzip>]`: perform automated IDS 1.0 audit and export BCF topics.
  - `ifcio export-csv <model.ifc> -o <out.csv> [--props P1,P2]`: export tabular property schedules.
  - `ifcio import-csv <model.ifc> --csv <in.csv> -o <out.ifc>`: import modified property parameters into an IFC model.

## [0.6.0] - 2026-11-10

### Major Additions & Capabilities
- **Constructive Solid Geometry (CSG) & Boolean Clipping (`IfcBooleanResult` / `IfcBooleanClippingResult`)**:
  - Exact 3D mesh evaluation (`ToMesh()`) via Sutherland-Hodgman polygon plane clipping without external dependencies.
  - Planar primitives: `IfcPlane` (reference point & normal vector, signed perpendicular distance) and `IfcHalfSpaceSolid` (infinite clipping plane with `AgreementFlag`).
  - Convenient model builder `model.AddClippedSolid(...)` for rafters, slanted roof cuts, foundation trenches, and arbitrary boolean shapes.
  - Full ISO 10303-21 STEP physical file serialization (`IFCBOOLEANCLIPPINGRESULT`, `IFCBOOLEANRESULT`, `IFCHALFSPACESOLID`, `IFCPLANE`) and deserialization.
- **Standard Structural Steel Profiles (`IfcProfileDef` Subtypes)**:
  - `IfcIShapeProfileDef`: parameterized I-beam / H-beam cross-section (`OverallWidth`, `OverallDepth`, `WebThickness`, `FlangeThickness`, `FilletRadius`).
  - `IfcLShapeProfileDef`: parameterized L-angle cross-section (`Depth`, `Width`, `Thickness`, `FilletRadius`).
  - `IfcUShapeProfileDef`: parameterized U-channel cross-section (`Depth`, `FlangeWidth`, `WebThickness`, `FlangeThickness`, `FilletRadius`).
  - Accurate 2D boundary polygons with 3D extrusion (`ToMesh()`) and STEP roundtrip.
- **Topological MEP Ports & Network Connectivity (`IfcDistributionPort`)**:
  - Strongly-typed `IfcDistributionPort` with `IfcFlowDirection` (`Source`, `Sink`, `SourceAndSink`, `NotDefined`).
  - Port-to-element association via `IFCRELCONNECTSPORTTOELEMENT`.
  - Port-to-port topological continuity via `IFCRELCONNECTSPORTS`.
  - Breadth-First Search (BFS) network traversal via `IfcModel.TraceConnectedElements(...)` to navigate connected duct, pipe, and cable networks.
  - Full STEP serialization and deserialization.
- **Multi-layer Material Systems & Structural Profiles (`IfcIO.Model`)**:
  - Layered composite constructions: `IfcMaterialLayer`, `IfcMaterialLayerSet`, `IfcMaterialLayerSetUsage` with reference line offset.
  - Structural profile materials: `IfcMaterialProfile`, `IfcMaterialProfileSet`, `IfcMaterialProfileSetUsage` with cardinal point alignment.
  - Material assignment to building elements via `IFCRELASSOCIATESMATERIAL`.
  - Model helpers: `model.AddMaterialLayerSet(...)`, `model.AssignMaterialLayerSet(...)`, `model.AddMaterialProfileSet(...)`, `model.AssignMaterialProfileSet(...)`.
- **Validation Engine Enhancements (`IfcValidator`)**:
  - `IFC_CSG_OPERAND_MISSING`: verifies operands in boolean results.
  - `IFC_PROFILE_SECTION`: verifies geometric validity constraints ($2 t_f < H$ and $t_w < B$ for I-beams; $t < B, H$ for L-angles; $2 t_f < H$ and $t_w < B$ for U-channels).
  - `IFC_PORT_DIRECTION`: flags ports with undefined flow directions.
  - `IFC_LAYER_THICKNESS`: ensures layer thicknesses are positive and finite.

## [0.5.0] - 2026-11-10

### Major Additions & Capabilities
- **Architectural & MEP Spaces (`IfcSpace` / `IFCSPACE`)**:
  - Strongly-typed `IfcSpace` model representing spatial structures, rooms, zones, and MEP compartments.
  - Attributes: `SpaceNumber` (tag/description), `LongName`, `GrossFloorArea`, `NetFloorArea`, `Height`, `GrossVolume`, `InteriorOrExteriorSpace`.
  - Containment in `IfcBuildingStorey.Spaces` and model aggregation via `model.AllSpaces`.
  - Convenient model builder `model.AddSpace(name, spaceNumber, longName, grossFloorArea, height, storey, mesh)`.
  - Full ISO 10303-21 STEP physical file serialization (`IFCSPACE`) and deserialization.
- **Space Boundaries (`IfcSpaceBoundary` / `IFCRELSPACEBOUNDARY`)**:
  - Strongly-typed `IfcSpaceBoundary` linking spaces to enclosing architectural and structural elements (walls, slabs, columns).
  - Classification: `PhysicalOrVirtual` (`Physical`, `Virtual`), `InternalOrExternal` (`Internal`, `External`).
  - Full STEP serialization and deserialization via `IFCRELSPACEBOUNDARY`.
- **Building Systems & Groups (`IfcSystem` / `IfcGroup`)**:
  - `IfcSystem` representing MEP distribution networks (`IFCDISTRIBUTIONSYSTEM`) and functional building systems (`IFCSYSTEM`).
  - `IfcGroup` representing generic element groups (`IFCGROUP`).
  - Relationship assignment via `IFCRELASSIGNSTOGROUP` with bidirectional referencing.
  - Model-level helpers: `model.AddSystem(...)`, `model.AddGroup(...)`, `model.Systems`, `model.Groups`.
- **buildingSMART BCF 2.1 Issue Management (`IfcIO.Bcf`)**:
  - Complete, zero-dependency read/write implementation of the buildingSMART BIM Collaboration Format 2.1 specification (`.bcfzip`).
  - Strongly-typed models: `BcfTopic`, `BcfComment`, `BcfViewpoint`.
  - Viewpoint camera parameters (`CameraPosition`, `CameraDirection`, `CameraUpVector`, `FieldOfView`) and selected IFC element GUIDs.
  - Serialization engine `BcfZipExporter`: generates compliant `bcf.version`, `markup.bcf`, and `viewpoint.bcfv` XML documents.
  - Validation-to-BCF pipeline: `model.ExportValidationBcf("issues.bcfzip")` converts all validation errors and warnings into actionable BCF topics with attached IFC GUIDs.
- **Model Validation Engine Updates (`IfcValidator`)**:
  - Space validation rules: `IFC_SPACE_AREA` (verifies positive/finite area), `IFC_SPACE_HEIGHT` (verifies positive/finite height).
  - System and group rules: `IFC_SYSTEM_NAME`, `IFC_SYSTEM_EMPTY`, `IFC_GROUP_NAME`.
- **CLI Enhancements (`IfcIO.Cli`)**:
  - Added `--bcf <issues.bcfzip>` to `validate` command for automatic BCF report generation.
  - Added `--spaces` and `--systems` flags to `info` command to inspect spatial structures and MEP systems.

## [0.4.0] - 2026-11-10

### Major Additions & Capabilities
- **Base Quantities & Quantity Takeoff Sets (`IfcQuantitySet` / `IFCELEMENTQUANTITY`)**:
  - Strongly-typed model hierarchy for buildingSMART physical simple quantities: `IfcQuantityLength`, `IfcQuantityArea`, `IfcQuantityVolume`, `IfcQuantityCount`, `IfcQuantityWeight`.
  - Standard buildingSMART Quantity Takeoff builders (`StandardQtoSets`):
    - `WallBaseQuantities` / `Qto_WallBaseQuantities` (Length, Width, Height, GrossFootprintArea, NetSideArea, GrossVolume, NetVolume).
    - `SlabBaseQuantities` / `Qto_SlabBaseQuantities` (Width, Length, Depth, Perimeter, GrossArea, NetArea, GrossVolume, NetVolume).
    - `ColumnBaseQuantities` / `Qto_ColumnBaseQuantities` (Length, CrossSectionArea, OuterSurfaceArea, TotalSurfaceArea, GrossVolume, NetVolume).
    - `BeamBaseQuantities` / `Qto_BeamBaseQuantities` (Length, CrossSectionArea, OuterSurfaceArea, GrossVolume, NetVolume).
    - `WindowBaseQuantities` / `Qto_WindowBaseQuantities`, `DoorBaseQuantities` / `Qto_DoorBaseQuantities`.
  - Automatic geometric quantity calculation engine (`IfcQuantityCalculator`): exact enclosed mesh volume via tetrahedral divergence theorem, total face surface area, cross-section area, profile perimeter, footprint area, and automatic deduction of openings for net volumes.
  - Model-level helper `model.CalculateAllBaseQuantities()` to calculate and attach standard buildingSMART Qto sets across all elements in the entire model.
  - Full ISO 10303-21 STEP physical file serialization (`IFCELEMENTQUANTITY`, `IFCQUANTITYLENGTH`, `IFCQUANTITYAREA`, `IFCQUANTITYVOLUME`, `IFCQUANTITYCOUNT`, `IFCQUANTITYWEIGHT`) linked via `IFCRELDEFINESBYPROPERTIES` and deserialization.
- **Parametric Revolved Swept Solids (`IfcRevolvedAreaSolid`)**:
  - Revolves 2D cross-section profiles (`IfcRectangleProfileDef`, `IfcCircleProfileDef`, `IfcArbitraryClosedProfileDef`) around an axis line (`IfcAxis1Placement`) by a revolution angle $\theta \in (0, 2\pi]$.
  - Automatic on-demand mesh generation (`solid.ToMesh()`) supporting full revolutions ($2\pi$) and partial revolutions with end caps.
  - Model-level helper `model.AddRevolvedSolid(...)`.
  - Full serialization and deserialization of `IFCREVOLVEDAREASOLID` and `IFCAXIS1PLACEMENT`.
- **Model Validation Enhancements (`IfcValidator`)**:
  - Added rule `IFC_QUANTITY_POSITIVE`: verifies that length, area, volume, count, and weight values are non-negative and finite numbers.
  - Added rule `IFC_QUANTITY_NAME`: validates non-whitespace quantity and quantity set names.
  - Added rule `IFC_REVOLVED_ANGLE`: validates that revolution angle is finite and in $(0, 2\pi]$.

## [0.3.0] - 2026-11-10

### Major Additions & Capabilities
- **Parametric Swept Solids (`IfcExtrudedAreaSolid`)**:
  - `IfcProfileDef` base hierarchy with parameterized profiles:
    - `IfcRectangleProfileDef` (`XDim`, `YDim`, optional 2D position placement).
    - `IfcCircleProfileDef` (`Radius`, optional 2D position placement).
    - `IfcArbitraryClosedProfileDef` (boundary polygon points).
  - Sweeps profiles along 3D extrusion direction vectors with custom depths.
  - Automatic on-demand polygon mesh generation (`solid.ToMesh()`) supporting robust ear-clipping polygon triangulation.
  - Fluent model helpers: `model.AddExtrudedRectangle(...)` and `model.AddExtrudedCircle(...)`.
  - Full ISO 10303-21 STEP physical file serialization (`IFCEXTRUDEDAREASOLID`, `IFCRECTANGLEPROFILEDEF`, `IFCCIRCLEPROFILEDEF`, `IFCARBITRARYCLOSEDPROFILEDEF`) under `'SweptSolid'` representation and deserialization.
- **Parametric Openings & Voids (`IfcOpeningElement`)**:
  - `IfcOpeningElement` model type representing architectural voids and cutouts (walls, slabs).
  - Support for filling elements (`opening.Filling`, e.g. `IfcWindow`, `IfcDoor`) installed inside the void.
  - Serialization and deserialization of buildingSMART relationships: `IFCRELVOIDSELEMENT` and `IFCRELFILLSELEMENT`.
  - Helper method `model.AddOpening(...)` with automatic host element linkage.
- **Standard buildingSMART Property Sets (`StandardPsets`)**:
  - Strongly-typed builders for standard Psets:
    - `WallCommon` / `Pset_WallCommon`
    - `SlabCommon` / `Pset_SlabCommon`
    - `ColumnCommon` / `Pset_ColumnCommon`
    - `BeamCommon` / `Pset_BeamCommon`
    - `WindowCommon` / `Pset_WindowCommon`
    - `DoorCommon` / `Pset_DoorCommon`
- **Model Validation Engine (`IfcValidator`)**:
  - Validates spatial structure, 22-char buildingSMART GlobalId format and uniqueness, mesh integrity, and property sets.
  - Validates swept solids: finite positive depths (`IFC_SOLID_DEPTH`), valid profile dimensions (`IFC_PROFILE_DIMENSIONS`), and openings.
- **Direct 3D Rendering of Swept Solids**:
  - `GetEffectiveMesh()` integration into `IfcGlbExporter` and `IfcObjExporter`, enabling instant visualization of swept solids in glTF 2.0 / WebGL / OBJ without manual triangulation.

### Major Additions & Capabilities
- **Cross-Platform CLI (`ifcio`)**:
  - Global .NET CLI tool packaged as `IfcIO.Cli` on NuGet.
  - Subcommands: `info` (with `--report` breakdown), `export` (to GLB, OBJ, IFC, IFCZIP), `pack` (compress to `.ifczip`), `unpack` (extract `.ifc`), and `validate` (ISO 10303-21 structure validation).
- **Full IFC Ingestion & Deserialization (`IfcModel.Open`)**:
  - Comprehensive high-level reconstruction of IFC models from STEP files: Project, Site, Building, Storeys, Elements, Property Sets, Materials, and 3D Meshes.
  - Multi-line STEP statement accumulation and quote-aware tokenization in `StepReader`.
- **IFC4 Modern Tessellation**:
  - Serialization of `IfcTriangulatedFaceSet` and `IfcCartesianPointList3D` under representation type `'Tessellation'` for IFC4 exports (>60% smaller files and faster export).
  - Parsing and reconstruction of `IfcTriangulatedFaceSet` geometry on import.
- **Direct 3D Exporters**:
  - Binary glTF 2.0 exporter (`model.SaveGlb` / `IfcGlbExporter`): PBR materials, smooth/flat vertex normals, scene hierarchy, and double-sided rendering.
  - Wavefront OBJ exporter (`model.SaveObj` / `IfcObjExporter`): vertex geometry and `.mtl` material libraries.
- **IfcZip (.ifczip) Transparent Archive Support**:
  - Built-in compression and decompression for `.ifczip` files using pure managed `System.IO.Compression.ZipArchive`.
- **Type Products & RelDefinesByType**:
  - Reusable `IfcTypeProduct` definitions (`IFCWALLTYPE`, `IFCSLABTYPE`, `IFCCOLUMNTYPE`, `IFCBEAMTYPE`, etc.) linked via `IFCRELDEFINESBYTYPE`.

## [0.1.0] - 2026-11-10

### Initial Public Release

- **Pure Managed STEP Engine**:
  - Pure managed ISO 10303-21 STEP physical file serializer (`StepWriter`) and tokenizer/parser (`StepReader`).
  - Strict string escaping with full Unicode support (`\X2\HHHH...\X0\`).
- **Standard buildingSMART Schemas**:
  - Support for buildingSMART **IFC2x3** (Coordination View V2.0) and **IFC4** (Design Transfer & Reference View).
  - Standard 22-character `IfcGuid` bidirectional conversion and deterministic SHA-256 generation.
- **BIM Modeling API**:
  - High-level fluent builder API: `IfcModel`, `IfcStorey`, `IfcElement`, `IfcMaterial`.
  - 3D Faceted BRep geometry construction (`IfcFacetedBrep`, `IfcClosedShell`, `IfcFace`, `IfcPolyLoop`, `IfcCartesianPoint`).
  - Spatial containment structure: `IfcProject` &rarr; `IfcSite` &rarr; `IfcBuilding` &rarr; `IfcBuildingStorey`.
  - Typed Property Sets (`IfcPropertySet`, `IfcPropertySingleValue`) with `IfcText`, `IfcInteger`, `IfcReal`, `IfcBoolean`.
  - Surface styles and materials (`IfcSurfaceStyle`, `IfcSurfaceStyleShading`, `IfcColourRgb`).
- **Platform & Quality**:
  - Targets **.NET 8.0** and **.NET 10.0** with zero third-party dependencies.
  - Full code analysis with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`.
