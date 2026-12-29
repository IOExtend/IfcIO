using IfcIO.Core;
using IfcIO.Diff;
using IfcIO.Exporters;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class PropertyDisplayBudgetTests
{
    private const string Omitted = "... (display limit reached)";

    [Fact]
    public void ToString_SharedGraphExpansionIsBounded()
    {
        var root = SharedDiamond(14);

        string text = root.ToString();

        Assert.EndsWith(Omitted, text, StringComparison.Ordinal);
        Assert.True(text.Length < 2_000_000, $"Text length was {text.Length}.");
        Assert.InRange(Count(text, "Leaf"), 1, 10_000);
    }

    [Fact]
    public void ToString_DeepChainStopsAtTheDisplayDepth()
    {
        IfcProperty node = IfcPropertySingleValue.FromText("Leaf", "value");
        for (int i = 0; i < 40; i++)
        {
            node = new IfcComplexProperty { Name = $"Level{i}", UsageName = "Group", Properties = { node } };
        }

        string text = ((IfcComplexProperty)node).ToString();

        Assert.EndsWith(Omitted, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Leaf:", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DiffAndHtmlViewer_ShowTheDisplayLimitInThePropertyText()
    {
        var revision = IfcModel.Create("Display", IfcSchema.Ifc4);
        var element = revision.AddExtrudedRectangle("Proxy", 8, 4, 2, ifcType: "IFCBUILDINGELEMENTPROXY");
        element.GlobalId = IfcGuid.NewGuid();
        var set = element.GetOrCreatePropertySet("Pset_Display");
        var shallow = SharedDiamond(1);
        set.Properties.Add(shallow);
        using var input = new StringReader(revision.ToStepString());
        var baseline = IfcModel.Open(input);
        var deep = SharedDiamond(14);
        set.Properties[0] = deep;

        var change = Assert.Single(Assert.Single(IfcDiffEngine.Compare(baseline, revision).Modified).PropertyChanges);
        Assert.Equal(shallow.ToString(), change.OldValue);
        Assert.EndsWith(Omitted, change.NewValue, StringComparison.Ordinal);

        using var html = new StringWriter();
        IfcHtmlViewerExporter.Write(html, revision, new IfcHtmlViewerOptions());
        Assert.Contains(Omitted, html.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(14)]
    public void Diff_DetectsAChangedLeafAfterSharedBranches(int depth)
    {
        var authored = IfcModel.Create("Display", IfcSchema.Ifc4);
        var element = authored.AddExtrudedRectangle("Proxy", 8, 4, 2, ifcType: "IFCBUILDINGELEMENTPROXY");
        element.GlobalId = IfcGuid.NewGuid();
        var root = SharedDiamond(depth);
        var tail = IfcPropertySingleValue.FromText("Tail", "before");
        root.Properties.Add(tail);
        element.GetOrCreatePropertySet("Pset_Display").Properties.Add(root);
        using var input = new StringReader(authored.ToStepString());
        var baseline = IfcModel.Open(input);
        using var unchangedInput = new StringReader(authored.ToStepString());
        var unchanged = IfcModel.Open(unchangedInput);
        var same = Assert.IsType<IfcComplexProperty>(Assert.Single(Assert.Single(unchanged.AllElements.Single().PropertySets).Properties));
        var first = Assert.IsType<IfcComplexProperty>(same.Properties[0]);
        var second = Assert.IsType<IfcComplexProperty>(same.Properties[1]);
        Assert.Same(first.Properties[0], second.Properties[0]);
        Assert.Single(IfcDiffEngine.Compare(baseline, unchanged).Unchanged);

        tail.Value = "after";
        using var revisedInput = new StringReader(authored.ToStepString());
        var revision = IfcModel.Open(revisedInput);
        var change = Assert.Single(Assert.Single(IfcDiffEngine.Compare(baseline, revision).Modified).PropertyChanges);
        Assert.Equal("Modified", change.ChangeType);
        if (depth == 14)
        {
            Assert.EndsWith(Omitted, change.OldValue, StringComparison.Ordinal);
            Assert.Equal(change.OldValue, change.NewValue);
        }
        else
        {
            Assert.Contains("Tail: before", change.OldValue, StringComparison.Ordinal);
            Assert.Contains("Tail: after", change.NewValue, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Diff_ReportsIncompleteWhenDistinctPropertyWorkExceedsTheLimit()
    {
        var baseline = CreateWideModel();
        var revision = CreateWideModel();
        var report = IfcDiffEngine.Compare(baseline, revision);

        Assert.Empty(report.Unchanged);
        var change = Assert.Single(Assert.Single(report.Modified).PropertyChanges);
        Assert.Equal("Incomplete", change.ChangeType);

        static IfcModel CreateWideModel()
        {
            var model = IfcModel.Create("Display", IfcSchema.Ifc4);
            var element = model.AddExtrudedRectangle("Proxy", 8, 4, 2, ifcType: "IFCBUILDINGELEMENTPROXY");
            element.GlobalId = "1111111111111111111111";
            var root = new IfcComplexProperty { Name = "Group", UsageName = "Group" };
            for (int i = 0; i < 100_001; i++) root.Properties.Add(IfcPropertySingleValue.FromText($"Leaf{i}", "value"));
            element.GetOrCreatePropertySet("Pset_Display").Properties.Add(root);
            return model;
        }
    }

    private static IfcComplexProperty SharedDiamond(int depth)
    {
        IfcProperty left = IfcPropertySingleValue.FromText("LeafL", "value");
        IfcProperty right = IfcPropertySingleValue.FromText("LeafR", "value");
        for (int i = 0; i < depth; i++)
        {
            (left, right) = (
                new IfcComplexProperty { Name = $"Left{i}", UsageName = "Group", Properties = { left, right } },
                new IfcComplexProperty { Name = $"Right{i}", UsageName = "Group", Properties = { left, right } });
        }
        return new IfcComplexProperty { Name = "Group", UsageName = "Group", Properties = { left, right } };
    }

    private static int Count(string text, string value)
    {
        int count = 0;
        for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0;
            index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }
}
