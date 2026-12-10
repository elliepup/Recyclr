using System.IO;
using System.Text;
using Recyclr.Services;
using static Recyclr.Tests.TestData;

namespace Recyclr.Tests;

public class CsvExporterTests
{
    [Theory]
    [InlineData("plain.txt", "plain.txt")]
    [InlineData("a,b.txt", "\"a,b.txt\"")]
    [InlineData("say \"hi\".docx", "\"say \"\"hi\"\".docx\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData("Café 日本語.txt", "Café 日本語.txt")]
    [InlineData("a+b=c.txt", "a+b=c.txt")]
    [InlineData("", "")]
    public void Escapes_fields(string value, string expected)
    {
        Assert.Equal(expected, CsvExporter.Escape(value));
    }

    [Theory]
    [InlineData("=SUM(A1)", "'=SUM(A1)")]
    [InlineData("+1.txt", "'+1.txt")]
    [InlineData("-notes.txt", "'-notes.txt")]
    [InlineData("@home.txt", "'@home.txt")]
    [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")]
    public void Stops_Excel_reading_names_as_formulas(string value, string expected)
    {
        Assert.Equal(expected, CsvExporter.Escape(value));
    }

    [Fact]
    public void Full_url_is_encoded_per_segment()
    {
        var item = Item("Plan #2 100%.docx", "/Shared Documents/R&D Team");
        var url = CsvExporter.Fields("https://contoso.sharepoint.com/sites/finance/", item)[3];
        Assert.Equal("https://contoso.sharepoint.com/sites/finance/Shared%20Documents/R%26D%20Team/Plan%20%232%20100%25.docx", url);
    }

    [Fact]
    public void Folders_have_a_type_and_no_size()
    {
        var fields = CsvExporter.Fields("https://x", Item("Q4", folder: true));
        Assert.Equal("Folder", fields[1]);
        Assert.Equal("", fields[7]);
    }

    [Fact]
    public async Task Writes_a_header_and_one_row_per_item_as_UTF8_with_BOM()
    {
        var path = Path.GetTempFileName();
        try
        {
            await CsvExporter.WriteAsync(path, "https://x", [Item("a.txt"), Item("Café.txt")]);

            var bytes = await File.ReadAllBytesAsync(path);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
            var lines = (await File.ReadAllLinesAsync(path, Encoding.UTF8)).ToList();
            Assert.Equal(3, lines.Count);
            Assert.StartsWith("Name,Type,Original location,Full URL,", lines[0]);
            Assert.Equal(lines[0].Split(',').Length, lines[2].Split(',').Length);
            Assert.StartsWith("Café.txt,TXT,", lines[2]);
        }
        finally { File.Delete(path); }
    }
}
