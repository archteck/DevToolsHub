using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using DevToolsHub.Tests.Secrets;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>Checking and signing tokens. The keys are made up or made by the test.</summary>
public sealed class JwtSignerTests
{
    // RFC 7515, appendix A.1 and RFC 7517: the example every JWT library is tested with.
    private const string RfcToken = "eyJ0eXAiOiJKV1QiLA0KICJhbGciOiJIUzI1NiJ9.eyJpc3MiOiJqb2UiLA0KICJleHAiOjEzMDA4MTkzODAsDQogImh0dHA6Ly9leGFtcGxlLmNvbS9pc19yb290Ijp0cnVlfQ.dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
    private const string RfcKey = """{"kty":"oct","k":"AyM1SysPpbyDfgZld3umj1qzKObwVMkoqQ-EstJQLr_T-1qS0gZH75aKtMN3Yj0iPS4hcgUuTwjAzZr1Z9CAow"}""";

    private static readonly DateTimeOffset s_now = DateTimeOffset.FromUnixTimeSeconds(1_766_620_800);

    private static string Sign(string algorithm, string key, string claims = "{\"sub\":\"1\"}", string? kid = null)
    {
        var result = JwtSigner.Create(claims, algorithm, JwtKey.ReadForSigning(key, false).Key!, TimeSpan.FromHours(1), s_now, kid);
        Assert.Null(result.Error);
        return result.Text;
    }

    private static JwtSignatureState State(string token, string? key) => JwtSigner.Check(token, key).State;

    [Fact]
    public void The_example_of_the_standard_is_valid_and_a_change_is_seen()
    {
        Assert.Equal(JwtSignatureState.Valid, State(RfcToken, RfcKey));
        Assert.Equal(JwtSignatureState.Valid, State("Bearer " + RfcToken.Insert(90, "\r\n  "), RfcKey));
        Assert.Equal(JwtSignatureState.Invalid, State(RfcToken, "another secret"));
        var parts = RfcToken.Split('.');
        var other = Base64Codec.Encode("{\"iss\":\"eve\"}"u8, Base64Variant.UrlSafe);
        Assert.Equal(JwtSignatureState.Invalid, State($"{parts[0]}.{other}.{parts[2]}", RfcKey));
        Assert.Equal(JwtSignatureState.Invalid, State($"{parts[0]}.{parts[1]}.", RfcKey));
        Assert.Equal(JwtSignatureState.NotChecked, State(RfcToken, "\n"));
    }

    [Fact]
    public void Every_algorithm_signs_what_it_checks()
    {
        foreach (var algorithm in JwtSigner.Algorithms)
        {
            var key = JwtSigner.NewKey(algorithm);
            var token = Sign(algorithm, key);
            Assert.Equal(algorithm, JwtDecoder.Decode(token).Token!.Algorithm);
            Assert.Equal(JwtSignatureState.Valid, State(token, key));
            var signing = JwtKey.ReadForSigning(key, false).Key!;
            Assert.Null(JwtSigner.Weakness(signing, algorithm));
            if (JwtSigner.PublicKeyPem(signing) is { } pem)
            {
                Assert.DoesNotContain("PRIVATE", pem, StringComparison.Ordinal);
                Assert.Equal(JwtSignatureState.Valid, State(token, pem));
                Assert.Null(JwtKey.ReadForSigning(pem, false).Key);
            }

            Assert.Equal(JwtSignatureState.Invalid, State(token, JwtSigner.NewKey(algorithm)));
        }
    }

    [Fact]
    public void A_secret_is_read_as_text_or_as_Base64()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        var secret = Convert.ToBase64String(bytes);
        var asBytes = JwtSigner.Create("{}", "HS256", JwtKey.ReadForSigning(secret, true).Key!, null, s_now).Text;
        var asText = JwtSigner.Create("{}", "HS256", JwtKey.ReadForSigning(secret, false).Key!, null, s_now).Text;
        Assert.NotEqual(asBytes, asText);
        Assert.Contains("read as Base64", JwtSigner.Check(asBytes, secret).Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Base64", JwtSigner.Check(asText, secret + "\n").Detail, StringComparison.Ordinal);
        Assert.Equal(HMACSHA256.HashData(bytes, Encoding.ASCII.GetBytes(asBytes[..asBytes.LastIndexOf('.')])), Base64Codec.Decode(asBytes.Split('.')[2]).Bytes);
        Assert.NotNull(JwtKey.ReadForSigning("not base64!", true).Error);
    }

    [Fact]
    public void A_public_key_is_never_taken_as_a_secret()
    {
        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportSubjectPublicKeyInfoPem();

        // The attack: a token "signed" with HS256 and the text of the public key.
        var head = Base64Codec.Encode("{\"alg\":\"HS256\"}"u8, Base64Variant.UrlSafe) + "." + Base64Codec.Encode("{}"u8, Base64Variant.UrlSafe);
        var forged = head + "." + Base64Codec.Encode(HMACSHA256.HashData(Encoding.UTF8.GetBytes(pem), Encoding.ASCII.GetBytes(head)), Base64Variant.UrlSafe);
        var check = JwtSigner.Check(forged, pem);
        Assert.Equal(JwtSignatureState.WrongKey, check.State);
        Assert.Contains("RSA key", check.Detail, StringComparison.Ordinal);
        Assert.NotEqual(JwtSignatureState.Valid, State(Base64Codec.Encode("{\"alg\":\"none\"}"u8, Base64Variant.UrlSafe) + ".e30.", pem));
    }

    [Fact]
    public void Certificates_and_key_sets_check_too()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=login.example.com", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var token = Sign("RS256", rsa.ExportRSAPrivateKeyPem(), kid: "key-2");
        Assert.Equal(JwtSignatureState.Valid, State(token, certificate.ExportCertificatePem()));

        static string Url(byte[] bytes) => Base64Codec.Encode(bytes, Base64Variant.UrlSafe);
        string Jwk(RSA key, string id)
        {
            var p = key.ExportParameters(false);
            return $$"""{"kty":"RSA","use":"sig","kid":"{{id}}","n":"{{Url(p.Modulus!)}}","e":"{{Url(p.Exponent!)}}"}""";
        }

        using var old = RSA.Create(2048);
        Assert.Contains("key-2", JwtSigner.Check(token, $$"""{"keys":[{{Jwk(old, "key-1")}},{"kty":"OKP"},{{Jwk(rsa, "key-2")}}]}""").Detail, StringComparison.Ordinal);
        var missing = JwtSigner.Check(token, $$"""{"keys":[{{Jwk(old, "key-1")}},{{Jwk(old, "key-3")}}]}""");
        Assert.Equal(JwtSignatureState.Invalid, missing.State);
        Assert.Contains("no key with the id key-2", missing.Detail, StringComparison.Ordinal);

        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var e = ec.ExportParameters(true);
        var jwk = $$"""{"kty":"EC","crv":"P-256","kid":"ec-1","x":"{{Url(e.Q.X!)}}","y":"{{Url(e.Q.Y!)}}","d":"{{Url(e.D!)}}"}""";
        var signed = Sign("ES256", jwk);
        Assert.Equal("ec-1", JwtDecoder.Decode(signed).Token!.KeyId);
        Assert.Equal(JwtSignatureState.Valid, State(signed, ec.ExportSubjectPublicKeyInfoPem()));
        Assert.Contains("P-384", JwtSigner.Create("{}", "ES384", JwtKey.ReadForSigning(jwk, false).Key!, null, s_now).Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----")]
    [InlineData("-----BEGIN ENCRYPTED PRIVATE KEY-----\nAAAA\n-----END ENCRYPTED PRIVATE KEY-----")]
    [InlineData("-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----")]
    [InlineData("-----BEGIN NOTHING-----\nAAAA\n-----END NOTHING-----")]
    [InlineData("""{"kty":"RSA","n":"AQAB"}""")]
    [InlineData("""{"kty":"EC","crv":"P-256","x":"AA","y":"AA"}""")]
    [InlineData("""{"keys":[]}""")]
    public void A_damaged_key_says_so_and_is_not_repeated(string key)
    {
        var (keys, error) = JwtKey.Read(key);
        Assert.Empty(keys);
        Assert.DoesNotContain("AAAA", error!, StringComparison.Ordinal);
        Assert.Equal(JwtSignatureState.WrongKey, State(RfcToken, key));
    }

    [Fact]
    public void The_dates_are_written_or_left_alone()
    {
        var key = JwtKey.ReadForSigning(ToolExamples.JwtSecret, false).Key!;
        JsonNode Payload(string claims, TimeSpan? lifetime) =>
            JsonNode.Parse(JwtDecoder.Decode(JwtSigner.Create(claims, "HS256", key, lifetime, s_now).Text).Token!.PayloadJson)!;

        var hour = Payload("""{ "exp": 5, "sub": "é", /* note */ }""", TimeSpan.FromHours(1));
        Assert.Equal(s_now.ToUnixTimeSeconds() + 3600, hour["exp"]!.GetValue<long>());
        Assert.Equal(s_now.ToUnixTimeSeconds(), hour["iat"]!.GetValue<long>());
        Assert.Equal("é", hour["sub"]!.GetValue<string>());
        Assert.Equal("""{"exp":5}""", Payload("""{ "exp": 5 }""", null).ToJsonString());

        var expired = Payload("{}", TimeSpan.FromHours(-1));
        Assert.True(expired["nbf"]!.GetValue<long>() < expired["exp"]!.GetValue<long>());
        Assert.True(expired["exp"]!.GetValue<long>() < s_now.ToUnixTimeSeconds());

        foreach (var bad in (string[])["[1]", "{ \"a\": }", "{ \"a\": 1, \"a\": 2 }"])
        {
            Assert.False(JwtSigner.Create(bad, "HS256", key, null, s_now).Success);
        }

        Assert.Contains("5 bytes", JwtSigner.Weakness(JwtKey.ReadForSigning("short", false).Key!, "HS256"), StringComparison.Ordinal);
    }

    [Fact]
    public void Odd_tokens_are_read_without_failing()
    {
        static string Part(string json) => Base64Codec.Encode(Encoding.UTF8.GetBytes(json), Base64Variant.UrlSafe);
        Assert.Null(JwtDecoder.Decode($"{Part("{\"alg\":\"HS256\"}")}.{Part("{\"exp\":99999999999999}")}.eA").Token!.Expires);
        Assert.Contains("twice", JwtDecoder.Decode($"{Part("{\"alg\":\"HS256\"}")}.{Part("{\"a\":1,\"a\":2}")}.eA").Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_tool_checks_signs_and_forgets()
    {
        var host = TestHost.Memory();
        var vm = new JwtViewModel(host);
        vm.LoadExample();
        Assert.Equal(("Signature valid", "good"), (vm.Signature, vm.SignatureKind));
        vm.CheckKey = "x";
        Assert.Equal("bad", vm.SignatureKind);
        Assert.StartsWith("Expires in", vm.Status, StringComparison.Ordinal);
        vm.CheckKey = string.Empty;
        Assert.False(vm.HasSignature);

        vm.EditClaimsCommand.Execute(null);
        Assert.Equal(1, vm.Page);
        Assert.Contains("reader-42", vm.Claims, StringComparison.Ordinal);
        Assert.True(vm.NeedsKey);
        vm.Algorithm = "ES256";
        vm.NewKeyCommand.Execute(null);
        Assert.True(vm.HasCreated && vm.HasPublicKey);
        await vm.CopyHeaderCommand.ExecuteAsync(null);
        Assert.StartsWith("Authorization: Bearer eyJ", await host.Clipboard.GetTextAsync(), StringComparison.Ordinal);
        await vm.CopyPublicKeyCommand.ExecuteAsync(null);
        Assert.StartsWith("-----BEGIN PUBLIC KEY-----", await host.Clipboard.GetTextAsync(), StringComparison.Ordinal);
        await vm.CopySigningKeyCommand.ExecuteAsync(null);
        var secret = await host.Clipboard.GetTextAsync();
        Assert.DoesNotContain(((TestHost.ListNotifier)host.Notifier).Messages, m => m.Contains(secret!, StringComparison.Ordinal) || m.Contains("eyJ", StringComparison.Ordinal));

        vm.ReadCreatedCommand.Execute(null);
        Assert.Equal((0, "good"), (vm.Page, vm.SignatureKind));
        vm.Algorithm = "HS256";
        Assert.Contains("needs a shared secret", vm.CreateError, StringComparison.Ordinal);

        vm.Dispose();
        Assert.Equal(string.Empty, vm.Token + vm.CheckKey + vm.SigningKeyText + vm.CreatedToken);
    }
}

/// <summary>JSON lists as tables and back.</summary>
public sealed class JsonTableTests
{
    private static readonly CultureInfo s_pt = CultureInfo.GetCultureInfo("pt-PT");
    private static readonly CultureInfo s_en = CultureInfo.InvariantCulture;

    private static string Json(string table, TableToJsonOptions? options = null, CultureInfo? culture = null)
    {
        var result = JsonTable.ToJson(table, options ?? new(), culture ?? s_en);
        Assert.Null(result.Error);
        return JsonTool.Minify(result.Json).Text;
    }

    [Fact]
    public void Objects_inside_become_columns_and_rows_may_lack_some()
    {
        var table = JsonTable.FromJson("""[{"id":1,"author":{"name":"Ana","born":null},"tags":["a","b"]},{"id":2.50,"ok":true,"author":{}}]""").Table!;
        Assert.Equal(["id", "author.name", "author.born", "tags", "ok", "author"], table.Columns);
        Assert.Equal(["1", "Ana", "", "[\"a\",\"b\"]", "", ""], table.Rows[0].Select(c => c.Text));
        Assert.Equal([TableCellKind.Number, TableCellKind.Text, TableCellKind.Null, TableCellKind.Json, TableCellKind.Missing, TableCellKind.Missing], table.Rows[0].Select(c => c.Kind));
        Assert.Equal("2.50", table.Rows[1][0].Text);
    }

    [Fact]
    public void The_longest_list_shows_first_and_another_can_be_picked()
    {
        const string Answer = """{"links":[{"rel":"next"}],"data":{"books":[{"id":1},{"id":2}]},"total":2}""";
        var result = JsonTable.FromJson(Answer);
        Assert.Equal(["links", "data.books"], result.Lists.Select(l => l.Path));
        Assert.Equal(2, result.Table!.Rows.Count);
        Assert.Equal(["rel"], JsonTable.FromJson(Answer, "links").Table!.Columns);

        Assert.Equal(["a", "b.c"], JsonTable.FromJson("""{"a":1,"b":{"c":2}}""").Table!.Columns);
        Assert.Equal(["value"], JsonTable.FromJson("[1,\"x\"]").Table!.Columns);
        Assert.Equal(["column1", "column2"], JsonTable.FromJson("[[1,2],[3]]").Table!.Columns);
        Assert.Equal("The list is empty.", JsonTable.FromJson("[]").Error);
        Assert.StartsWith("Line 1", JsonTable.FromJson("[{]").Error, StringComparison.Ordinal);
        Assert.NotNull(JsonTable.FromJson("""[{"a":1,"a":2}]""").Error);
    }

    [Fact]
    public void Excel_gets_the_numbers_of_the_computer_and_no_formulas()
    {
        var table = JsonTable.FromJson("""[{"price":12.5,"note":"a\tb \"c\"","x":"=1+1","phone":"+351 210 000 000","code":"1.5"}]""").Table!;
        Assert.Equal("price\tnote\tx\tphone\tcode\r\n12,5\t\"a\tb \"\"c\"\"\"\t'=1+1\t+351 210 000 000\t1.5\r\n", JsonTable.ToExcel(table, s_pt));
        Assert.StartsWith("price;note", JsonTable.ToLocalCsv(table, s_pt), StringComparison.Ordinal);
        Assert.StartsWith("price,note", JsonTable.ToLocalCsv(table, s_en), StringComparison.Ordinal);
        Assert.Equal("price,note,x,phone,code\r\n12.5,\"a\tb \"\"c\"\"\",=1+1,+351 210 000 000,1.5\r\n", JsonTable.ToCsv(table));
    }

    [Fact]
    public void Cells_become_values_only_when_nothing_is_lost()
    {
        Assert.Equal("""[{"id":1,"zip":"0070","ok":true,"none":null,"big":"12345678901234567890","code":"12E4","t":" a","list":[1]}]""",
            Json("id\tzip\tok\tnone\tbig\tcode\tt\tlist\n1\t0070\tTRUE\t\t12345678901234567890\t12E4\t a\t[1]\n"));
        Assert.Equal("""[{"id":"1","ok":""}]""", Json("id,ok\n1,", new(ReadValues: false)));
        Assert.Equal("""[{"column1":1,"column2":2}]""", Json("1,2", new(HasHeader: false)));
    }

    [Fact]
    public void A_decimal_comma_is_a_number_where_people_write_it()
    {
        Assert.Equal("""[{"a":12.50,"b":"1.234"}]""", Json("a;b\n12,50;1.234", culture: s_pt));
        Assert.Equal("""[{"a":"12,50"}]""", Json("a\n\"12,50\"", culture: s_en));
        Assert.Equal("""[{"a":"12,50","b":1.5}]""", Json("a,b\n\"12,50\",1.5", culture: s_pt));
        Assert.Equal("""[{"a":12.5,"b":1}]""", Json("a;b\n12.5;1", culture: s_pt));
    }

    [Fact]
    public void Dots_make_objects_unless_the_names_clash()
    {
        Assert.Equal("""[{"id":1,"author":{"name":"Ana","city":"Faro"}}]""", Json("id,author.name,author.city\n1,Ana,Faro"));
        Assert.Equal("""[{"id":1,"author.name":"Ana"}]""", Json("id,author.name\n1,Ana", new(Nest: false)));
        Assert.Equal("""[{"author":1,"author.name":"Ana"}]""", Json("author,author.name\n1,Ana"));
        Assert.Equal("""[{"No.":1,"b.c":2}]""", Json("No.,b.c\n1,2"));
        Assert.Equal("""[{"a":1,"a2":2,"column3":3}]""", Json("a,a,\n1,2,3"));
    }

    [Fact]
    public void Quotes_keep_separators_and_lines_together()
    {
        Assert.Equal("""[{"a":"x, y","b":"one\ntwo \"q\""}]""", Json("a,b\r\n\"x, y\",\"one\ntwo \"\"q\"\"\"\r\n\r\n,\r\n"));
        Assert.Contains("Line 2", JsonTable.ToJson("a,b\n1,\"x", new(), s_en).Error, StringComparison.Ordinal);
        Assert.Equal("""[{"name":"Ana"},{"name":"Rui"}]""", Json("name\nAna\nRui"));
    }

    [Fact]
    public void What_goes_to_a_table_comes_back_the_same()
    {
        const string Source = """[{"id":1,"author":{"name":"Ana \"A\"","x":{"y":1.50}},"tags":["a;b",2],"ok":false,"note":"l1\nl2"}]""";
        var table = JsonTable.FromJson(Source).Table!;
        Assert.Equal(Source, Json(JsonTable.ToCsv(table)));
        Assert.Equal(Source, Json(JsonTable.ToExcel(table, s_pt), culture: s_pt));
        Assert.Equal(Source, Json(JsonTable.ToLocalCsv(table, s_pt), culture: s_pt));
    }

    [Theory]
    [InlineData("id\ttitle\n1\tDune\n2\tEmma", true)]
    [InlineData("id,title,price\n1,Dune,9.5\n2,Emma,7", true)]
    [InlineData("Dear Ana,\nthanks, see you soon,\nRui", false)]
    [InlineData("name: a\nitems:\n  - b", false)]
    public void Paste_anything_knows_a_table(string text, bool isTable) =>
        Assert.Equal(isTable, ContentDetector.Detect(text).Any(m => m.ToolId == "json-table"));

    [Fact]
    public void Json_with_rows_offers_the_table_after_the_formatter()
    {
        Assert.Equal(["json-formatter", "json-table"], ContentDetector.Detect("""{"total":1,"items":[{"id":1}]}""").Take(2).Select(m => m.ToolId));
        Assert.DoesNotContain(ContentDetector.Detect("""{"tags":["a"]}"""), m => m.ToolId == "json-table");
    }

    [Fact]
    public async Task The_tool_follows_what_is_pasted()
    {
        var host = TestHost.Memory();
        var vm = new JsonTableViewModel(host, s_pt);
        Assert.True(vm.IsEmpty);
        vm.LoadExample();
        Assert.True(vm.ShowsTable && vm.FromJson && !vm.HasLists && vm.HasLocalCsv);
        Assert.Equal(4, vm.Rows.Count);
        Assert.Equal("–", vm.Rows[3].Cells[vm.Columns.ToList().IndexOf("author.country")].Text);
        await vm.CopyExcelCommand.ExecuteAsync(null);
        var copied = await host.Clipboard.GetTextAsync();
        Assert.Contains("\t39,90\t", copied, StringComparison.Ordinal);

        await vm.PasteCommand.ExecuteAsync(null);
        Assert.True(vm.FromTable && vm.ShowsJson);
        Assert.Contains("39.90", vm.Json, StringComparison.Ordinal);
        vm.PreviewTable = true;
        Assert.True(vm.ShowsTable);

        vm.Input = """{"a":[{"x":1},{"x":2}],"b":[{"y":1}]}""";
        Assert.True(vm.HasLists);
        vm.SelectedList = vm.Lists[1];
        Assert.Equal(["y"], vm.Columns);
        vm.Input += " ";
        Assert.Equal(["y"], vm.Columns);
        vm.Input = "[{";
        Assert.True(vm.HasError && vm.IsEmpty);
        vm.Input = string.Empty;
        Assert.False(vm.HasError);
    }

    [Theory]
    [InlineData("""[{"x":10},{"x":9.5},{"x":-1}]""", "3,2,1", "1,2,3")]
    [InlineData("""[{"x":9007199254740993},{"x":9007199254740992}]""", "2,1", "1,2")]
    [InlineData("""[{"x":"item 10"},{"x":"Item 9"},{"x":"Água"},{"x":"azul"}]""", "3,4,2,1", "1,2,4,3")]
    [InlineData("""[{"x":"9.90"},{"x":"10.5"},{"x":"9.25"}]""", "3,1,2", "2,1,3")]
    [InlineData("""[{"x":"12,5"},{"x":"3,75"}]""", "2,1", "1,2")]
    [InlineData("""[{"x":"01/02/2026"},{"x":"31/01/2026"},{"x":"15/12/2025 10:00"}]""", "3,2,1", "1,2,3")]
    [InlineData("""[{"x":"2026-01-01T00:30:00+01:00"},{"x":"2026-01-01T00:00:00Z"}]""", "1,2", "2,1")]
    [InlineData("""[{"x":null},{"x":2},{},{"x":""},{"x":1}]""", "5,2,1,3,4", "2,5,1,3,4")]
    [InlineData("""[{"x":true},{"x":"b"},{"x":[1]},{"x":3},{"x":false}]""", "4,2,5,1,3", "3,1,5,2,4")]
    [InlineData("""[{"x":1,"y":1},{"x":0},{"x":1,"y":2}]""", "2,1,3", "1,3,2")]
    public void A_column_orders_the_rows_by_value(string json, string ascending, string descending)
    {
        var table = JsonTable.FromJson(json).Table!;
        string Order(bool descends) => string.Join(',', JsonTable.Order(table, 0, descends, s_pt).Select(i => i + 1));
        Assert.Equal((ascending, descending), (Order(false), Order(true)));
    }

    [Fact]
    public async Task The_copies_have_the_rows_as_the_table_shows_them()
    {
        var host = TestHost.Memory();
        var vm = new JsonTableViewModel(host, s_pt) { Input = """[{"id":2,"n":"b"},{"id":10,"n":"a"},{"id":1,"n":"c"}]""" };
        async Task<string?> Copied(CommunityToolkit.Mvvm.Input.IAsyncRelayCommand copy)
        {
            await copy.ExecuteAsync(null);
            return await host.Clipboard.GetTextAsync();
        }

        vm.Sort.Toggle("id", false);
        Assert.Equal([3, 1, 2], vm.Rows.Select(r => r.Number));
        Assert.Equal("id\tn\r\n1\tc\r\n2\tb\r\n10\ta\r\n", await Copied(vm.CopyExcelCommand));
        vm.Sort.Toggle("id", false);
        Assert.Equal("id,n\r\n10,a\r\n2,b\r\n1,c\r\n", await Copied(vm.CopyCsvCommand));
        Assert.EndsWith("ordered by id, descending", vm.Summary, StringComparison.Ordinal);
        vm.Sort.Toggle("id", false);
        Assert.Equal("id,n\r\n2,b\r\n10,a\r\n1,c\r\n", await Copied(vm.CopyCsvCommand));

        // Kept while the text changes, also through JSON that isn't valid yet; gone with its column.
        vm.Sort.Toggle("n", false);
        vm.Input = "[{";
        vm.Input = """[{"n":"z"},{"n":"y"}]""";
        Assert.Equal(["y", "z"], vm.Rows.Select(r => r.Cells[0].Text));
        vm.Input = """[{"m":"z"},{"m":"y"}]""";
        Assert.Null(vm.Sort.Column);
        Assert.Equal(["z", "y"], vm.Rows.Select(r => r.Cells[0].Text));
    }

    [Fact]
    public void The_JSON_of_a_table_follows_its_order()
    {
        var vm = new JsonTableViewModel(TestHost.Memory(), s_en) { Input = "id,a.b\n2,1.50\n1,é" };
        var before = vm.Json;
        vm.Sort.Toggle("id", false);
        Assert.Equal(JsonTable.ToJson("id,a.b\n1,é\n2,1.50", new(), s_en).Json, vm.Json);
        vm.Sort.Toggle("id", false);
        Assert.Equal(before, vm.Json);
    }

    [Fact]
    public async Task A_CSV_that_Excel_saved_keeps_its_accents()
    {
        using var temp = new TempDir();
        var path = Path.Combine(temp.Root, "livros.csv");
        await File.WriteAllBytesAsync(path, Encoding.Latin1.GetBytes("título;preço\nMaçã;1,5\n"), TestContext.Current.CancellationToken);
        var vm = new JsonTableViewModel(TestHost.Memory(), s_pt);
        await vm.OpenFilesAsync([path]);
        Assert.Contains("\"título\": \"Maçã\"", vm.Json, StringComparison.Ordinal);
        Assert.Contains("\"preço\": 1.5", vm.Json, StringComparison.Ordinal);
        Assert.Equal("json-table", ContentDetector.ForFile(path)[0].ToolId);
        Assert.Equal("é", JsonTable.Decode(new UTF8Encoding(true).GetPreamble().Concat("é"u8.ToArray()).ToArray()));
    }
}
