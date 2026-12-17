using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Tests;

public class SqlFormatterTests
{
    [Fact]
    public void Lays_out_a_query()
    {
        var result = SqlFormatter.Format("select b.Id, b.Title from Books b inner join Authors a on a.Id = b.AuthorId and a.Active = 1 where b.Price between 10 and 20 and b.Year > 2000 order by b.Title");
        Assert.Equal(
            """
            SELECT
                b.Id,
                b.Title
            FROM Books b
            INNER JOIN Authors a
                ON a.Id = b.AuthorId
                AND a.Active = 1
            WHERE b.Price BETWEEN 10 AND 20
                AND b.Year > 2000
            ORDER BY b.Title

            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            result.Text);
    }

    [Fact]
    public void Indents_subqueries_and_keeps_functions_together()
    {
        var text = SqlFormatter.Format("SELECT COUNT(*) FROM [Books] WHERE AuthorId IN (SELECT Id FROM Authors WHERE Name LIKE N'A%')").Text;
        Assert.Contains("SELECT COUNT(*)", text, StringComparison.Ordinal);
        Assert.Contains("WHERE AuthorId IN (\n    SELECT Id\n    FROM Authors\n    WHERE Name LIKE N'A%'\n)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Puts_ef_core_parameters_into_the_query()
    {
        const string log = """
            Executed DbCommand (3ms) [Parameters=[@__title_0='O''Brien' (Size = 200), @__p_1='10', @__active_2='True' (DbType = Boolean), @__since_3=NULL (DbType = DateTime2)], CommandType='Text', CommandTimeout='30']
            SELECT TOP(@__p_1) [b].[Id] FROM [Books] AS [b] WHERE [b].[Title] = @__title_0 AND [b].[Active] = @__active_2 AND @__since_3 IS NULL
            """;
        var result = SqlFormatter.Format(log);
        Assert.Contains("TOP(10)", result.Text, StringComparison.Ordinal);
        Assert.Contains("[b].[Title] = N'O''Brien'", result.Text, StringComparison.Ordinal);
        Assert.Contains("[b].[Active] = 1", result.Text, StringComparison.Ordinal);
        Assert.Contains("AND NULL IS NULL", result.Text, StringComparison.Ordinal);
        Assert.Contains(result.Notes, n => n.Contains("EF Core", StringComparison.Ordinal));

        var declared = SqlFormatter.Format(log, new SqlFormatOptions(InlineParameters: false)).Text;
        Assert.StartsWith("DECLARE @__title_0 nvarchar(200) = N'O''Brien';", declared, StringComparison.Ordinal);
        Assert.Contains("DECLARE @__p_1 int = 10;", declared, StringComparison.Ordinal);
    }

    [Fact]
    public void Says_when_ef_core_hides_the_values()
    {
        var result = SqlFormatter.Format("Executed DbCommand (1ms) [Parameters=[@__p_0='?' (DbType = Int32)], CommandType='Text', CommandTimeout='30']\nSELECT @__p_0");
        Assert.Contains(result.Notes, n => n.Contains("EnableSensitiveDataLogging", StringComparison.Ordinal));
        Assert.Contains("@__p_0", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Unwraps_sp_executesql()
    {
        var result = SqlFormatter.Format("exec sp_executesql N'SELECT * FROM Books WHERE Title = @p0 AND Id > @p1',N'@p0 nvarchar(4000),@p1 int',@p0=N'It''s',@p1=5");
        Assert.Contains("WHERE Title = N'It''s'", result.Text, StringComparison.Ordinal);
        Assert.Contains("AND Id > 5", result.Text, StringComparison.Ordinal);
    }
}

public class XmlToolsTests
{
    private const string Csproj = """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="A" Version="1.0" /><PackageReference Include="B" Version="2.0" /></ItemGroup></Project>""";

    [Fact]
    public void Formats_and_minifies()
    {
        var formatted = XmlTools.Format(Csproj).Text;
        Assert.Contains("\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>", formatted, StringComparison.Ordinal);
        Assert.Equal(Csproj, XmlTools.Minify(formatted).Text);
        Assert.NotNull(XmlTools.Format("<a>").Error);
        Assert.True(XmlTools.Format(string.Empty).Success);
    }

    [Fact]
    public void Queries_with_xpath_and_default_namespace()
    {
        var hits = XmlTools.Query(Csproj, "//PackageReference/@Include");
        Assert.Equal(["Include=\"A\"", "Include=\"B\""], hits.Hits.Select(h => h.Text));
        Assert.Equal("2", XmlTools.Query(Csproj, "count(//PackageReference)").Scalar);
        var ns = XmlTools.Query("""<root xmlns="urn:books"><book id="1"/></root>""", "/x:root/x:book/@id");
        Assert.Single(ns.Hits);
        Assert.Contains("x = urn:books", ns.Prefixes);
        Assert.NotNull(XmlTools.Query(Csproj, "//[").Error);
    }
}

public class TextUtilitiesTests
{
    [Theory]
    [InlineData("order item id", TextCase.Camel, "orderItemId")]
    [InlineData("XMLHttpRequest", TextCase.Snake, "xml_http_request")]
    [InlineData("orderItemId", TextCase.Kebab, "order-item-id")]
    [InlineData("order_item_id", TextCase.Pascal, "OrderItemId")]
    [InlineData("connectionStrings default", TextCase.Constant, "CONNECTION_STRINGS_DEFAULT")]
    [InlineData("HELLO world", TextCase.Sentence, "Hello world")]
    public void Converts_case(string input, TextCase textCase, string expected) =>
        Assert.Equal(expected, TextUtilities.ConvertCase(input, textCase));

    [Fact]
    public void Works_on_lines()
    {
        Assert.Equal("a\nb\nc", TextUtilities.ApplyToLines("c\na\nb\n", LineOperation.SortAscending));
        Assert.Equal("a\nB", TextUtilities.ApplyToLines("a\nB\nb\nA", LineOperation.Unique, ignoreCase: true));
        Assert.Equal("1. x\n2. y", TextUtilities.ApplyToLines("x\ny", LineOperation.Number));
    }

    [Fact]
    public void Counts_and_compares()
    {
        var stats = TextUtilities.Stats("Olá mundo\n\nsegundo parágrafo");
        Assert.Equal(4, stats.Words);
        Assert.Equal(3, stats.Lines);
        Assert.Equal(2, stats.Paragraphs);
        var lists = TextUtilities.CompareLists("a\nb\nc", "B\nc\nd", ignoreCase: true);
        Assert.Equal(["a"], lists.OnlyInFirst);
        Assert.Equal(["d"], lists.OnlyInSecond);
        Assert.Equal(["b", "c"], lists.InBoth);
    }
}

public class NumberBasesTests
{
    [Fact]
    public void Converts_between_bases()
    {
        var v = NumberBases.Convert("0xFF");
        Assert.Equal("255", v.Base10);
        Assert.Equal("1111 1111", v.Binary);
        Assert.Equal("377", v.Octal);
        Assert.Equal("FF", v.Hex);
        Assert.Equal("255", NumberBases.Convert("0b1111_1111").Base10);
        Assert.Equal("65,535", NumberBases.Convert("FFFF").Base10);
        Assert.Equal("-1  (0xFFFFFFFF)", NumberBases.Convert("-1").Signed32);
        Assert.Equal("-1  (0xFFFFFFFF)", NumberBases.Convert("4294967295").Signed32);
        Assert.NotNull(NumberBases.Convert("12", 2).Error);
    }
}

public class CompressionTests
{
    [Theory]
    [InlineData(CompressionFormat.GZip)]
    [InlineData(CompressionFormat.Deflate)]
    [InlineData(CompressionFormat.Zlib)]
    [InlineData(CompressionFormat.Brotli)]
    public void Round_trips(CompressionFormat format)
    {
        var text = string.Concat(Enumerable.Repeat("Bookstore ", 50)) + "ção";
        var packed = Compression.Compress(text, format).Text;
        var (result, found, _) = Compression.Decompress(packed);
        Assert.Equal(text, result.Text);
        if (format is CompressionFormat.GZip or CompressionFormat.Zlib)
        {
            Assert.Equal(format, found);
        }

        Assert.False(Compression.Decompress("not base64!").Result.Success);
    }
}
