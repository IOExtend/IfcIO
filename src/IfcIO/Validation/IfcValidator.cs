using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO.Validation;

/// <summary>
/// Comprehensive validator for IFC object models and STEP physical file structures.
/// </summary>
public static class IfcValidator
{
    private const string BuildingSmartGuidChars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";

    /// <summary>
    /// Validates an <see cref="IfcModel"/> against buildingSMART MVD and geometric integrity rules.
    /// </summary>
    public static IfcValidationResult Validate(IfcModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var issues = new List<IfcValidationIssue>();
        bool ifc2x3 = model.Schema == IfcSchema.Ifc2x3;

        // 1. Project & Schema rules
        if (string.IsNullOrWhiteSpace(model.ProjectName))
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_PROJECT_NAME",
                Severity = IfcIssueSeverity.Error,
                Message = "ProjectName must not be null or whitespace."
            });
        }

        if (model.IsIfc4x3Subset)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_SCHEMA_SUBSET",
                Severity = IfcIssueSeverity.Warning,
                Message = "IFC4X3 is read as a subset. These checks do not validate full IFC4X3 conformance.",
            });
            if (model.UnsupportedPlacementCount > 0)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_UNSUPPORTED_PLACEMENTS",
                    Severity = IfcIssueSeverity.Warning,
                    Message = $"Omitted {model.UnsupportedPlacementCount} representations or ports with unsupported IFC4X3 placements.",
                });
            }
        }
        else if (model.Schema != IfcSchema.Ifc2x3 && model.Schema != IfcSchema.Ifc4)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_SCHEMA_VERSION",
                Severity = IfcIssueSeverity.Warning,
                Message = $"Model specifies non-standard or custom schema '{model.Schema}'."
            });
        }

        foreach (string warning in model.BooleanImportWarnings)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_BOOLEAN_IMPORT",
                Severity = IfcIssueSeverity.Warning,
                Message = warning,
            });
        }

        foreach (var item in model.RepresentationImportWarnings)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_GEOMETRY_IMPORT",
                Severity = IfcIssueSeverity.Warning,
                Message = item.ToString(),
            });
        }

        foreach (string warning in model.GeometryImportWarnings)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_GEOMETRY_IMPORT",
                Severity = IfcIssueSeverity.Warning,
                Message = warning,
            });
        }

        foreach (string warning in model.QuantityImportWarnings)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_QUANTITY_IMPORT",
                Severity = IfcIssueSeverity.Warning,
                Message = warning,
            });
        }

        // 2. GlobalId uniqueness and format
        var seenGuids = new Dictionary<string, string>(StringComparer.Ordinal);

        void CheckGlobalId(string? globalId, string entityDescription)
        {
            if (string.IsNullOrEmpty(globalId))
            {
                return;
            }

            if (globalId.Length != 22)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_GLOBAL_ID_LENGTH",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"GlobalId '{globalId}' has invalid length ({globalId.Length}). buildingSMART standard requires exactly 22 characters.",
                    EntityName = entityDescription
                });
            }
            else
            {
                bool validChars = true;
                foreach (char c in globalId)
                {
                    if (!BuildingSmartGuidChars.Contains(c))
                    {
                        validChars = false;
                        break;
                    }
                }

                if (!validChars)
                {
                    issues.Add(new IfcValidationIssue
                    {
                        RuleId = "IFC_GLOBAL_ID_CHARS",
                        Severity = IfcIssueSeverity.Error,
                        Message = $"GlobalId '{globalId}' contains characters outside the buildingSMART base64 character set.",
                        EntityName = entityDescription
                    });
                }
            }

            if (seenGuids.TryGetValue(globalId, out var previous))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_GLOBAL_ID_UNIQUE",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"Duplicate GlobalId '{globalId}' shared between '{previous}' and '{entityDescription}'.",
                    EntityName = entityDescription
                });
            }
            else
            {
                seenGuids[globalId] = entityDescription;
            }
        }

        // 3. Storey & Spatial Structure
        if (model.Storeys.Count == 0)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_SPATIAL_STOREYS",
                Severity = IfcIssueSeverity.Warning,
                Message = "Model has zero IfcBuildingStoreys defined. Elements are not partitioned across building levels."
            });
        }

        for (int s = 0; s < model.Storeys.Count; s++)
        {
            var storey = model.Storeys[s];
            string storeyDesc = $"Storey '{storey.Name}'";

            CheckGlobalId(storey.GlobalId, storeyDesc);

            if (!double.IsFinite(storey.Elevation))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_STOREY_ELEVATION",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"Storey elevation is non-finite: {storey.Elevation}.",
                    EntityName = storeyDesc
                });
            }
        }

        // 4. Elements & Geometric Integrity
        var allElements = model.AllElements.ToList();

        for (int e = 0; e < allElements.Count; e++)
        {
            var element = allElements[e];
            string elemDesc = $"{element.IfcType} '{element.Name}' (ID {element.Id})";

            CheckGlobalId(element.GlobalId, elemDesc);

            if (!element.IfcType.StartsWith("IFC", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_TYPE_NAME_PREFIX",
                    Severity = IfcIssueSeverity.Warning,
                    Message = $"IfcType '{element.IfcType}' does not start with standard 'IFC' prefix.",
                    EntityName = elemDesc
                });
            }

            ValidateGeometry(element, elemDesc, ifc2x3, issues);

            // Openings validation
            if (element.Openings.Count > 0)
            {
                foreach (var opening in element.Openings)
                {
                    string opDesc = $"Opening '{opening.Name}' (ID {opening.Id}) in {elemDesc}";
                    CheckGlobalId(opening.GlobalId, opDesc);
                    ValidateGeometry(opening, opDesc, ifc2x3, issues);
                }
            }

            // Property set validation
            ValidatePropertySets(element.PropertySets, elemDesc, issues);

            // Quantity set validation
            ValidateQuantitySets(element.QuantitySets, elemDesc, issues);
        }

        // 5. Type Products
        for (int t = 0; t < model.TypeProducts.Count; t++)
        {
            var typeProd = model.TypeProducts[t];
            string typeDesc = $"TypeProduct '{typeProd.Name}'";

            CheckGlobalId(typeProd.GlobalId, typeDesc);
            ValidatePropertySets(typeProd.PropertySets, typeDesc, issues);
        }

        // 6. Spaces validation
        var allSpaces = model.AllSpaces.ToList();
        for (int sp = 0; sp < allSpaces.Count; sp++)
        {
            var space = allSpaces[sp];
            string spaceDesc = $"Space '{space.Name}' (ID {space.Id})";

            CheckGlobalId(space.GlobalId, spaceDesc);

            if (space.Height <= 0 || !double.IsFinite(space.Height))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_SPACE_HEIGHT",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"Space height must be positive and finite (actual: {space.Height}).",
                    EntityName = spaceDesc,
                    ElementId = space.Id,
                    GlobalId = space.GlobalId,
                });
            }

            if (space.GrossFloorArea < 0 || !double.IsFinite(space.GrossFloorArea))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_SPACE_AREA",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"Space gross floor area must be non-negative and finite (actual: {space.GrossFloorArea}).",
                    EntityName = spaceDesc,
                    ElementId = space.Id,
                    GlobalId = space.GlobalId,
                });
            }

            ValidateGeometry(space, spaceDesc, ifc2x3, issues);
            ValidatePropertySets(space.PropertySets, spaceDesc, issues);
            ValidateQuantitySets(space.QuantitySets, spaceDesc, issues);
        }

        // 7. Systems and Groups validation
        foreach (var sys in model.Systems)
        {
            string sysDesc = $"System '{sys.Name}' ({sys.SystemType})";
            if (string.IsNullOrWhiteSpace(sys.Name))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_SYSTEM_NAME",
                    Severity = IfcIssueSeverity.Error,
                    Message = "System name must not be empty or whitespace.",
                    EntityName = sysDesc
                });
            }
            if (sys.Elements.Count == 0)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_SYSTEM_EMPTY",
                    Severity = IfcIssueSeverity.Warning,
                    Message = $"System '{sys.Name}' contains no assigned elements.",
                    EntityName = sysDesc
                });
            }
            CheckGlobalId(sys.GlobalId, sysDesc);
        }

        foreach (var grp in model.Groups)
        {
            string grpDesc = $"Group '{grp.Name}'";
            if (string.IsNullOrWhiteSpace(grp.Name))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_GROUP_NAME",
                    Severity = IfcIssueSeverity.Error,
                    Message = "Group name must not be empty or whitespace.",
                    EntityName = grpDesc
                });
            }
            CheckGlobalId(grp.GlobalId, grpDesc);
        }

        // 8. MEP Distribution Ports validation
        foreach (var port in model.AllPorts)
        {
            string portDesc = $"DistributionPort '{port.Name}' (ID {port.Id})";
            CheckGlobalId(port.GlobalId, portDesc);
            if (port.FlowDirection == IfcFlowDirection.NotDefined)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PORT_DIRECTION",
                    Severity = IfcIssueSeverity.Warning,
                    Message = $"Distribution port '{port.Name}' flow direction is NotDefined.",
                    EntityName = portDesc,
                });
            }
        }

        // 9. Material Layer Sets validation
        foreach (var ls in model.MaterialLayerSets)
        {
            string lsDesc = $"MaterialLayerSet '{ls.LayerSetName}'";
            if (ls.Layers.Count == 0)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_LAYER_SET_EMPTY",
                    Severity = IfcIssueSeverity.Warning,
                    Message = $"Material layer set '{ls.LayerSetName}' contains no layers.",
                    EntityName = lsDesc,
                });
            }
            else
            {
                for (int i = 0; i < ls.Layers.Count; i++)
                {
                    var layer = ls.Layers[i];
                    if (layer.LayerThickness <= 0 || !double.IsFinite(layer.LayerThickness))
                    {
                        issues.Add(new IfcValidationIssue
                        {
                            RuleId = "IFC_LAYER_THICKNESS",
                            Severity = IfcIssueSeverity.Error,
                            Message = $"Material layer #{i + 1} '{layer.Name ?? layer.Material.Name}' thickness must be positive and finite (actual: {layer.LayerThickness}).",
                            EntityName = lsDesc,
                        });
                    }
                }
            }
        }

        return new IfcValidationResult { Issues = issues };
    }

    private static void ValidateGeometry(IfcElement element, string entityName, bool ifc2x3, List<IfcValidationIssue> issues)
    {
        if (element.Mesh is { } mesh)
        {
            ValidateMesh(mesh, entityName, issues);
        }

        // Imported swept solids can have a mesh and still be exported as parametric geometry.
        if (element.Solid is { } solid)
        {
            ValidateSolid(solid, entityName, ifc2x3, issues);
        }
        else if (element.RevolvedSolid is { } revolved)
        {
            ValidateRevolvedSolid(revolved, entityName, ifc2x3, issues);
        }
        else if (element.Mesh is null && element.BooleanResult is { } csg)
        {
            ValidateCsg(csg, entityName, ifc2x3, issues);
        }
    }

    private static void ValidateSolid(IfcExtrudedAreaSolid solid, string entityName, bool ifc2x3, List<IfcValidationIssue> issues)
    {
        if (solid.Depth <= 0 || !double.IsFinite(solid.Depth))
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_SOLID_DEPTH",
                Severity = IfcIssueSeverity.Error,
                Message = $"Extruded solid depth must be a positive finite number (actual: {solid.Depth}).",
                EntityName = entityName
            });
        }

        ValidateProfile(solid.Profile, entityName, ifc2x3, issues);
    }

    private static void ValidateRevolvedSolid(IfcRevolvedAreaSolid solid, string entityName, bool ifc2x3, List<IfcValidationIssue> issues)
    {
        if (solid.Angle <= 0 || !double.IsFinite(solid.Angle) || solid.Angle > IfcRevolvedAreaSolid.MaxToleratedAngle)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_REVOLVED_ANGLE",
                Severity = IfcIssueSeverity.Error,
                Message = $"Revolved solid angle must be in range (0, 2pi] (actual: {solid.Angle}).",
                EntityName = entityName
            });
        }

        if (solid.Axis.Axis.Length < 1e-6)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_REVOLVED_AXIS",
                Severity = IfcIssueSeverity.Error,
                Message = "Revolved solid axis direction must not be zero vector.",
                EntityName = entityName
            });
        }

        if (solid.Profile?.HasVoids == true)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_REVOLVED_PROFILE",
                Severity = IfcIssueSeverity.Error,
                Message = "Revolving a profile with voids is not supported.",
                EntityName = entityName
            });
        }

        ValidateProfile(solid.Profile, entityName, ifc2x3, issues);
    }

    private static void ValidateProfile(IfcProfileDef? profile, string entityName, bool ifc2x3, List<IfcValidationIssue> issues)
    {
        if (profile is null)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_SOLID_PROFILE",
                Severity = IfcIssueSeverity.Error,
                Message = "Solid has null profile.",
                EntityName = entityName
            });
        }
        else if (profile is IfcCenterLineProfileDef { IsValid: false })
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_PROFILE_SECTION",
                Severity = IfcIssueSeverity.Error,
                Message = "Centerline profile requires a simple open 2D polyline and valid constant thickness.",
                EntityName = entityName
            });
        }
        else if (profile is IfcArbitraryProfileDefWithVoids { TriangulatedCap: null })
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_PROFILE_SECTION",
                Severity = IfcIssueSeverity.Error,
                Message = "Profile with voids requires a simple exterior and enclosed, nonintersecting holes.",
                EntityName = entityName
            });
        }
        else if (profile is IfcRectangleProfileDef rect)
        {
            if (rect.XDim <= 0 || !double.IsFinite(rect.XDim) || rect.YDim <= 0 || !double.IsFinite(rect.YDim))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_DIMENSIONS",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"Rectangle profile dimensions must be positive finite numbers (XDim: {rect.XDim}, YDim: {rect.YDim}).",
                    EntityName = entityName
                });
            }
        }
        else if (profile is IfcCircleHollowProfileDef { IsValid: false })
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_PROFILE_DIMENSIONS",
                Severity = IfcIssueSeverity.Error,
                Message = "Circular hollow profile requires a positive radius, a wall thinner than the radius and a finite placement.",
                EntityName = entityName
            });
        }
        else if (profile is IfcCircleProfileDef circ)
        {
            if (circ.Radius <= 0 || !double.IsFinite(circ.Radius))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_DIMENSIONS",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"Circle profile radius must be a positive finite number (actual: {circ.Radius}).",
                    EntityName = entityName
                });
            }
        }
        else if (profile is IfcRectangleHollowProfileDef hollow && (!hollow.HasValidDimensions || !hollow.HasValidPlacement))
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_PROFILE_DIMENSIONS",
                Severity = IfcIssueSeverity.Error,
                Message = "Hollow rectangle requires finite dimensions and placement, positive wall thickness less than half either dimension, and corner radii that fit without closing the opening.",
                EntityName = entityName
            });
        }
        else if (profile is IfcRoundedRectangleProfileDef rounded)
        {
            if (!rounded.HasValidDimensions)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_DIMENSIONS",
                    Severity = IfcIssueSeverity.Error,
                    Message = "Rounded rectangle dimensions and radius must be positive and finite; the radius cannot exceed half either dimension.",
                    EntityName = entityName
                });
            }
            if (!rounded.HasValidPlacement)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_PLACEMENT",
                    Severity = IfcIssueSeverity.Error,
                    Message = "Rounded rectangle centre and rotation must be finite.",
                    EntityName = entityName
                });
            }
        }
        else if (profile is IfcEllipseProfileDef ellipse)
        {
            if (!ellipse.HasValidSemiAxes)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_DIMENSIONS",
                    Severity = IfcIssueSeverity.Error,
                    Message = "Ellipse profile semi-axes must be positive finite numbers.",
                    EntityName = entityName
                });
            }
            if (!ellipse.HasValidPlacement)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_PLACEMENT",
                    Severity = IfcIssueSeverity.Error,
                    Message = "Ellipse profile centre and rotation must be finite.",
                    EntityName = entityName
                });
            }
        }
        else if (profile is IfcTrapeziumProfileDef trapezium)
        {
            if (!trapezium.HasValidDimensions)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_DIMENSIONS",
                    Severity = IfcIssueSeverity.Error,
                    Message = "Trapezium profile dimensions must be positive finite numbers.",
                    EntityName = entityName
                });
            }
            if (!trapezium.HasValidPlacement)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_PLACEMENT",
                    Severity = IfcIssueSeverity.Error,
                    Message = "Trapezium profile offset and placement must be finite.",
                    EntityName = entityName
                });
            }
        }
        else if (profile is IfcTShapeProfileDef tee && (!tee.HasValidDimensions || !tee.HasValidPlacement || !tee.HasValidCentre || !tee.HasValidFillet))
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_PROFILE_DIMENSIONS",
                Severity = IfcIssueSeverity.Error,
                Message = "T-profile dimensions and placement must be finite, each thickness must be positive and smaller than its corresponding overall dimension, and the root fillet must fit.",
                EntityName = entityName
            });
        }
        else if (profile is IfcAsymmetricIShapeProfileDef asymmetric)
        {
            if (!asymmetric.HasValidDimensions || !asymmetric.HasValidPlacement)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_DIMENSIONS",
                    Severity = IfcIssueSeverity.Error,
                    Message = "Asymmetric I-profile requires finite placement and positive dimensions, with room for the web between the flanges.",
                    EntityName = entityName
                });
            }
            else if (!asymmetric.IsValidFor(ifc2x3))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_SECTION",
                    Severity = IfcIssueSeverity.Error,
                    Message = "IFC2x3 asymmetric I-profile requires the top flange width not to exceed the bottom flange width, a bottom flange thinner than half the overall depth, and a positive finite centre of gravity when present.",
                    EntityName = entityName
                });
            }
            else if (!asymmetric.HasSupportedModifiers(ifc2x3))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_SECTION",
                    Severity = IfcIssueSeverity.Error,
                    Message = "Asymmetric I-profile requires fitting root fillets, sharp edges and parallel flanges; the target schema must represent both radii and the IFC2x3 bottom radius must not exceed (OverallDepth - 2 * BottomFlangeThickness) / 2.",
                    EntityName = entityName
                });
            }
        }
        else if (profile is IfcIShapeProfileDef ishape)
        {
            if (ishape.OverallWidth <= 0 || !double.IsFinite(ishape.OverallWidth) ||
                ishape.OverallDepth <= 0 || !double.IsFinite(ishape.OverallDepth) ||
                ishape.WebThickness <= 0 || !double.IsFinite(ishape.WebThickness) ||
                ishape.FlangeThickness <= 0 || !double.IsFinite(ishape.FlangeThickness))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_DIMENSIONS",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"I-Shape profile dimensions must be positive finite numbers (Width: {ishape.OverallWidth}, Depth: {ishape.OverallDepth}, Web: {ishape.WebThickness}, Flange: {ishape.FlangeThickness}).",
                    EntityName = entityName
                });
            }
            else if (2.0 * ishape.FlangeThickness >= ishape.OverallDepth || ishape.WebThickness >= ishape.OverallWidth)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_SECTION",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"I-Shape profile violation: 2*FlangeThickness ({2.0 * ishape.FlangeThickness}) must be < Depth ({ishape.OverallDepth}) and WebThickness ({ishape.WebThickness}) < Width ({ishape.OverallWidth}).",
                    EntityName = entityName
                });
            }
            else if (!ishape.HasValidFillet)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_SECTION",
                    Severity = IfcIssueSeverity.Error,
                    Message = "I-Shape fillet radius must fit between the web and flanges.",
                    EntityName = entityName
                });
            }
        }
        else if (profile is IfcLShapeProfileDef lshape)
        {
            if (lshape.Depth <= 0 || !double.IsFinite(lshape.Depth) ||
                lshape.Width <= 0 || !double.IsFinite(lshape.Width) ||
                lshape.Thickness <= 0 || !double.IsFinite(lshape.Thickness))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_DIMENSIONS",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"L-Shape profile dimensions must be positive finite numbers (Depth: {lshape.Depth}, Width: {lshape.Width}, Thickness: {lshape.Thickness}).",
                    EntityName = entityName
                });
            }
            else if (lshape.Thickness >= lshape.Width || lshape.Thickness >= lshape.Depth)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_SECTION",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"L-Shape profile violation: Thickness ({lshape.Thickness}) must be less than Width ({lshape.Width}) and Depth ({lshape.Depth}).",
                    EntityName = entityName
                });
            }
            else if (!lshape.HasValidFillet)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_SECTION",
                    Severity = IfcIssueSeverity.Error,
                    Message = "L-Shape fillet radius must fit between the legs.",
                    EntityName = entityName
                });
            }
        }
        else if (profile is IfcZShapeProfileDef zed && (!zed.HasValidDimensions || !zed.HasValidPlacement || !zed.HasValidFillet))
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_PROFILE_DIMENSIONS",
                Severity = IfcIssueSeverity.Error,
                Message = "Z-profile dimensions and placement must be finite, with web thickness less than flange width, flange thickness less than half the depth and any root fillet fitting the web and flange.",
                EntityName = entityName
            });
        }
        else if (profile is IfcCShapeProfileDef channel && (!channel.HasValidDimensions || !channel.HasValidPlacement || !channel.HasValidCentre || !channel.HasValidFillet || ifc2x3 && channel.InternalFilletRadius == 0))
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_PROFILE_DIMENSIONS",
                Severity = IfcIssueSeverity.Error,
                Message = "C-channel dimensions and placement must be finite. Each lip must fit within half the depth, and the fillet must fit between the bends and meet the schema requirements.",
                EntityName = entityName
            });
        }
        else if (profile is IfcUShapeProfileDef ushape)
        {
            if (!ushape.HasValidPlacement)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_PLACEMENT",
                    Severity = IfcIssueSeverity.Error,
                    Message = "U-profile centre and rotation must be finite.",
                    EntityName = entityName
                });
            }
            if (ushape.Depth <= 0 || !double.IsFinite(ushape.Depth) ||
                ushape.FlangeWidth <= 0 || !double.IsFinite(ushape.FlangeWidth) ||
                ushape.WebThickness <= 0 || !double.IsFinite(ushape.WebThickness) ||
                ushape.FlangeThickness <= 0 || !double.IsFinite(ushape.FlangeThickness))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_DIMENSIONS",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"U-Shape profile dimensions must be positive finite numbers (Depth: {ushape.Depth}, FlangeWidth: {ushape.FlangeWidth}, Web: {ushape.WebThickness}, Flange: {ushape.FlangeThickness}).",
                    EntityName = entityName
                });
            }
            else if (2.0 * ushape.FlangeThickness >= ushape.Depth || ushape.WebThickness >= ushape.FlangeWidth)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_SECTION",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"U-Shape profile violation: 2*FlangeThickness ({2.0 * ushape.FlangeThickness}) must be < Depth ({ushape.Depth}) and WebThickness ({ushape.WebThickness}) < FlangeWidth ({ushape.FlangeWidth}).",
                    EntityName = entityName
                });
            }
            else if (!ushape.HasValidFillet)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PROFILE_SECTION",
                    Severity = IfcIssueSeverity.Error,
                    Message = "U-Shape profile fillet radius must be finite and fit between the web and flanges.",
                    EntityName = entityName
                });
            }
        }
    }

    private static void ValidateCsg(IfcBooleanResult csg, string entityName, bool ifc2x3, List<IfcValidationIssue> issues)
    {
        if (csg.FirstSolid is null && csg.FirstRevolved is null && csg.FirstMesh is null && csg.FirstBoolean is null)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_CSG_OPERAND_MISSING",
                Severity = IfcIssueSeverity.Error,
                Message = "CSG Boolean result must have a valid first operand solid or mesh.",
                EntityName = entityName
            });
        }
        else if (csg.FirstSolid is not null)
        {
            ValidateSolid(csg.FirstSolid, entityName, ifc2x3, issues);
        }
        else if (csg.FirstBoolean is not null)
        {
            ValidateCsg(csg.FirstBoolean, entityName, ifc2x3, issues);
        }

        if (csg.SecondHalfSpace is null && csg.SecondSolid is null && csg.SecondRevolved is null
            && csg.SecondMesh is null && csg.SecondBoolean is null)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_CSG_OPERAND_MISSING",
                Severity = IfcIssueSeverity.Error,
                Message = "CSG Boolean result must have a valid second operand (clipping half-space, cutting solid, or mesh).",
                EntityName = entityName
            });
        }
        else if (csg.SecondSolid is not null)
        {
            ValidateSolid(csg.SecondSolid, entityName, ifc2x3, issues);
        }
        else if (csg.SecondRevolved is not null)
        {
            ValidateRevolvedSolid(csg.SecondRevolved, entityName, ifc2x3, issues);
        }
        else if (csg.SecondBoolean is not null)
        {
            ValidateCsg(csg.SecondBoolean, entityName, ifc2x3, issues);
        }
    }

    private static void ValidateQuantitySets(List<IfcQuantitySet> qsets, string entityName, List<IfcValidationIssue> issues)
    {
        foreach (var qset in qsets)
        {
            string qsetDesc = $"QuantitySet '{qset.Name}' in {entityName}";
            if (string.IsNullOrWhiteSpace(qset.Name))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_QUANTITY_NAME",
                    Severity = IfcIssueSeverity.Error,
                    Message = "Quantity set name must not be whitespace.",
                    EntityName = entityName
                });
            }

            foreach (var q in qset.Quantities)
            {
                if (string.IsNullOrWhiteSpace(q.Name))
                {
                    issues.Add(new IfcValidationIssue
                    {
                        RuleId = "IFC_QUANTITY_NAME",
                        Severity = IfcIssueSeverity.Error,
                        Message = $"Physical quantity in {qsetDesc} has null or whitespace name.",
                        EntityName = entityName
                    });
                }

                double val = q switch
                {
                    IfcQuantityLength ql => ql.LengthValue,
                    IfcQuantityArea qa => qa.AreaValue,
                    IfcQuantityVolume qv => qv.VolumeValue,
                    IfcQuantityCount qc => qc.CountValue,
                    IfcQuantityWeight qw => qw.WeightValue,
                    _ => 0.0,
                };

                if (val < 0 || !double.IsFinite(val))
                {
                    issues.Add(new IfcValidationIssue
                    {
                        RuleId = "IFC_QUANTITY_POSITIVE",
                        Severity = IfcIssueSeverity.Error,
                        Message = $"Physical quantity '{q.Name}' value must be non-negative finite number (actual: {val}).",
                        EntityName = qsetDesc
                    });
                }
            }
        }
    }

    private static void ValidateMesh(IfcMesh mesh, string entityName, List<IfcValidationIssue> issues)
    {
        if (mesh.Vertices.Count < 3)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_GEOMETRY_VERTEX_COUNT",
                Severity = IfcIssueSeverity.Error,
                Message = $"Mesh '{mesh.Name}' has fewer than 3 vertices ({mesh.Vertices.Count}).",
                EntityName = entityName
            });
            return;
        }

        for (int v = 0; v < mesh.Vertices.Count; v++)
        {
            var pt = mesh.Vertices[v];
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y) || !double.IsFinite(pt.Z))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_GEOMETRY_VERTEX_COORDINATES",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"Mesh vertex #{v} has non-finite coordinates: {pt}.",
                    EntityName = entityName
                });
                break;
            }
        }

        if (mesh.Indices.Count == 0 || mesh.Indices.Count % 3 != 0)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_GEOMETRY_INDEX_COUNT",
                Severity = IfcIssueSeverity.Error,
                Message = $"Mesh triangle index count ({mesh.Indices.Count}) is not a multiple of 3.",
                EntityName = entityName
            });
            return;
        }

        int degenerateCount = 0;
        for (int i = 0; i <= mesh.Indices.Count - 3; i += 3)
        {
            int i0 = mesh.Indices[i];
            int i1 = mesh.Indices[i + 1];
            int i2 = mesh.Indices[i + 2];

            if (i0 < 0 || i0 >= mesh.Vertices.Count ||
                i1 < 0 || i1 >= mesh.Vertices.Count ||
                i2 < 0 || i2 >= mesh.Vertices.Count)
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_GEOMETRY_INDEX_OUT_OF_BOUNDS",
                    Severity = IfcIssueSeverity.Error,
                    Message = $"Triangle face ({i0}, {i1}, {i2}) references indices outside vertex array (size {mesh.Vertices.Count}).",
                    EntityName = entityName
                });
                break;
            }

            if (i0 == i1 || i1 == i2 || i0 == i2)
            {
                degenerateCount++;
            }
            else
            {
                var v0 = mesh.Vertices[i0];
                var v1 = mesh.Vertices[i1];
                var v2 = mesh.Vertices[i2];
                var normal = IfcVector3.Cross(v1 - v0, v2 - v0);
                if (normal.Length < 1e-12)
                {
                    degenerateCount++;
                }
            }
        }

        if (degenerateCount > 0)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "IFC_GEOMETRY_DEGENERATE_FACES",
                Severity = IfcIssueSeverity.Warning,
                Message = $"Mesh '{mesh.Name}' contains {degenerateCount} degenerate (zero-area or duplicate-index) triangle faces.",
                EntityName = entityName
            });
        }
    }

    private static void ValidatePropertySets(List<IfcPropertySet> psets, string entityName, List<IfcValidationIssue> issues)
    {
        for (int p = 0; p < psets.Count; p++)
        {
            var pset = psets[p];
            if (string.IsNullOrWhiteSpace(pset.Name))
            {
                issues.Add(new IfcValidationIssue
                {
                    RuleId = "IFC_PSET_NAME_EMPTY",
                    Severity = IfcIssueSeverity.Warning,
                    Message = "Property set has empty or whitespace name.",
                    EntityName = entityName
                });
            }

            var propNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int pr = 0; pr < pset.Properties.Count; pr++)
            {
                var prop = pset.Properties[pr];
                if (string.IsNullOrWhiteSpace(prop.Name))
                {
                    issues.Add(new IfcValidationIssue
                    {
                        RuleId = "IFC_PROPERTY_NAME_EMPTY",
                        Severity = IfcIssueSeverity.Warning,
                        Message = $"Property set '{pset.Name}' contains a property with empty name.",
                        EntityName = entityName
                    });
                }
                else if (!propNames.Add(prop.Name))
                {
                    issues.Add(new IfcValidationIssue
                    {
                        RuleId = "IFC_PROPERTY_NAME_DUPLICATE",
                        Severity = IfcIssueSeverity.Warning,
                        Message = $"Property set '{pset.Name}' contains duplicate property '{prop.Name}'.",
                        EntityName = entityName
                    });
                }
            }
        }
    }

    /// <summary>
    /// Validates raw ISO 10303-21 STEP physical file structure.
    /// </summary>
    public static IfcValidationResult ValidateStep(StepFile step)
    {
        ArgumentNullException.ThrowIfNull(step);

        var issues = new List<IfcValidationIssue>();

        if (string.IsNullOrEmpty(step.Schema))
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "STEP_SCHEMA_MISSING",
                Severity = IfcIssueSeverity.Warning,
                Message = "STEP file header lacks FILE_SCHEMA declaration."
            });
        }

        var projects = step.OfType("IFCPROJECT").ToList();
        if (projects.Count == 0)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "STEP_PROJECT_MISSING",
                Severity = IfcIssueSeverity.Error,
                Message = "Model contains no IFCPROJECT entity."
            });
        }
        else if (projects.Count > 1)
        {
            issues.Add(new IfcValidationIssue
            {
                RuleId = "STEP_PROJECT_MULTIPLE",
                Severity = IfcIssueSeverity.Warning,
                Message = $"Model contains {projects.Count} IFCPROJECT entities. Exactly one is expected."
            });
        }

        return new IfcValidationResult { Issues = issues };
    }
}
