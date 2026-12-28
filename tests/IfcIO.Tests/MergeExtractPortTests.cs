using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class MergeExtractPortTests
{
    [Fact]
    public void Copies_KeepFixedPortNestingAndOrderOnABodilessHost()
    {
        var model = IfcModel.Create("Fixed ports", IfcSchema.Ifc4);
        var pipe = model.AddExtrudedCircle("Pipe", 25, 1000, ifcType: "IFCPIPESEGMENT");
        pipe.Solid = null;
        IfcModel.AddDistributionPort(pipe, "First", position: new IfcVector3(0, 0, 100));
        IfcModel.AddDistributionPort(pipe, "Second", position: new IfcVector3(0, 0, 200));
        string input = model.ToStepString();
        var step = Read(input);
        var attachments = step.OfType("IFCRELCONNECTSPORTTOELEMENT").ToArray();
        var first = attachments[0];
        var second = attachments[1];
        var host = Assert.Single(step.OfType("IFCPIPESEGMENT"));
        // Ordered nesting is intentionally the reverse of the entity order. The print directives only separate tokens.
        input = Replace(input, first, "IFCRELNESTS",
            $"{string.Join(',', first.Arguments.Take(4))},\\N\\#{host.Id},\\F\\(#{second.GetRef(4)}\\N\\,\\F\\#{first.GetRef(4)})");
        input = input.Replace(Record(second), "", StringComparison.Ordinal);
        var source = Open(input);
        Assert.Equal(["Second", "First"], Assert.Single(source.AllElements).Ports.Select(port => port.Name));

        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", IfcSchema.Ifc4), source]) })
        {
            var saved = copy.ToStepString();
            for (int i = 0; i < 2; i++, saved = Open(saved).ToStepString())
            {
                var written = Read(saved);
                Assert.Empty(written.OfType("IFCRELCONNECTSPORTTOELEMENT"));
                var writtenPipe = Assert.Single(written.OfType("IFCPIPESEGMENT"));
                var nest = Assert.Single(written.OfType("IFCRELNESTS"));
                Assert.Equal(writtenPipe.Id, nest.GetRef(4));
                var ports = nest.GetRefList(5).Select(id => written.Find(id)!).ToArray();
                Assert.Equal(["Second", "First"], ports.Select(port => port.GetString(2)));
                Assert.All(ports, port => Assert.Equal(writtenPipe.GetRef(5), written.Find(port.GetRef(5))!.GetRef(0)));
            }
        }
    }

    [Theory]
    [InlineData("IFCPIPESEGMENT", true)]
    [InlineData("IFCWALL", false)]
    public void Merge_OnlyUpgradesLegacyDynamicPortsWhenTheWrittenClassAllowsThem(string type, bool supported)
    {
        var legacy = IfcModel.Create("Legacy ports", IfcSchema.Ifc2x3);
        var host = legacy.AddExtrudedRectangle("Legacy host", 25, 25, 1000, ifcType: type);
        IfcModel.AddDistributionPort(host, "Outlet", IfcFlowDirection.Source);
        var source = Open(legacy.ToStepString());
        var sameSchema = Read(source.Extract(_ => true).ToStepString());
        Assert.Single(sameSchema.OfType("IFCRELCONNECTSPORTTOELEMENT"));

        foreach (var models in new[] { new[] { IfcModel.Create("IFC4", IfcSchema.Ifc4), source }, new[] { source, IfcModel.Create("IFC4", IfcSchema.Ifc4) } })
        {
            if (!supported)
            {
                var error = Assert.Throws<NotSupportedException>(() => IfcModel.Merge(models));
                Assert.Contains("Legacy host", error.Message, StringComparison.Ordinal);
                Assert.Contains("IFC4", error.Message, StringComparison.Ordinal);
                continue;
            }
            var saved = Read(IfcModel.Merge(models).ToStepString());
            var link = Assert.Single(saved.OfType("IFCRELCONNECTSPORTTOELEMENT"));
            Assert.Equal(Assert.Single(saved.OfType("IFCDISTRIBUTIONPORT")).Id, link.GetRef(4));
            Assert.Equal(Assert.Single(saved.OfType("IFCFLOWSEGMENT")).Id, link.GetRef(5));
        }
    }

    [Fact]
    public void Copies_RefuseAnUnrepresentablePortToPortNest()
    {
        var model = IfcModel.Create("Nested ports", IfcSchema.Ifc4);
        var pipe = model.AddExtrudedCircle("Pipe", 25, 1000, ifcType: "IFCPIPESEGMENT");
        IfcModel.AddDistributionPort(pipe, "Parent");
        IfcModel.AddDistributionPort(pipe, "Nested child");
        string input = model.ToStepString();
        var attachments = Read(input).OfType("IFCRELCONNECTSPORTTOELEMENT").ToArray();
        var child = attachments[1];
        input = Replace(input, child, "IFCRELNESTS", $"{string.Join(',', child.Arguments.Take(4))},#{attachments[0].GetRef(4)},(#{child.GetRef(4)})");
        var source = Open(input);
        Assert.Single(source.AllPorts);
        Assert.Contains("Nested child", Assert.Throws<NotSupportedException>(() => source.Extract(_ => true)).Message, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() => IfcModel.Merge([IfcModel.Create("Other", IfcSchema.Ifc4), source]));
        Assert.Throws<NotSupportedException>(() => source.ToStepString());
    }

    private static IfcModel Open(string text)
    {
        using var reader = new StringReader(text);
        return IfcModel.Open(reader);
    }

    private static StepFile Read(string text)
    {
        using var reader = new StringReader(text);
        return StepReader.Read(reader);
    }

    private static string Record(StepEntity entity) => $"#{entity.Id}={entity.Type}({entity.RawArgs});";

    private static string Replace(string input, StepEntity entity, string type, string args) =>
        input.Replace(Record(entity), $"#{entity.Id}={type}({args});", StringComparison.Ordinal);
}
