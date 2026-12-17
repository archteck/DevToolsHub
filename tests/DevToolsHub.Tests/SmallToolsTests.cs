using System.Text;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

public class TextCodecTests
{
    [Theory]
    [InlineData(TextCodecKind.Base64, "Olá, mundo!", "T2zDoSwgbXVuZG8h")]
    [InlineData(TextCodecKind.Base64Url, "??>>", "Pz8-Pg")]
    [InlineData(TextCodecKind.Url, "a b&c=é", "a%20b%26c%3D%C3%A9")]
    [InlineData(TextCodecKind.Html, "<b>\"x\" & y</b>", "&lt;b&gt;&quot;x&quot; &amp; y&lt;/b&gt;")]
    [InlineData(TextCodecKind.Hex, "Hi", "4869")]
    [InlineData(TextCodecKind.Unicode, "é\n", "\\u00e9\\u000a")]
    public void Encodes_and_decodes_back(TextCodecKind kind, string text, string encoded)
    {
        Assert.Equal(encoded, TextCodec.Encode(kind, text).Text);
        Assert.Equal(text, TextCodec.Decode(kind, encoded).Text);
    }

    [Fact]
    public void Url_decoding_reads_plus_as_space() => Assert.Equal("a b", TextCodec.Decode(TextCodecKind.Url, "a+b").Text);

    [Fact]
    public void Hex_accepts_separators_and_prefix() =>
        Assert.Equal("Hi", TextCodec.Decode(TextCodecKind.Hex, "0x48:69").Text);

    [Fact]
    public void Bytes_that_are_not_text_give_an_error()
    {
        var result = TextCodec.Decode(TextCodecKind.Base64, Convert.ToBase64String([0xFF, 0xFE, 0x00, 0xC3]));
        Assert.False(result.Success);
        Assert.Contains("not UTF-8", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Odd_hex_gives_an_error() => Assert.False(TextCodec.Decode(TextCodecKind.Hex, "486").Success);

    [Fact]
    public void Swap_turns_the_direction_round()
    {
        var vm = new TextEncoderViewModel(TestHost.Memory()) { Input = "hello" };
        Assert.Equal("aGVsbG8=", vm.Output);
        vm.SwapCommand.Execute(null);
        Assert.True(vm.Decode);
        Assert.Equal("aGVsbG8=", vm.Input);
        Assert.Equal("hello", vm.Output);
    }
}

public class GuidToolTests
{
    [Fact]
    public void Generates_the_requested_count_and_format()
    {
        var list = GuidTool.Generate(3, GuidVersion.Random, "N", uppercase: true);
        Assert.Equal(3, list.Count);
        Assert.All(list, g => Assert.Matches("^[0-9A-F]{32}$", g));
        Assert.Equal(3, list.Distinct().Count());
    }

    [Fact]
    public void Version_7_shows_its_creation_time()
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        var text = GuidTool.Generate(1, GuidVersion.TimeOrdered, "D", false)[0];
        var info = GuidTool.Inspect(text);
        Assert.NotNull(info);
        Assert.Equal(7, info.Version);
        Assert.Equal("RFC 9562", info.Variant);
        Assert.InRange(info.Timestamp!.Value, before, DateTimeOffset.UtcNow.AddSeconds(1));
    }

    [Fact]
    public void Inspect_reads_braces_and_rejects_junk()
    {
        Assert.Equal(4, GuidTool.Inspect("{" + Guid.NewGuid() + "}")!.Version);
        Assert.Null(GuidTool.Inspect("not a guid"));
        Assert.Equal("Nil (all zeros)", GuidTool.Inspect(Guid.Empty.ToString())!.VersionText);
    }
}

public class JwtDecoderTests
{
    private static string Part(string json) => Base64Codec.Encode(Encoding.UTF8.GetBytes(json), Base64Variant.UrlSafe);

    private static string Token(string payload) => $"{Part("{\"alg\":\"HS256\",\"typ\":\"JWT\"}")}.{Part(payload)}.c2ln";

    [Fact]
    public void Reads_header_claims_and_dates()
    {
        var result = JwtDecoder.Decode("Bearer " + Token("{\"sub\":\"42\",\"exp\":1700000000,\"roles\":[\"admin\"]}"));
        Assert.Null(result.Error);
        var token = result.Token!;
        Assert.Equal("HS256", token.Algorithm);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), token.Expires);
        Assert.Contains(token.Claims, c => c is { Name: "sub", Value: "42", Description: "Subject" });
        Assert.Contains(token.Claims, c => c.Name == "roles" && c.Value == "[\"admin\"]");
        Assert.True(token.IsExpiredAt(DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData("abc", "three parts")]
    [InlineData("a.b.c.d.e", "encrypted")]
    [InlineData("e30.bm90IGpzb24.x", "Payload")]
    public void Bad_tokens_say_why(string token, string expected) =>
        Assert.Contains(expected, JwtDecoder.Decode(token).Error, StringComparison.Ordinal);

    [Fact]
    public void View_model_shows_expiry_status()
    {
        var vm = new JwtViewModel(TestHost.Memory()) { Token = Token($"{{\"exp\":{DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds()}}}") };
        Assert.Equal("good", vm.StatusKind);
        Assert.StartsWith("Valid, expires in 1 hours", vm.Status, StringComparison.Ordinal);
        vm.Token = Token("{\"exp\":1}");
        Assert.Equal("bad", vm.StatusKind);
    }
}

public class HashingTests
{
    [Fact]
    public void Known_values()
    {
        var values = Hashing.ComputeText("abc");
        Assert.Equal("900150983cd24fb0d6963f7d28e17f72", values.Single(v => v.Algorithm == HashAlgorithmKind.Md5).Hex);
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", values.Single(v => v.Algorithm == HashAlgorithmKind.Sha256).Hex);
    }

    [Fact]
    public void Hmac_with_a_key()
    {
        var value = Hashing.ComputeText("The quick brown fox jumps over the lazy dog", "key").Single(v => v.Algorithm == HashAlgorithmKind.Sha256);
        Assert.Equal("f7bc83f430538424b13298e6aa6fb143ef4d59a14946175997479dbc2d1a3cd8", value.Hex);
    }

    [Fact]
    public async Task Files_match_text_and_compare_ignores_case()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "abc", TestContext.Current.CancellationToken);
            var values = await Hashing.ComputeFileAsync(path, null, TestContext.Current.CancellationToken);
            Assert.Equal(Hashing.ComputeText("abc").Select(v => v.Hex), values.Select(v => v.Hex));
            Assert.Equal(HashAlgorithmKind.Md5, Hashing.Match(values, "900150983CD24FB0D6963F7D28E17F72")!.Algorithm);
            Assert.Null(Hashing.Match(values, "nope"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void View_model_marks_the_matching_value()
    {
        var vm = new HashViewModel(TestHost.Memory()) { Text = "abc", Expected = "900150983cd24fb0d6963f7d28e17f72" };
        Assert.True(vm.MatchFound);
        Assert.Single(vm.Rows, r => r.Matches);
    }
}

public class JsonToolTests
{
    [Fact]
    public void Formats_sorts_and_minifies()
    {
        const string input = "{\"b\":1, /* note */ \"a\":[1,2,],}";
        Assert.Equal("{\n  \"a\": [\n    1,\n    2\n  ],\n  \"b\": 1\n}", JsonTool.Format(input, 2, sortKeys: true).Text.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal("{\"b\":1,\"a\":[1,2]}", JsonTool.Minify(input).Text);
    }

    [Fact]
    public void Errors_say_where()
    {
        var result = JsonTool.Format("{\n  \"a\": tru\n}");
        Assert.False(result.Success);
        Assert.StartsWith("Line 2", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Accents_are_not_escaped() => Assert.Equal("\"olá\"", JsonTool.Minify("\"olá\"").Text);
}

public class TimestampTests
{
    [Theory]
    [InlineData("1700000000", "Unix seconds")]
    [InlineData("1700000000000", "Unix milliseconds")]
    [InlineData("1700000000000000", "Unix microseconds")]
    [InlineData("2023-11-14T22:13:20Z", "Date")]
    public void Reads_each_form_as_the_same_moment(string input, string unit)
    {
        var (value, readAs) = Timestamps.Parse(input);
        Assert.Equal(unit, readAs);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), value);
    }

    [Fact]
    public void Ticks_are_read() =>
        Assert.Equal(DateTimeOffset.UnixEpoch, Timestamps.Parse(DateTimeOffset.UnixEpoch.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)).Value);

    [Fact]
    public void Describe_and_relative()
    {
        var moment = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var views = Timestamps.Describe(moment, moment.AddDays(3));
        Assert.Contains(views, v => v is { Label: "ISO 8601 (UTC)", Value: "2023-11-14T22:13:20.000Z" });
        Assert.Contains(views, v => v is { Label: "Relative", Value: "3 days ago" });
        Assert.Equal("in 5 minutes", Timestamps.Relative(TimeSpan.FromMinutes(5.5)));
    }

    [Fact]
    public void Junk_gives_an_error()
    {
        var vm = new TimestampViewModel(TestHost.Memory()) { Input = "soon" };
        Assert.True(vm.HasError);
        Assert.Empty(vm.Views);
    }
}
