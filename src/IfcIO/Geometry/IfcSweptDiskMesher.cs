namespace IfcIO.Geometry;

internal static class IfcSweptDiskMesher
{
    internal const int Sides = 16;
    private static readonly (double Cos, double Sin)[] Circle = Enumerable.Range(0, Sides)
        .Select(i => (Math.Cos(i * Math.Tau / Sides), Math.Sin(i * Math.Tau / Sides))).ToArray();

    /// <summary>
    /// Sweeps a circle along a polyline. Interior joints are mitered. The end rings lie in the plane normal to
    /// the given end tangents (the first and last leg when they are omitted), which matters when the polyline
    /// flattens an arc. A closed path repeats its first point at the end; its seam is welded and the frame twist
    /// that parallel transport accumulates around the loop is spread along it.
    /// </summary>
    internal static IfcMesh? Build(int id, string name, List<IfcVector3> path, double radius, double innerRadius,
        bool closed = false, IfcVector3 startTangent = default, IfcVector3 endTangent = default)
    {
        bool hollow = innerRadius > 0;
        int stride = hollow ? Sides * 2 : Sides;
        int rings = closed ? path.Count - 1 : path.Count;
        if (rings < (closed ? 3 : 2)) return null;
        int legs = closed ? rings : rings - 1;
        var vertices = new List<IfcVector3>(rings * stride + (hollow || closed ? 0 : 2));
        var indices = new List<int>();
        var incoming = closed ? Direction(rings - 1) : Direction(0);
        if (incoming == IfcVector3.Zero) return null;
        var reference = Math.Abs(incoming.Z) < 0.9 ? IfcVector3.UnitZ : IfcVector3.UnitX;
        var x = IfcVector3.Cross(reference, incoming).Normalized();
        var y = IfcVector3.Cross(incoming, x);

        double twist = 0, loopLength = 0;
        if (closed)
        {
            // Transport the first frame once around the loop to see how far it comes back rotated.
            var carried = x;
            var heading = incoming;
            for (int leg = 0; leg < legs; leg++)
            {
                var next = Direction(leg);
                if (next == IfcVector3.Zero || IfcVector3.Dot(heading, next) <= -1 + 1e-9) return null;
                carried = Transport(carried, heading, next);
                heading = next;
                loopLength += LegLength(leg);
            }
            twist = Math.Atan2(IfcVector3.Dot(IfcVector3.Cross(carried, x), incoming), IfcVector3.Dot(carried, x));
        }

        var previousAdvance = new double[Sides];
        var firstAdvance = new double[Sides];
        for (int ring = 0; ring < rings; ring++)
        {
            bool atStart = !closed && ring == 0, atEnd = !closed && ring == rings - 1;
            var outgoing = atEnd ? incoming : Direction(ring);
            if (outgoing == IfcVector3.Zero) return null;
            double dot = IfcVector3.Dot(incoming, outgoing);
            if (dot <= -1 + 1e-9) return null;

            // Project the incoming section along its axis onto the joint's plane: the half-angle plane of a bend,
            // or the plane normal to the end tangent at an open end.
            var plane = incoming + outgoing;
            double denominator = 1 + dot;
            var endNormal = atStart ? startTangent : atEnd ? endTangent : IfcVector3.Zero;
            double alignment = IfcVector3.Dot(endNormal, incoming);
            // The chord of a flattened arc deviates a few degrees from the true tangent; anything further off is noise.
            if (endNormal != IfcVector3.Zero && alignment is > 0.9 and < 1 - 1e-12)
            {
                plane = endNormal;
                denominator = alignment;
            }
            double length = ring == 0 ? 0 : (path[ring] - path[ring - 1]).Length;
            for (int side = 0; side < Sides; side++)
            {
                var section = x * Circle[side].Cos + y * Circle[side].Sin;
                double advance = -IfcVector3.Dot(section, plane) / denominator;
                if (ring > 0 && length + radius * (advance - previousAdvance[side]) <= 0) return null;
                if (ring == 0) firstAdvance[side] = advance;
                // The same joint point lies on both cylinders. Express its advance on the next leg.
                var projected = section + incoming * advance;
                previousAdvance[side] = IfcVector3.Dot(projected, outgoing);
                vertices.Add(path[ring] + projected * radius);
            }
            if (hollow)
            {
                for (int side = 0; side < Sides; side++)
                {
                    var outer = vertices[ring * stride + side];
                    vertices.Add(path[ring] + (outer - path[ring]) * (innerRadius / radius));
                }
            }

            // Transport the frame by the shortest rotation so the ring indexing does not twist at bends.
            x = Transport(x, incoming, outgoing);
            y = IfcVector3.Cross(outgoing, x).Normalized();
            if (closed && twist != 0)
            {
                double turn = twist * LegLength(ring) / loopLength;
                x = (x * Math.Cos(turn) + IfcVector3.Cross(outgoing, x) * Math.Sin(turn)).Normalized();
                y = IfcVector3.Cross(outgoing, x).Normalized();
            }
            incoming = outgoing;
        }

        if (closed)
        {
            // The closing leg joins the last ring to the first one.
            double length = LegLength(rings - 1);
            for (int side = 0; side < Sides; side++)
            {
                if (length + radius * (firstAdvance[side] - previousAdvance[side]) <= 0) return null;
            }
        }

        if (vertices.Exists(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z))) return null;
        for (int ring = 0; ring < legs; ring++)
        {
            int a = ring * stride, b = (ring + 1) % rings * stride;
            for (int side = 0; side < Sides; side++)
            {
                int next = (side + 1) % Sides;
                Quad(a + side, a + next, b + next, b + side);
                if (hollow) Quad(a + next + Sides, a + side + Sides, b + side + Sides, b + next + Sides);
            }
        }

        if (!closed)
        {
            int last = (rings - 1) * stride;
            if (hollow)
            {
                for (int side = 0; side < Sides; side++)
                {
                    int next = (side + 1) % Sides;
                    Quad(next, side, side + Sides, next + Sides);
                    Quad(last + side, last + next, last + next + Sides, last + side + Sides);
                }
            }
            else
            {
                int startCenter = vertices.Count;
                vertices.Add(path[0]);
                int endCenter = vertices.Count;
                vertices.Add(path[rings - 1]);
                for (int side = 0; side < Sides; side++)
                {
                    int next = (side + 1) % Sides;
                    Triangle(startCenter, next, side);
                    Triangle(endCenter, last + side, last + next);
                }
            }
        }
        return IfcMesh.Create(id, name, vertices, indices);

        IfcVector3 Point(int ring) => path[ring % rings];
        IfcVector3 Direction(int leg) => (Point(leg + 1) - Point(leg)).Normalized();
        double LegLength(int leg) => (Point(leg + 1) - Point(leg)).Length;
        void Triangle(int a, int b, int c)
        {
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }
        void Quad(int a, int b, int c, int d)
        {
            Triangle(a, b, c);
            Triangle(a, c, d);
        }
    }

    // Rotates a vector normal to the incoming direction onto the outgoing one by the shortest rotation.
    private static IfcVector3 Transport(IfcVector3 x, IfcVector3 incoming, IfcVector3 outgoing)
    {
        var turn = IfcVector3.Cross(incoming, outgoing);
        var delta = IfcVector3.Cross(turn, x);
        x += delta + IfcVector3.Cross(turn, delta) * (1 / (1 + IfcVector3.Dot(incoming, outgoing)));
        return x.Normalized();
    }
}
