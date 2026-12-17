using System.Text;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Tests;

public class Base64Tests
{
    private static readonly byte[] s_png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13];

    [Fact]
    public void Encode_and_decode_round_trip()
    {
        var data = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        var result = Base64Codec.Decode(Base64Codec.Encode(data));
        Assert.True(result.Success);
        Assert.Equal(data, result.Bytes);
    }

    [Fact]
    public void Url_safe_text_without_padding_is_read()
    {
        var data = new byte[] { 0xFB, 0xFF, 0xBF, 0x01 };
        var encoded = Base64Codec.Encode(data, Base64Variant.UrlSafe);
        Assert.DoesNotContain('=', encoded);
        Assert.DoesNotContain('+', encoded);
        Assert.Equal(data, Base64Codec.Decode(encoded).Bytes);
    }

    [Fact]
    public void Line_breaks_and_spaces_are_ignored()
    {
        var data = new byte[200];
        Random.Shared.NextBytes(data);
        var encoded = Base64Codec.Encode(data, lineBreaks: true);
        Assert.Contains('\n', encoded);
        Assert.Equal(data, Base64Codec.Decode("  " + encoded + " \n").Bytes);
    }

    [Fact]
    public void Data_uri_gives_bytes_and_mime_type()
    {
        var uri = Base64Codec.EncodeDataUri(s_png, "image/png");
        Assert.StartsWith("data:image/png;base64,", uri, StringComparison.Ordinal);
        var result = Base64Codec.Decode(uri);
        Assert.Equal(s_png, result.Bytes);
        Assert.Equal("image/png", result.DataUriMimeType);
    }

    [Theory]
    [InlineData("data:text/plain,hello", "isn't Base64")]
    [InlineData("abc$", "'$' at position 4")]
    [InlineData("ab=c", "Padding")]
    [InlineData("abcde", "length")]
    [InlineData("   ", "Nothing")]
    public void Bad_input_says_why(string input, string expected)
    {
        var result = Base64Codec.Decode(input);
        Assert.False(result.Success);
        Assert.Contains(expected, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void File_types_are_detected_from_their_bytes()
    {
        Assert.Equal("image/png", FileTypes.Detect(s_png).MimeType);
        Assert.Equal(".pdf", FileTypes.Detect("%PDF-1.7\n"u8).Extension);
        Assert.Equal(".zip", FileTypes.Detect([0x50, 0x4B, 0x03, 0x04, 0x14]).Extension);
        Assert.Equal(".json", FileTypes.Detect("  {\"a\": 1}"u8).Extension);
        Assert.Equal(".svg", FileTypes.Detect("<?xml version=\"1.0\"?><svg></svg>"u8).Extension);
        Assert.Equal(".txt", FileTypes.Detect(Encoding.UTF8.GetBytes("olá mundo\n")).Extension);
        Assert.Same(FileTypes.Binary, FileTypes.Detect([0x00, 0x01, 0x02, 0xFE]));
    }

    [Fact]
    public void File_types_from_extension()
    {
        Assert.Equal("image/jpeg", FileTypes.FromExtension("photo.JPEG").MimeType);
        Assert.Same(FileTypes.Binary, FileTypes.FromExtension("archive.unknownext"));
    }
}
