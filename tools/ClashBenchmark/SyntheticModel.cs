using IfcIO;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;

namespace ClashBenchmark;

/// <summary>
/// Generates a deterministic multi-storey building complex with the size distribution of a federated BIM model:
/// slabs of 12 m next to hangers of 2 cm, columns, beams and walls on a 6 m grid, and a MEP layer (ducts, pipes,
/// fittings, sprinklers, trays, equipment) routed through the ceiling zone. The MEP layer crosses beams and
/// partition walls on purpose, and doors and windows sit inside their hosts without openings, so a model has the
/// clash density and spatial clustering of an unfiltered coordination run. The result is a function of the element
/// count, the seed and the round-member tessellation only.
/// </summary>
internal static class SyntheticModel
{
    internal sealed record Result(IfcModel Primary, IfcModel? Mep, int Buildings, int Elements, long Triangles);

    /// <summary>
    /// Builds a model with exactly <paramref name="elements"/> elements. With <paramref name="separateMep"/> the MEP layer
    /// goes into its own model (for two-model clash detection); otherwise everything is in one model.
    /// </summary>
    public static Result Generate(int elements, int seed, bool separateMep, int segments)
    {
        var primary = IfcModel.Create(separateMep ? "Synthetic structure and architecture" : "Synthetic building complex", IfcSchema.Ifc4);
        var mep = separateMep ? IfcModel.Create("Synthetic MEP", IfcSchema.Ifc4) : null;
        var builder = new Builder(primary, mep, elements, seed, segments);
        builder.Run();
        return new Result(primary, mep, builder.Buildings, builder.Count, builder.Triangles);
    }

    private sealed class Builder
    {
        // Layout (metres): a building is 6 x 4 bays of 6 m, 12 storeys of 3.6 m with 0.25 m slabs.
        private const int BaysX = 6;
        private const int BaysY = 4;
        private const double Bay = 6.0;
        private const double StoreyHeight = 3.6;
        private const double SlabThickness = 0.25;
        private const int StoreysPerBuilding = 12;
        private const int BuildingsPerRow = 10;
        private const double BuildingPitch = 70.0;

        private readonly IfcModel _primary;
        private readonly IfcModel? _mep;
        private readonly int _target;
        private readonly int _segments;
        private readonly Random _rng;
        private readonly int[] _nextId = [1, 1];

        private Frame _frame;
        private double _corridorY;
        private IfcBuildingStorey? _primaryStorey;
        private IfcBuildingStorey? _mepStorey;
        private double _z0;

        public Builder(IfcModel primary, IfcModel? mep, int target, int seed, int segments)
        {
            _primary = primary;
            _mep = mep;
            _target = target;
            _segments = segments;
            _rng = new Random(seed);
        }

        public int Count { get; private set; }
        public int Buildings { get; private set; }
        public long Triangles { get; private set; }

        private bool Full => Count >= _target;

        public void Run()
        {
            while (!Full)
            {
                StartBuilding(Buildings++);
                for (int level = 0; level < StoreysPerBuilding && !Full; level++)
                {
                    GenerateStorey(level);
                }
            }
        }

        private double Next(double min, double max) => min + _rng.NextDouble() * (max - min);

        // The clearance between elements that nominally touch: half of them are closer than the 1 mm default
        // tolerance (a broad-phase candidate without a clash), the others are not.
        private double Gap() => _rng.Next(2) == 0 ? 0.0005 : 0.004;

        private void StartBuilding(int index)
        {
            // About a third of the buildings are turned by an arbitrary angle, so their long members have bloated boxes.
            double angle = _rng.Next(3) == 0 ? 0.0 : Next(0, Math.PI / 2);
            _frame = new Frame(Math.Cos(angle), Math.Sin(angle), index % BuildingsPerRow * BuildingPitch, index / BuildingsPerRow * BuildingPitch);
            _corridorY = 15.0 + Next(-1.0, 1.0);
        }

        private void GenerateStorey(int level)
        {
            _z0 = level * StoreyHeight;
            string name = $"Building {Buildings} Level {level + 1}";
            _primaryStorey = _primary.AddStorey(name, _z0);
            _mepStorey = _mep is null ? _primaryStorey : _mep.AddStorey(name, _z0);

            GenerateStructure();
            GenerateWalls();
            GenerateStairs();
            GenerateMep();
            if (level == 0) GenerateTerrain();
        }

        // The site: a ground mesh of about 6,000 triangles under and around the building. It cuts the ground-floor
        // slabs, columns and walls, as an unfiltered site model does.
        private void GenerateTerrain()
        {
            if (Full) return;
            const double cell = 1.0;
            var (vertices, indices) = Meshes.HeightField(-12.0, -12.0, 60, 48, cell, (x, y) => -0.15 + 0.3 * Math.Sin(x * 0.35) * Math.Cos(y * 0.3));
            Emit(false, "IFCSITE", vertices, indices);
        }

        // A solid flight of stairs in the corner of the building: 18 steps, 216 triangles.
        private void GenerateStairs()
        {
            if (Full) return;
            var (vertices, indices) = Meshes.Steps(V(0.6, 0.6 + Next(0.0, 0.2), _z0 + Gap()), 1.2, 18, 0.28, 0.19);
            Emit(false, "IFCSTAIR", vertices, indices);
        }

        // ---- structure and architecture ------------------------------------------------------------

        private void GenerateStructure()
        {
            double z0 = _z0;
            double top = z0 + StoreyHeight - SlabThickness; // underside of the slab above
            double beamBottom = top - 0.5;

            // Floor slabs: six 12 m x 12 m panels with a small gap, below this level's floor.
            for (int ix = 0; ix < 3; ix++)
            {
                for (int iy = 0; iy < 2; iy++)
                {
                    AddBox(false, "IFCSLAB", V(ix * 12 + 0.005, iy * 12 + 0.005, z0 - SlabThickness), V((ix + 1) * 12 - 0.005, (iy + 1) * 12 - 0.005, z0));
                }
            }

            // Columns on every grid node, from the floor to the underside of the next slab. Half are round.
            for (int ix = 0; ix <= BaysX; ix++)
            {
                for (int iy = 0; iy <= BaysY; iy++)
                {
                    double x = ix * Bay, y = iy * Bay;
                    if (_rng.Next(2) == 0)
                    {
                        AddCylinder(false, "IFCCOLUMN", V(x, y, z0 + Gap()), V(x, y, top - Gap()), 0.2, _segments);
                    }
                    else
                    {
                        AddBox(false, "IFCCOLUMN", V(x - 0.2, y - 0.2, z0 + Gap()), V(x + 0.2, y + 0.2, top - Gap()));
                    }
                }
            }

            // Beams under the slab on every grid line. Most run between column faces; 1 in 5 is modelled
            // grid to grid and so overlaps its columns.
            for (int iy = 0; iy <= BaysY; iy++)
            {
                for (int ix = 0; ix < BaysX; ix++)
                {
                    double inset = _rng.Next(5) == 0 ? 0.0 : 0.2 + Gap();
                    AddBox(false, "IFCBEAM", V(ix * Bay + inset, iy * Bay - 0.15, beamBottom), V((ix + 1) * Bay - inset, iy * Bay + 0.15, top - Gap()));
                }
            }
            for (int ix = 0; ix <= BaysX; ix++)
            {
                for (int iy = 0; iy < BaysY; iy++)
                {
                    double inset = _rng.Next(5) == 0 ? 0.0 : 0.2 + Gap();
                    AddBox(false, "IFCBEAM", V(ix * Bay - 0.15, iy * Bay + inset, beamBottom), V(ix * Bay + 0.15, (iy + 1) * Bay - inset, top - Gap()));
                }
            }
        }

        private void GenerateWalls()
        {
            double z0 = _z0;
            double top = z0 + StoreyHeight - SlabThickness;
            double edgeTop = top - 0.5; // exterior walls stop under the edge beams
            double width = BaysX * Bay, depth = BaysY * Bay;

            // Exterior walls between the column faces, with windows.
            for (int ix = 0; ix < BaysX; ix++)
            {
                foreach (double y in new[] { 0.0, depth })
                {
                    double x0 = ix * Bay + 0.2 + Gap(), x1 = (ix + 1) * Bay - 0.2 - Gap();
                    AddBox(false, "IFCWALL", V(x0, y - 0.15, z0 + Gap()), V(x1, y + 0.15, edgeTop - Gap()));
                    if (_rng.Next(5) != 0)
                    {
                        double cx = Next(x0 + 1.0, x1 - 1.0);
                        AddBox(false, "IFCWINDOW", V(cx - 0.75, y - 0.2, z0 + 0.9), V(cx + 0.75, y + 0.2, z0 + 2.1));
                    }
                }
            }
            for (int iy = 0; iy < BaysY; iy++)
            {
                foreach (double x in new[] { 0.0, width })
                {
                    double y0 = iy * Bay + 0.2 + Gap(), y1 = (iy + 1) * Bay - 0.2 - Gap();
                    AddBox(false, "IFCWALL", V(x - 0.15, y0, z0 + Gap()), V(x + 0.15, y1, edgeTop - Gap()));
                    if (_rng.Next(5) != 0)
                    {
                        double cy = Next(y0 + 1.0, y1 - 1.0);
                        AddBox(false, "IFCWINDOW", V(x - 0.2, cy - 0.75, z0 + 0.9), V(x + 0.2, cy + 0.75, z0 + 2.1));
                    }
                }
            }

            // Partition walls inside the bays, some running up into the slab above, most with a door.
            for (int ix = 0; ix < BaysX; ix++)
            {
                for (int iy = 0; iy < BaysY; iy++)
                {
                    if (_rng.NextDouble() < 0.7)
                    {
                        double x = ix * Bay + Next(1.5, 4.5);
                        double y0 = iy * Bay + Next(0.2, 0.7), y1 = (iy + 1) * Bay - Next(0.2, 0.7);
                        AddBox(false, "IFCWALL", V(x - 0.075, y0, z0 + Gap()), V(x + 0.075, y1, WallTop(top)));
                        if (_rng.NextDouble() < 0.6)
                        {
                            double cy = Next(y0 + 0.6, y1 - 0.6);
                            AddBox(false, "IFCDOOR", V(x - 0.125, cy - 0.45, z0 + Gap()), V(x + 0.125, cy + 0.45, z0 + 2.1));
                        }
                    }
                    if (_rng.NextDouble() < 0.5)
                    {
                        double y = iy * Bay + Next(1.5, 4.5);
                        double x0 = ix * Bay + Next(0.2, 0.7), x1 = (ix + 1) * Bay - Next(0.2, 0.7);
                        AddBox(false, "IFCWALL", V(x0, y - 0.075, z0 + Gap()), V(x1, y + 0.075, WallTop(top)));
                        if (_rng.NextDouble() < 0.6)
                        {
                            double cx = Next(x0 + 0.6, x1 - 0.6);
                            AddBox(false, "IFCDOOR", V(cx - 0.45, y - 0.125, z0 + Gap()), V(cx + 0.45, y + 0.125, z0 + 2.1));
                        }
                    }
                }
            }
        }

        // A third of the partitions are modelled up into the slab above.
        private double WallTop(double top) => _rng.Next(3) == 0 ? top + Next(0.01, 0.08) : top - Gap();

        // ---- MEP -----------------------------------------------------------------------------------

        private void GenerateMep()
        {
            double z0 = _z0;
            double top = z0 + StoreyHeight - SlabThickness;
            double yc = _corridorY;
            double width = BaysX * Bay, depth = BaysY * Bay;

            // Main duct along the corridor, with a transition at every joint.
            for (int ix = 0; ix < BaysX; ix++)
            {
                double zb = z0 + 2.45 + Next(-0.15, 0.15);
                AddBox(true, "IFCFLOWSEGMENT", V(ix * Bay + 0.15 + Gap(), yc - 0.3, zb), V((ix + 1) * Bay - 0.15 - Gap(), yc + 0.3, zb + 0.35));
            }
            for (int ix = 0; ix <= BaysX; ix++)
            {
                double zb = z0 + 2.45 + Next(-0.15, 0.15);
                AddBox(true, "IFCFLOWFITTING", V(ix * Bay - 0.15, yc - 0.35, zb - 0.025), V(ix * Bay + 0.15, yc + 0.35, zb + 0.375));
            }

            // Branch ducts, one per bay column on each side of the corridor, in segments of 4 m at most, and a diffuser per bay.
            for (int ix = 0; ix < BaysX; ix++)
            {
                double x = ix * Bay + 3.0;
                BranchDuct(x, yc + 0.3, depth - 1.0, z0);
                BranchDuct(x, yc - 0.3, 1.0, z0);
                for (int iy = 0; iy < BaysY; iy++)
                {
                    AddBox(true, "IFCFLOWTERMINAL", V(x - 0.3, iy * Bay + 2.7, z0 + 2.5), V(x + 0.3, iy * Bay + 3.3, z0 + 2.65));
                }
            }

            // Two pipe runs along the corridor with an elbow at each joint, and branch pipes with a tee each.
            double[] runY = [yc - 0.9, yc + 0.9];
            double[] runZ = [z0 + 2.2, z0 + 2.3];
            for (int run = 0; run < 2; run++)
            {
                for (int ix = 0; ix < BaysX; ix++)
                {
                    AddCylinder(true, "IFCFLOWSEGMENT", V(ix * Bay + 0.1, runY[run], runZ[run]), V((ix + 1) * Bay - 0.1, runY[run], runZ[run]), Next(0.04, 0.08), _segments);
                }
                for (int ix = 0; ix <= BaysX; ix++)
                {
                    AddCylinder(true, "IFCFLOWFITTING", V(ix * Bay, runY[run] - 0.1, runZ[run]), V(ix * Bay, runY[run] + 0.1, runZ[run]), 0.07, _segments);
                }
            }
            for (int ix = 0; ix < BaysX; ix++)
            {
                double x = ix * Bay + 1.0;
                for (int side = 0; side < 2; side++)
                {
                    double y = side == 0 ? runY[1] : runY[0];
                    double end = side == 0 ? depth - 1.0 : 1.0;
                    AddBox(true, "IFCFLOWFITTING", V(x - 0.1, y - 0.1, runZ[1] - 0.1), V(x + 0.1, y + 0.1, runZ[1] + 0.1));
                    double step = (end - y) / 3.0;
                    for (int k = 0; k < 3; k++)
                    {
                        AddCylinder(true, "IFCFLOWSEGMENT", V(x, y + k * step + Math.Sign(step) * (0.1 + Gap()), runZ[1]), V(x, y + (k + 1) * step, runZ[1]), 0.025, _segments);
                    }
                }
            }

            // Cable trays along the corridor.
            for (int ix = 0; ix < BaysX; ix++)
            {
                AddBox(true, "IFCCABLECARRIERSEGMENT", V(ix * Bay + 0.1, yc + 1.5, z0 + 2.9), V((ix + 1) * Bay - 0.1, yc + 1.8, z0 + 2.96));
            }

            // Sprinkler heads, two per bay.
            for (int ix = 0; ix < BaysX; ix++)
            {
                for (int iy = 0; iy < BaysY; iy++)
                {
                    for (int k = 0; k < 2; k++)
                    {
                        AddSphere(true, "IFCFLOWTERMINAL", V(ix * Bay + 1.5 + 3.0 * k, iy * Bay + Next(1.0, 5.0), top - 0.1), 0.04, 8, 6);
                    }
                }
            }

            // Hangers: rods from the services up to the slab, scattered along the corridor and the branches.
            for (int k = 0; k < 120; k++)
            {
                double x = Next(0.5, width - 0.5);
                bool alongBranch = _rng.Next(3) == 0;
                double y = alongBranch ? Next(1.0, depth - 1.0) : yc + Next(-1.0, 1.0);
                if (alongBranch) x = _rng.Next(BaysX) * Bay + 3.0 + Next(-0.3, 0.3);
                double zb = z0 + 3.0;
                if (_rng.Next(2) == 0)
                {
                    AddCylinder(true, "IFCDISCRETEACCESSORY", V(x, y, zb), V(x, y, top + (_rng.Next(10) == 0 ? 0.02 : -Gap())), 0.01, 6);
                }
                else
                {
                    AddBox(true, "IFCDISCRETEACCESSORY", V(x - 0.02, y - 0.02, zb), V(x + 0.02, y + 0.02, top - Gap()));
                }
            }

            // Two pieces of equipment with a tessellated body; one in four is a heavy unit (about 4,000 triangles).
            for (int k = 0; k < 2; k++)
            {
                bool heavy = _rng.Next(4) == 0;
                AddSphere(true, "IFCFLOWMOVINGDEVICE", V(Next(2.0, width - 2.0), Next(2.0, depth - 2.0), z0 + Next(0.6, 1.4)), 0.5,
                    heavy ? 64 : Math.Max(_segments * 3 / 2, 8), heavy ? 32 : Math.Max(_segments * 3 / 4, 6));
            }
        }

        private void BranchDuct(double x, double yStart, double yEnd, double z0)
        {
            double length = Math.Abs(yEnd - yStart);
            int pieces = Math.Max(1, (int)Math.Ceiling(length / 4.0));
            double step = (yEnd - yStart) / pieces;
            for (int k = 0; k < pieces; k++)
            {
                double a = yStart + k * step, b = a + step;
                double zb = z0 + 2.5 + Next(-0.1, 0.2);
                AddBox(true, "IFCFLOWSEGMENT", V(x - 0.2, Math.Min(a, b) + 0.02, zb), V(x + 0.2, Math.Max(a, b) - 0.02, zb + 0.3));
            }
        }

        // ---- element emission ----------------------------------------------------------------------

        private static IfcVector3 V(double x, double y, double z) => new(x, y, z);

        private void AddBox(bool isMep, string type, IfcVector3 min, IfcVector3 max)
        {
            if (Full) return;
            var (vertices, indices) = Meshes.Box(min, max);
            Emit(isMep, type, vertices, indices);
        }

        private void AddCylinder(bool isMep, string type, IfcVector3 from, IfcVector3 to, double radius, int sides)
        {
            if (Full) return;
            var (vertices, indices) = Meshes.Cylinder(from, to, radius, sides);
            Emit(isMep, type, vertices, indices);
        }

        private void AddSphere(bool isMep, string type, IfcVector3 center, double radius, int sides, int rings)
        {
            if (Full) return;
            var (vertices, indices) = Meshes.Sphere(center, radius, sides, rings);
            Emit(isMep, type, vertices, indices);
        }

        private void Emit(bool isMep, string type, IfcVector3[] local, int[] indices)
        {
            var model = isMep ? (_mep ?? _primary) : _primary;
            var storey = isMep ? _mepStorey! : _primaryStorey!;

            var world = new IfcVector3[local.Length];
            for (int i = 0; i < local.Length; i++) world[i] = _frame.Apply(local[i]);

            // One id counter per model (a shared model uses the first one).
            ref int next = ref _nextId[ReferenceEquals(model, _primary) ? 0 : 1];
            int id = next++;
            string name = $"{type[3..]} {id}";
            var element = new IfcElement
            {
                Id = id,
                Name = name,
                IfcType = type,
                Mesh = IfcMesh.Create(id, name, world, indices),
            };
            model.AddElement(element, storey);

            Count++;
            Triangles += indices.Length / 3;
        }
    }

    /// <summary>Rotation about Z plus a translation: places a building in the site.</summary>
    private readonly record struct Frame(double Cos, double Sin, double X, double Y)
    {
        public IfcVector3 Apply(IfcVector3 p) => new(X + p.X * Cos - p.Y * Sin, Y + p.X * Sin + p.Y * Cos, p.Z);
    }

    internal static class Meshes
    {
        public static (IfcVector3[] Vertices, int[] Indices) Box(IfcVector3 min, IfcVector3 max)
        {
            IfcVector3[] v =
            [
                new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
                new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z),
            ];
            int[] indices =
            [
                0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
                0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2,
                0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5,
            ];
            return (v, indices);
        }

        /// <summary>A heightfield of <c>cellsX * cellsY</c> square cells with the height given by <paramref name="height"/>.</summary>
        public static (IfcVector3[] Vertices, int[] Indices) HeightField(double x0, double y0, int cellsX, int cellsY, double cell, Func<double, double, double> height)
        {
            int stride = cellsX + 1;
            var vertices = new IfcVector3[stride * (cellsY + 1)];
            for (int j = 0; j <= cellsY; j++)
            {
                for (int i = 0; i <= cellsX; i++)
                {
                    double x = x0 + i * cell, y = y0 + j * cell;
                    vertices[j * stride + i] = new IfcVector3(x, y, height(x, y));
                }
            }

            var indices = new int[cellsX * cellsY * 6];
            int n = 0;
            for (int j = 0; j < cellsY; j++)
            {
                for (int i = 0; i < cellsX; i++)
                {
                    int a = j * stride + i, b = a + 1, c = a + stride, d = c + 1;
                    indices[n++] = a; indices[n++] = b; indices[n++] = d;
                    indices[n++] = a; indices[n++] = d; indices[n++] = c;
                }
            }
            return (vertices, indices);
        }

        /// <summary>Solid steps rising along +X, merged into one mesh of <c>12 * count</c> triangles.</summary>
        public static (IfcVector3[] Vertices, int[] Indices) Steps(IfcVector3 origin, double width, int count, double tread, double riser)
        {
            var vertices = new List<IfcVector3>(8 * count);
            var indices = new List<int>(36 * count);
            for (int k = 0; k < count; k++)
            {
                var (v, idx) = Box(
                    new IfcVector3(origin.X + k * tread, origin.Y, origin.Z),
                    new IfcVector3(origin.X + (k + 1) * tread, origin.Y + width, origin.Z + (k + 1) * riser));
                int offset = vertices.Count;
                vertices.AddRange(v);
                foreach (int i in idx) indices.Add(offset + i);
            }
            return ([.. vertices], [.. indices]);
        }

        /// <summary>A closed prism with <c>4 * sides</c> triangles around the axis from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public static (IfcVector3[] Vertices, int[] Indices) Cylinder(IfcVector3 from, IfcVector3 to, double radius, int sides)
        {
            var axis = (to - from).Normalized();
            var helper = Math.Abs(axis.Z) < 0.9 ? IfcVector3.UnitZ : IfcVector3.UnitX;
            var u = IfcVector3.Cross(axis, helper).Normalized();
            var w = IfcVector3.Cross(axis, u);

            var vertices = new IfcVector3[2 * sides + 2];
            for (int k = 0; k < sides; k++)
            {
                double angle = 2.0 * Math.PI * k / sides;
                var offset = u * (radius * Math.Cos(angle)) + w * (radius * Math.Sin(angle));
                vertices[k] = from + offset;
                vertices[sides + k] = to + offset;
            }
            vertices[2 * sides] = from;
            vertices[2 * sides + 1] = to;

            var indices = new int[12 * sides];
            int n = 0;
            for (int k = 0; k < sides; k++)
            {
                int k1 = (k + 1) % sides;
                indices[n++] = k; indices[n++] = k1; indices[n++] = sides + k1;
                indices[n++] = k; indices[n++] = sides + k1; indices[n++] = sides + k;
                indices[n++] = 2 * sides; indices[n++] = k1; indices[n++] = k;
                indices[n++] = 2 * sides + 1; indices[n++] = sides + k; indices[n++] = sides + k1;
            }
            return (vertices, indices);
        }

        /// <summary>A UV sphere with <c>2 * sides * (rings - 1)</c> triangles.</summary>
        public static (IfcVector3[] Vertices, int[] Indices) Sphere(IfcVector3 center, double radius, int sides, int rings)
        {
            var vertices = new IfcVector3[sides * (rings - 1) + 2];
            vertices[0] = center + new IfcVector3(0, 0, radius);
            for (int r = 1; r < rings; r++)
            {
                double polar = Math.PI * r / rings;
                for (int k = 0; k < sides; k++)
                {
                    double azimuth = 2.0 * Math.PI * k / sides;
                    vertices[1 + (r - 1) * sides + k] = center + new IfcVector3(
                        radius * Math.Sin(polar) * Math.Cos(azimuth),
                        radius * Math.Sin(polar) * Math.Sin(azimuth),
                        radius * Math.Cos(polar));
                }
            }
            int bottom = vertices.Length - 1;
            vertices[bottom] = center - new IfcVector3(0, 0, radius);

            var indices = new List<int>(6 * sides * (rings - 1));
            for (int k = 0; k < sides; k++)
            {
                int k1 = (k + 1) % sides;
                indices.AddRange([0, 1 + k, 1 + k1]);
                int last = 1 + (rings - 2) * sides;
                indices.AddRange([bottom, last + k1, last + k]);
            }
            for (int r = 1; r < rings - 1; r++)
            {
                int a = 1 + (r - 1) * sides, b = a + sides;
                for (int k = 0; k < sides; k++)
                {
                    int k1 = (k + 1) % sides;
                    indices.AddRange([a + k, b + k, b + k1, a + k, b + k1, a + k1]);
                }
            }
            return (vertices, [.. indices]);
        }
    }
}
