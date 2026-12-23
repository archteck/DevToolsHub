using System.Net;
using System.Text;
using DevToolsHub.HttpFile.Core.Services.OpenApi;
using DevToolsHub.HttpFile.UI.ViewModels;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Tests.HttpFile;

public sealed class OpenApiComparerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-openapi").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ------------------------------------------------------------ descriptions

    private const string Head = "openapi: 3.0.3\ninfo: { title: Bookstore, version: '1' }\n";

    private static string Paths(string paths, string? more = null) => Head + "paths:\n" + Indent(paths, 2) + (more is null ? string.Empty : "\n" + more);

    private static string Indent(string text, int by) => string.Join('\n', text.ReplaceLineEndings("\n").Split('\n').Select(l => new string(' ', by) + l));

    private static string Schemas(string schemas) => "components:\n  schemas:\n" + Indent(schemas, 4);

    /// <summary>GET /books returns Book, and POST /books takes one, when asked.</summary>
    private static string Book(string book, bool sent = false, bool received = true) => Paths(
        "/books:"
        + (received ? "\n  get: { responses: { '200': { description: ok, content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } } } } }" : string.Empty)
        + (sent ? "\n  post: { requestBody: { required: true, content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } } }, responses: { '204': { description: ok } } }" : string.Empty),
        Schemas("Book: " + book));

    private static string Property(string schema, bool required = false) =>
        $"{{ type: object, {(required ? "required: [x], " : string.Empty)}properties: {{ x: {schema} }} }}";

    private static string Get(string operation, string path = "/books") => Paths($"{path}:\n  get: {operation}");

    private static async Task<OpenApiComparison> Compare(string before, string after)
    {
        var result = await OpenApiComparer.CompareTextAsync(before, after, Token);
        Assert.DoesNotContain(result.Notices, n => n.Contains("problem", StringComparison.Ordinal));
        return result;
    }

    private static async Task<OpenApiChange> Single(string before, string after) => Assert.Single((await Compare(before, after)).Changes);

    private static async Task<OpenApiImpact> Impact(string before, string after) => (await Single(before, after)).Impact;

    // ------------------------------------------------------------ operations

    [Fact]
    public async Task The_same_description_has_no_changes()
    {
        Assert.Empty((await Compare(OpenApiExample.Old, OpenApiExample.Old)).Changes);
        Assert.Equal("No differences that a client can notice.", (await Compare(OpenApiExample.New, OpenApiExample.New)).Verdict);
    }

    [Fact]
    public async Task Removed_operations_break_and_new_ones_do_not()
    {
        const string Ok = "{ responses: { '204': { description: ok } } }";
        var result = await Compare(Paths($"/books: {{ get: {Ok}, delete: {Ok} }}"), Paths($"/books: {{ get: {Ok} }}\n/authors: {{ get: {Ok} }}"));
        Assert.Equal([(OpenApiImpact.Breaks, "DELETE /books"), (OpenApiImpact.Safe, "GET /authors")], result.Changes.Select(c => (c.Impact, c.OperationsText)));
        Assert.Equal((2, 2), (result.OldOperations, result.NewOperations));
    }

    [Fact]
    public async Task The_name_of_a_path_parameter_does_not_change_the_address()
    {
        static string With(string name) => Get($"{{ parameters: [{{ name: {name}, in: path, required: true, schema: {{ type: string }} }}], responses: {{ '204': {{ description: ok }} }} }}", $"/books/{{{name}}}");
        var change = await Single(With("id"), With("bookId"));
        Assert.Equal((OpenApiImpact.MayBreak, "path parameter id", "id", "bookId"), (change.Impact, change.Location, change.Before, change.After));
    }

    [Fact]
    public async Task A_moved_operation_is_not_a_removed_and_a_new_one()
    {
        const string Operation = "{ operationId: ListBooks, responses: { '204': { description: ok } } }";
        var change = await Single(Get(Operation), Get(Operation, "/catalog"));
        Assert.Equal((OpenApiImpact.Breaks, "Moved to another address", "GET /catalog"), (change.Impact, change.What, change.After));
    }

    [Fact]
    public async Task Versions_in_the_address_are_matched_and_their_content_compared()
    {
        static string With(string version, string parameters) => Paths(string.Join('\n', "books authors".Split(' ').Select(p =>
            $"/api/{version}/{p}: {{ get: {{ parameters: [{parameters}], responses: {{ '204': {{ description: ok }} }} }} }}")));
        var result = await Compare(With("v1", "{ name: page, in: query, schema: { type: integer } }"), With("v2", string.Empty));
        Assert.Equal(["Parameter removed", "Version in the address changed"], result.Changes.Select(c => c.What));
        Assert.All(result.Changes, c => Assert.Equal(2, c.Operations.Count));
    }

    [Fact]
    public async Task An_operation_that_keeps_its_old_version_is_not_matched_with_the_new_one()
    {
        const string Ok = "{ get: { responses: { '204': { description: ok } } } }";
        var change = await Single(Paths($"/v1/books: {Ok}"), Paths($"/v1/books: {Ok}\n/v2/books: {Ok}"));
        Assert.Equal((OpenApiImpact.Safe, "GET /v2/books"), (change.Impact, change.After));
    }

    [Fact]
    public async Task Renamed_operation_ids_are_one_change()
    {
        static string With(string suffix) => Paths($"/books: {{ get: {{ operationId: Books{suffix}, responses: {{ '204': {{ description: ok }} }} }} }}\n/authors: {{ get: {{ operationId: Authors{suffix}, responses: {{ '204': {{ description: ok }} }} }} }}");
        var change = await Single(With("Get"), With("List"));
        Assert.Equal(OpenApiImpact.MayBreak, change.Impact);
        Assert.Equal(["GET /books: BooksGet → BooksList", "GET /authors: AuthorsGet → AuthorsList"], change.Details);
    }

    // ------------------------------------------------------------ parameters and bodies

    [Theory]
    [InlineData("", "{ name: page, in: query, schema: { type: integer } }", OpenApiImpact.Safe)]
    [InlineData("", "{ name: page, in: query, required: true, schema: { type: integer } }", OpenApiImpact.Breaks)]
    [InlineData("{ name: page, in: query, schema: { type: integer } }", "", OpenApiImpact.Breaks)]
    [InlineData("{ name: page, in: query, schema: { type: integer } }", "{ name: page, in: query, required: true, schema: { type: integer } }", OpenApiImpact.Breaks)]
    [InlineData("{ name: page, in: query, required: true, schema: { type: integer } }", "{ name: page, in: query, schema: { type: integer } }", OpenApiImpact.Safe)]
    [InlineData("{ name: page, in: query, schema: { type: integer } }", "{ name: Page, in: query, schema: { type: integer } }", OpenApiImpact.MayBreak)]
    [InlineData("{ name: page, in: query, schema: { type: integer, default: 1 } }", "{ name: page, in: query, schema: { type: integer, default: 0 } }", OpenApiImpact.MayBreak)]
    [InlineData("{ name: ids, in: query, schema: { type: array, items: { type: integer } } }", "{ name: ids, in: query, explode: false, schema: { type: array, items: { type: integer } } }", OpenApiImpact.Breaks)]
    public async Task Parameters(string before, string after, OpenApiImpact expected)
    {
        static string With(string parameters) => Get($"{{ parameters: [{parameters}], responses: {{ '204': {{ description: ok }} }} }}");
        Assert.Equal(expected, await Impact(With(before), With(after)));
    }

    [Fact]
    public async Task Header_names_have_no_case_and_reserved_ones_do_not_count()
    {
        static string With(string parameters) => Get($"{{ parameters: [{parameters}], responses: {{ '204': {{ description: ok }} }} }}");
        Assert.Empty((await Compare(With("{ name: X-Shop, in: header, schema: { type: string } }"),
            With("{ name: x-shop, in: header, schema: { type: string } }, { name: Authorization, in: header, required: true, schema: { type: string } }"))).Changes);
    }

    [Theory]
    [InlineData("'200': { description: ok }", "'201': { description: ok }", OpenApiImpact.MayBreak)]
    [InlineData("'200': { description: ok }", "'404': { description: no }", OpenApiImpact.Breaks)]
    [InlineData("'200': { description: ok }", "'200': { description: ok }, '404': { description: no }", OpenApiImpact.Safe)]
    [InlineData("'200': { description: ok }, '404': { description: no }", "'200': { description: ok }", OpenApiImpact.MayBreak)]
    [InlineData("'200': { description: ok, content: { application/json: { schema: { type: string } } } }", "'200': { description: ok }", OpenApiImpact.Breaks)]
    [InlineData("'200': { description: ok, content: { application/json: { schema: { type: string } }, text/plain: { schema: { type: string } } } }", "'200': { description: ok, content: { application/json: { schema: { type: string } } } }", OpenApiImpact.MayBreak)]
    [InlineData("'200': { description: ok, content: { application/xml: { schema: { type: string } } } }", "'200': { description: ok, content: { application/json: { schema: { type: string } } } }", OpenApiImpact.Breaks)]
    public async Task Responses(string before, string after, OpenApiImpact expected)
    {
        var changes = (await Compare(Get($"{{ responses: {{ {before} }} }}"), Get($"{{ responses: {{ {after} }} }}"))).Changes;
        Assert.Equal(expected, changes[0].Impact);
    }

    // ------------------------------------------------------------ schemas

    // The same change means one thing in what clients send and another in what they receive.
    [Theory]
    [InlineData("{ type: string }", "{ type: integer }", OpenApiImpact.Breaks, OpenApiImpact.Breaks)]
    [InlineData("{ type: integer }", "{ type: number }", OpenApiImpact.MayBreak, OpenApiImpact.Breaks)]
    [InlineData("{ type: number }", "{ type: integer }", OpenApiImpact.Breaks, OpenApiImpact.MayBreak)]
    [InlineData("{ type: string }", "{ type: string, nullable: true }", OpenApiImpact.Safe, OpenApiImpact.MayBreak)]
    [InlineData("{ type: string, nullable: true }", "{ type: string }", OpenApiImpact.Breaks, OpenApiImpact.Safe)]
    [InlineData("{ type: string, enum: [A, B] }", "{ type: string, enum: [A, B, C] }", OpenApiImpact.Safe, OpenApiImpact.MayBreak)]
    [InlineData("{ type: string, enum: [A, B] }", "{ type: string, enum: [A] }", OpenApiImpact.Breaks, OpenApiImpact.MayBreak)]
    [InlineData("{ type: string }", "{ type: string, enum: [A] }", OpenApiImpact.Breaks, OpenApiImpact.MayBreak)]
    [InlineData("{ type: integer, format: int32 }", "{ type: integer, format: int64 }", OpenApiImpact.MayBreak, OpenApiImpact.Breaks)]
    [InlineData("{ type: integer, format: int64 }", "{ type: integer, format: int32 }", OpenApiImpact.Breaks, OpenApiImpact.MayBreak)]
    [InlineData("{ type: string }", "{ type: string, format: uuid }", OpenApiImpact.Breaks, OpenApiImpact.MayBreak)]
    [InlineData("{ type: string, format: uuid }", "{ type: string }", OpenApiImpact.MayBreak, OpenApiImpact.Breaks)]
    [InlineData("{ type: array, items: { type: string } }", "{ type: array, items: { type: boolean } }", OpenApiImpact.Breaks, OpenApiImpact.Breaks)]
    [InlineData("{ type: object, additionalProperties: { type: string } }", "{ type: object, additionalProperties: { type: boolean } }", OpenApiImpact.Breaks, OpenApiImpact.Breaks)]
    [InlineData("{ type: string }", "{ type: string, deprecated: true }", OpenApiImpact.MayBreak, OpenApiImpact.MayBreak)]
    public async Task Property_changes_depend_on_the_direction(string before, string after, OpenApiImpact sent, OpenApiImpact received)
    {
        Assert.Equal(sent, await Impact(Book(Property(before), sent: true, received: false), Book(Property(after), sent: true, received: false)));
        Assert.Equal(received, await Impact(Book(Property(before)), Book(Property(after))));
    }

    [Theory]
    [InlineData("maxLength: 10", "maxLength: 5", OpenApiImpact.Breaks)]
    [InlineData("maxLength: 5", "maxLength: 10", OpenApiImpact.Safe)]
    [InlineData("maxLength: 5", "", OpenApiImpact.Safe)]
    [InlineData("", "minLength: 1", OpenApiImpact.Breaks)]
    [InlineData("", "minLength: 0", null)]
    [InlineData("", "pattern: '^a'", OpenApiImpact.Breaks)]
    [InlineData("pattern: '^a'", "pattern: '^b'", OpenApiImpact.MayBreak)]
    public async Task Limits_matter_in_what_clients_send(string before, string after, OpenApiImpact? expected)
    {
        static string With(string limit) => Property($"{{ type: string{(limit.Length > 0 ? ", " + limit : string.Empty)} }}");
        var changes = (await Compare(Book(With(before), sent: true), Book(With(after), sent: true))).Changes;
        Assert.Equal(expected is null ? [] : [expected.Value], changes.Select(c => c.Impact));
    }

    [Fact]
    public async Task More_than_zero_is_one_or_more_for_whole_numbers()
    {
        static string With(string type, string limit) => Book(Property($"{{ type: {type}, {limit} }}"), sent: true, received: false);
        Assert.Empty((await Compare(With("integer", "minimum: 0, exclusiveMinimum: true"), With("integer", "minimum: 1"))).Changes);
        Assert.Equal(OpenApiImpact.Breaks, await Impact(With("number", "minimum: 0"), With("number", "minimum: 0, exclusiveMinimum: true")));
        Assert.Equal(OpenApiImpact.Breaks, await Impact(With("integer", "maximum: 10"), With("integer", "maximum: 9")));
    }

    [Theory]
    [InlineData(false, true, OpenApiImpact.Breaks, OpenApiImpact.Safe)]
    [InlineData(true, false, OpenApiImpact.Safe, OpenApiImpact.MayBreak)]
    public async Task Required(bool before, bool after, OpenApiImpact sent, OpenApiImpact received)
    {
        const string Text = "{ type: string }";
        Assert.Equal(sent, await Impact(Book(Property(Text, before), sent: true, received: false), Book(Property(Text, after), sent: true, received: false)));
        Assert.Equal(received, await Impact(Book(Property(Text, before)), Book(Property(Text, after))));
    }

    [Fact]
    public async Task Properties_added_and_removed()
    {
        const string One = "{ type: object, properties: { title: { type: string } } }";
        const string Two = "{ type: object, properties: { title: { type: string }, isbn: { type: string } } }";
        const string TwoRequired = "{ type: object, required: [isbn], properties: { title: { type: string }, isbn: { type: string } } }";
        Assert.Equal(OpenApiImpact.Safe, await Impact(Book(One), Book(TwoRequired)));
        Assert.Equal(OpenApiImpact.Safe, await Impact(Book(One, sent: true, received: false), Book(Two, sent: true, received: false)));
        Assert.Equal(OpenApiImpact.Breaks, await Impact(Book(One, sent: true, received: false), Book(TwoRequired, sent: true, received: false)));
        var removed = await Single(Book(Two), Book(One));
        Assert.Equal((OpenApiImpact.Breaks, "Book.isbn", "GET /books"), (removed.Impact, removed.Location, removed.OperationsText));
    }

    [Fact]
    public async Task Read_only_properties_are_not_sent()
    {
        const string Plain = "{ type: object, properties: { title: { type: string } } }";
        const string WithId = "{ type: object, required: [id], properties: { title: { type: string }, id: { type: integer, readOnly: true } } }";
        var change = await Single(Book(Plain, sent: true), Book(WithId, sent: true));
        Assert.Equal((OpenApiImpact.Safe, "GET /books"), (change.Impact, change.OperationsText));
    }

    [Fact]
    public async Task A_change_in_a_shared_schema_is_one_change_with_every_operation()
    {
        static string With(string author) => Paths("""
            /books: { get: { responses: { '200': { description: ok, content: { application/json: { schema: { type: array, items: { $ref: '#/components/schemas/Book' } } } } } } } }
            /books/{id}: { get: { parameters: [{ name: id, in: path, required: true, schema: { type: string } }], responses: { '200': { description: ok, content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } } } } } }
            /authors: { get: { responses: { '200': { description: ok, content: { application/json: { schema: { $ref: '#/components/schemas/Author' } } } } } } }
            """, Schemas($$"""
            Book: { type: object, properties: { author: { $ref: '#/components/schemas/Author' } } }
            Author: { type: object, properties: { name: { type: {{author}} }, books: { type: array, items: { $ref: '#/components/schemas/Book' } } } }
            """));
        var change = await Single(With("string"), With("integer"));
        Assert.Equal("Author.name", change.Location);
        Assert.Equal(["GET /books", "GET /books/{id}", "GET /authors"], change.Operations);
    }

    [Fact]
    public async Task A_renamed_schema_only_changes_the_generated_code()
    {
        static string With(string name) => Paths($"/books: {{ get: {{ responses: {{ '200': {{ description: ok, content: {{ application/json: {{ schema: {{ $ref: '#/components/schemas/{name}' }} }} }} }} }} }} }}",
            Schemas($"{name}: {{ type: object, properties: {{ title: {{ type: string }} }} }}"));
        var change = await Single(With("Book"), With("BookDto"));
        Assert.Equal((OpenApiImpact.MayBreak, "Book", "BookDto"), (change.Impact, change.Before, change.After));
    }

    [Fact]
    public async Task Joined_schemas_count_as_their_properties()
    {
        var flat = Paths("/books: { get: { responses: { '200': { description: ok, content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } } } } } }",
            Schemas("Book: { type: object, required: [id], properties: { id: { type: integer }, title: { type: string } } }"));
        var joined = Paths("/books: { get: { responses: { '200': { description: ok, content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } } } } } }",
            Schemas("Item: { type: object, required: [id], properties: { id: { type: integer } } }\nBook: { allOf: [{ $ref: '#/components/schemas/Item' }, { type: object, properties: { title: { type: string } } }] }"));
        Assert.Empty((await Compare(flat, joined)).Changes);
    }

    [Fact]
    public async Task The_same_api_described_with_3_0_and_3_1_has_no_changes()
    {
        const string Path = "paths:\n  /books: { get: { responses: { '200': { description: ok, content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } } } } } }\n";
        var old = Head + Path + Schemas("Book: { type: object, properties: { title: { type: string, nullable: true }, price: { type: number, minimum: 0, exclusiveMinimum: true } } }");
        var now = "openapi: 3.1.0\ninfo: { title: Bookstore, version: '1' }\n" + Path
            + Schemas("Book: { type: object, properties: { title: { oneOf: [{ type: 'null' }, { type: string }] }, price: { type: number, exclusiveMinimum: 0 } } }");
        Assert.Empty((await Compare(old, now)).Changes);
        Assert.Empty((await Compare(old.Replace("nullable: true", "nullable: true, enum: [A]", StringComparison.Ordinal),
            now.Replace("oneOf: [{ type: 'null' }, { type: string }]", "type: [string, 'null'], enum: [A, null]", StringComparison.Ordinal))).Changes);
        Assert.Empty((await Compare(old, now.Replace("oneOf: [{ type: 'null' }, { type: string }]", "type: [string, 'null']", StringComparison.Ordinal))).Changes);
    }

    [Fact]
    public async Task Numbers_that_aspnetcore_also_reads_from_text_are_not_a_new_type()
    {
        const string Path = "openapi: 3.1.0\ninfo: { title: Bookstore, version: '1' }\npaths:\n  /books: { get: { responses: { '200': { description: ok, content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } } } } } }\n";
        static string With(string type) => Path + Schemas($"Book: {{ type: object, properties: {{ pages: {type} }} }}");
        const string Number = "{ type: integer, format: int32 }";
        Assert.Equal(OpenApiImpact.MayBreak, await Impact(With(Number), With("{ type: [integer, string], format: int32, pattern: '^-?\\d+$' }")));
        Assert.Equal(OpenApiImpact.Breaks, await Impact(With(Number), With("{ type: [integer, string], format: int32 }")));
    }

    [Fact]
    public async Task Choices()
    {
        static string With(string schema, bool sent) => Paths(sent
            ? $"/items: {{ post: {{ requestBody: {{ content: {{ application/json: {{ schema: {schema} }} }} }}, responses: {{ '204': {{ description: ok }} }} }} }}"
            : $"/items: {{ get: {{ responses: {{ '200': {{ description: ok, content: {{ application/json: {{ schema: {schema} }} }} }} }} }} }}",
            Schemas("Book: { type: object, properties: { title: { type: string } } }\nMagazine: { type: object, properties: { issue: { type: integer } } }"));
        const string Both = "{ oneOf: [{ $ref: '#/components/schemas/Book' }, { $ref: '#/components/schemas/Magazine' }] }";
        const string BothTurned = "{ oneOf: [{ $ref: '#/components/schemas/Magazine' }, { $ref: '#/components/schemas/Book' }] }";
        const string One = "{ $ref: '#/components/schemas/Book' }";
        Assert.Empty((await Compare(With(Both, sent: false), With(BothTurned, sent: false))).Changes);
        Assert.Contains((await Compare(With(Both, sent: true), With(One, sent: true))).Changes, c => c is { Impact: OpenApiImpact.Breaks, Before: "Magazine" });
        var received = (await Compare(With(One, sent: false), With(Both, sent: false))).Changes;
        Assert.All(received, c => Assert.Equal(OpenApiImpact.MayBreak, c.Impact));
        Assert.Contains(received, c => c.After == "Magazine");
    }

    [Fact]
    public async Task A_list_of_types_is_the_same_as_choices_of_plain_values()
    {
        const string Path = "openapi: 3.1.0\ninfo: { title: Bookstore, version: '1' }\npaths:\n  /books: { get: { responses: { '200': { description: ok, content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } } } } } }\n";
        static string With(string type) => Path + Schemas($"Book: {{ type: object, properties: {{ code: {type} }} }}");
        const string Listed = "{ type: [integer, string] }";
        Assert.Empty((await Compare(With("{ oneOf: [{ type: string }, { type: integer }] }"), With(Listed))).Changes);
        Assert.Equal(OpenApiImpact.Breaks, await Impact(With("{ oneOf: [{ type: string }, { type: integer }] }"), With("{ type: [integer, string, boolean] }")));
    }

    // ------------------------------------------------------------ login and servers

    [Theory]
    [InlineData("", "security: [{ bearer: [] }]", OpenApiImpact.Breaks)]
    [InlineData("security: [{ bearer: [] }]", "", OpenApiImpact.Safe)]
    [InlineData("security: [{ bearer: [] }]", "security: [{ key: [] }]", OpenApiImpact.Breaks)]
    [InlineData("security: [{ bearer: [] }]", "security: [{ bearer: [] }, { key: [] }]", OpenApiImpact.Safe)]
    [InlineData("security: [{ bearer: [] }]", "security: [{ bearer: [], key: [] }]", OpenApiImpact.Breaks)]
    [InlineData("security: [{ bearer: [] }]", "security: [{ jwt: [] }]", null)]
    [InlineData("security: [{ bearer: [] }]", "security: [{ bearer: [] }, {}]", OpenApiImpact.Safe)]
    public async Task Login(string before, string after, OpenApiImpact? expected)
    {
        static string With(string security) => Get("{ responses: { '204': { description: ok } } }") + "\n" + security
            + "\ncomponents:\n  securitySchemes:\n    bearer: { type: http, scheme: bearer }\n    jwt: { type: http, scheme: Bearer }\n    key: { type: apiKey, in: header, name: X-Key }\n";
        Assert.Equal(expected is null ? [] : [expected.Value], (await Compare(With(before), With(after))).Changes.Select(c => c.Impact));
    }

    [Theory]
    [InlineData("https://localhost:5001", "https://books.example.com", 0)]
    [InlineData("https://localhost:5001/api", "https://books.example.com", 1)]
    [InlineData("https://old.example.com", "https://books.example.com", 1)]
    public async Task Servers(string before, string after, int expected)
    {
        static string With(string url) => Get("{ responses: { '204': { description: ok } } }") + $"\nservers: [{{ url: '{url}' }}]\n";
        Assert.Equal(expected, (await Compare(With(before), With(after))).Changes.Count(c => c is { Impact: OpenApiImpact.MayBreak, Location: "server" }));
    }

    // ------------------------------------------------------------ what can't be compared

    [Fact]
    public async Task What_is_in_another_file_is_said_not_to_be_compared()
    {
        var text = Get("{ responses: { '200': { description: ok, content: { application/json: { schema: { $ref: 'shared.yaml#/components/schemas/Book' } } } } } }");
        var result = await OpenApiComparer.CompareTextAsync(text, text, Token);
        Assert.Contains(result.Notices, n => n.StartsWith("1 reference", StringComparison.Ordinal));
        Assert.Contains("## Not compared", result.ToMarkdown(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Schemas_that_go_around_in_circles_end()
    {
        static string With(string type) => Book($"{{ type: object, properties: {{ next: {{ $ref: '#/components/schemas/Book' }}, any: {{ oneOf: [{{ $ref: '#/components/schemas/Book' }}, {{ type: {type} }}] }} }} }}", sent: true);
        Assert.Empty((await Compare(With("string"), With("string"))).Changes);
        Assert.NotEmpty((await Compare(With("string"), With("boolean"))).Changes);
    }

    // ------------------------------------------------------------ files, addresses and the tool

    [Fact]
    public async Task Reads_a_file_and_an_address_and_says_which_one_failed()
    {
        var path = Path.Combine(_dir, "v1.yaml");
        await File.WriteAllTextAsync(path, OpenApiExample.Old, Token);
        using var http = new HttpClient(new Answer(OpenApiExample.New));
        var result = await OpenApiComparer.CompareAsync(path, "https://books.example.com/openapi/v2.yaml", http, Token);
        Assert.Equal(("Bookstore 1.0", "Bookstore 2.0"), (result.OldName, result.NewName));

        await File.WriteAllTextAsync(path, "{ \"title\": \"not an API\" }", Token);
        var old = await Assert.ThrowsAsync<InvalidDataException>(() => OpenApiComparer.CompareAsync(path, "https://books.example.com/v2", http, Token));
        Assert.StartsWith("Couldn't read the old version", old.Message, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, OpenApiExample.Old, Token);
        var missing = await Assert.ThrowsAsync<InvalidDataException>(() => OpenApiComparer.CompareAsync(path, Path.Combine(_dir, "nothing.json"), http, Token));
        Assert.StartsWith("Couldn't read the new version", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_tool_compares_two_dropped_files_filters_and_exports()
    {
        var (old, now) = (Path.Combine(_dir, "v1.yaml"), Path.Combine(_dir, "v2.yaml"));
        await File.WriteAllTextAsync(old, OpenApiExample.Old, Token);
        await File.WriteAllTextAsync(now, OpenApiExample.New, Token);
        Assert.True(ContentDetector.IsOpenApi(old));

        var host = TestHost.Memory();
        using var vm = new OpenApiCompareViewModel(host, new DevToolsHub.Repos.Core.GitRunner());
        Assert.False(vm.CompareCommand.CanExecute(null));
        await vm.OpenFilesAsync([old, now]);
        Assert.True(vm.HasResult, vm.Summary);
        Assert.Equal(OpenApiImpact.Breaks, vm.Changes[0].Impact);
        Assert.Contains(vm.Changes, c => c.Title == "DELETE /books/{id}");
        Assert.Contains(vm.Changes, c => c is { Title: "Book.price", Impact: OpenApiImpact.Breaks });

        vm.ToggleImpactCommand.Execute(vm.Chips.Single(c => c.Impact == OpenApiImpact.Safe));
        Assert.All(vm.Changes, c => Assert.Equal(OpenApiImpact.Safe, c.Impact));
        vm.FilterText = "authors";
        Assert.Equal("GET /authors", Assert.Single(vm.Changes).Title);
        await vm.CopyMarkdownCommand.ExecuteAsync(null);
        var copied = await host.Clipboard.GetTextAsync();
        Assert.Contains("## Safe", copied, StringComparison.Ordinal);
        Assert.DoesNotContain("## Breaks", copied, StringComparison.Ordinal);

        // Another file in the box: the old answer isn't about it.
        vm.NewSource = Path.Combine(_dir, "v3.yaml");
        Assert.False(vm.HasResult);
        await vm.CompareCommand.ExecuteAsync(null);
        Assert.True(vm.HasError);
    }

    [Theory]
    [InlineData("a.json", "{\n  \"openapi\": \"3.1.1\",\n  \"info\": {} }", true)]
    [InlineData("a.json", "{\"swagger\":\"2.0\"}", true)]
    [InlineData("a.yaml", "# Books\nopenapi: 3.0.3\n", true)]
    [InlineData("a.json", "{ \"Logging\": { \"openapi\": \"off\" } }", false)]
    [InlineData("a.txt", "openapi: 3.0.3", false)]
    public async Task Recognises_descriptions(string name, string text, bool expected)
    {
        var path = Path.Combine(_dir, name);
        await File.WriteAllTextAsync(path, text, Token);
        Assert.Equal(expected, ContentDetector.IsOpenApi(path));
    }

    private sealed class Answer(string text) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/yaml") });
    }
}
