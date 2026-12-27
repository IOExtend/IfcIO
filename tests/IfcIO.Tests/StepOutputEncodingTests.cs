using System.IO.Compression;
using System.Text;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class StepOutputEncodingTests
{
    private const string ElementName = "Стена 東京";

    [Theory]
    [InlineData("file")]
    [InlineData("zip")]
    [InlineData("stream")]
    public void Save_StepBytesStartWithExchangeHeader(string destination)
    {
        var model = CreateModel();
        byte[] bytes = SaveBytes(model, destination);

        Assert.True(bytes.AsSpan().StartsWith("ISO-10303-21;"u8),
            $"Unexpected STEP prefix: {Convert.ToHexString(bytes.AsSpan(0, 16))}");

        using var input = new MemoryStream(bytes);
        var reopened = IfcModel.Open(input);
        Assert.Equal(ElementName, Assert.Single(reopened.AllElements).Name);
    }

    [Fact]
    public void Open_StillAcceptsLegacyUtf8ByteOrderMark()
    {
        byte[] preamble = Encoding.UTF8.GetPreamble();
        using var input = new MemoryStream([.. preamble, .. Encoding.UTF8.GetBytes(CreateModel().ToStepString())]);

        var model = IfcModel.Open(input);

        Assert.Equal(ElementName, Assert.Single(model.AllElements).Name);
    }

    private static IfcModel CreateModel()
    {
        var model = IfcModel.Create("Projet Étage", IfcSchema.Ifc4);
        model.AddExtrudedRectangle(ElementName, 4, 2, 3, ifcType: "IFCWALL");
        return model;
    }

    private static byte[] SaveBytes(IfcModel model, string destination)
    {
        if (destination == "stream")
        {
            using var stream = new MemoryStream();
            model.Save(stream);
            Assert.True(stream.CanWrite);
            return stream.ToArray();
        }

        var folder = Directory.CreateTempSubdirectory("ifcio-step-encoding-");
        try
        {
            string path = Path.Combine(folder.FullName, destination == "zip" ? "model.ifczip" : "model.ifc");
            model.Save(path);
            if (destination == "file") return File.ReadAllBytes(path);

            using var archive = ZipFile.OpenRead(path);
            using var entry = Assert.Single(archive.Entries).Open();
            using var bytes = new MemoryStream();
            entry.CopyTo(bytes);
            return bytes.ToArray();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
