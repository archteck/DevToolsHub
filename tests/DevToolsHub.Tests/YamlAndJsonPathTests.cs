using System.Text.Json.Nodes;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Tests;

public class YamlTests
{
    private static string Json(string yaml)
    {
        var result = Yaml.ToJson(yaml, 0);
        Assert.True(result.Success, result.Error);
        return result.Text;
    }

    [Fact]
    public void Reads_mappings_lists_and_scalar_types()
    {
        const string yaml = """
            # A pipeline
            name: Bookstore build
            trigger:
              branches:
                include:
                - main
                - release/*
            variables:
              buildConfiguration: Release
              retries: 3
              ratio: 0.5
              version: 1.10
              enabled: true
              legacy: yes
              nothing: ~
              empty:
            steps:
              - task: DotNetCoreCLI@2   # restore
                inputs:
                  command: restore
              - script: dotnet test
            """;
        Assert.Equal(
            """{"name":"Bookstore build","trigger":{"branches":{"include":["main","release/*"]}},"variables":{"buildConfiguration":"Release","retries":3,"ratio":0.5,"version":1.10,"enabled":true,"legacy":"yes","nothing":null,"empty":null},"steps":[{"task":"DotNetCoreCLI@2","inputs":{"command":"restore"}},{"script":"dotnet test"}]}""",
            Json(yaml));
    }

    [Fact]
    public void Reads_quoted_and_block_scalars()
    {
        const string yaml = """
            single: 'it''s # not a comment'
            double: "tab\there \u00e9"
            literal: |
              line 1
                indented
              line 3
            folded: >-
              one
              two

              three
            keep: |+
              x

            next: "a
              b"
            """;
        var node = JsonNode.Parse(Json(yaml))!;
        Assert.Equal("it's # not a comment", (string?)node["single"]);
        Assert.Equal("tab\there é", (string?)node["double"]);
        Assert.Equal("line 1\n  indented\nline 3\n", (string?)node["literal"]);
        Assert.Equal("one two\nthree", (string?)node["folded"]);
        Assert.Equal("x\n\n", (string?)node["keep"]);
        Assert.Equal("a b", (string?)node["next"]);
    }

    [Fact]
    public void Reads_flow_collections_anchors_and_merges()
    {
        const string yaml = """
            defaults: &defaults
              adapter: sqlserver
              timeout: 30
            development:
              <<: *defaults
              database: books_dev
            tags: [api, "web app", { tier: 1 }]
            matrix: {os: [windows, linux], dotnet: '11.0'}
            copy: *defaults
            """;
        var node = JsonNode.Parse(Json(yaml))!;
        Assert.Equal("sqlserver", (string?)node["development"]!["adapter"]);
        Assert.Equal("books_dev", (string?)node["development"]!["database"]);
        Assert.Equal("""["api","web app",{"tier":1}]""", node["tags"]!.ToJsonString());
        Assert.Equal("""{"os":["windows","linux"],"dotnet":"11.0"}""", node["matrix"]!.ToJsonString());
        Assert.Equal(30, (int)node["copy"]!["timeout"]!);
    }

    [Fact]
    public void Several_documents_become_an_array()
    {
        Assert.Equal("""[{"a":1},{"b":2}]""", Json("---\na: 1\n---\nb: 2\n"));
        Assert.Equal("""{"a":1}""", Json("a: 1\n...\n"));
    }

    [Fact]
    public void Lists_of_mappings_and_nested_lists()
    {
        const string yaml = """
            - name: Dune
              authors:
                - Frank Herbert
            - - 1
              - 2
            -
              id: 3
            """;
        Assert.Equal("""[{"name":"Dune","authors":["Frank Herbert"]},[1,2],{"id":3}]""", Json(yaml));
    }

    [Theory]
    [InlineData("a: 1\n  b: 2", "Line 2")]
    [InlineData("a: 'open", "never ends")]
    [InlineData("a: [1, 2", "never closed")]
    [InlineData("a: *nope", "unknown alias")]
    public void Explains_errors_with_the_line(string yaml, string expected)
    {
        var result = Yaml.ToJson(yaml);
        Assert.False(result.Success);
        Assert.Contains(expected, result.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Writes_json_as_yaml_and_reads_it_back()
    {
        const string json = """
            {
              "name": "Bookstore",
              "version": "1.0",
              "port": 8080,
              "debug": false,
              "nothing": null,
              "empty": "",
              "yes": "yes",
              "colon": "a: b",
              "hash": "#tag",
              "multi": "line 1\nline 2\n",
              "noEnd": "a\nb",
              "quote": "it's \"x\"",
              "list": [1, "two", { "three": 3, "four": [4] }, [5, 6], [], {}],
              "nested": { "deep": { "deeper": "ok" } }
            }
            """;
        var yaml = Yaml.FromJson(json);
        Assert.True(yaml.Success, yaml.Error);
        Assert.Contains("version: '1.0'", yaml.Text, StringComparison.Ordinal);
        Assert.Contains("'yes': 'yes'", yaml.Text, StringComparison.Ordinal);
        Assert.Contains("multi: |\n  line 1\n  line 2\n", yaml.Text, StringComparison.Ordinal);
        Assert.Contains("- three: 3\n    four:\n      - 4\n", yaml.Text, StringComparison.Ordinal);
        var back = JsonNode.Parse(Json(yaml.Text));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), back), yaml.Text);
    }
}

public class JsonPathTests
{
    private const string Store = """
        {
          "store": {
            "book": [
              { "category": "reference", "author": "Nigel Rees", "title": "Sayings of the Century", "price": 8.95 },
              { "category": "fiction", "author": "Evelyn Waugh", "title": "Sword of Honour", "price": 12.99 },
              { "category": "fiction", "author": "Herman Melville", "title": "Moby Dick", "isbn": "0-553-21311-3", "price": 8.99 },
              { "category": "fiction", "author": "J. R. R. Tolkien", "title": "The Lord of the Rings", "isbn": "0-395-19395-8", "price": 22.99 }
            ],
            "bicycle": { "color": "red", "price": 399 }
          }
        }
        """;

    private static List<string> Texts(string path)
    {
        var result = JsonPath.Query(Store, path);
        Assert.Null(result.Error);
        return [.. result.Hits.Select(h => h.Text)];
    }

    [Theory]
    [InlineData("$.store.book[*].author", 4)]
    [InlineData("$..author", 4)]
    [InlineData("$.store.*", 2)]
    [InlineData("$.store..price", 5)]
    [InlineData("$..book[2]", 1)]
    [InlineData("$..book[-1]", 1)]
    [InlineData("$..book[0,1]", 2)]
    [InlineData("$..book[:2]", 2)]
    [InlineData("$..book[::-1]", 4)]
    [InlineData("$..book[?@.isbn]", 2)]
    [InlineData("$..book[?(@.price < 10)]", 2)]
    [InlineData("$..book[?@.price < 10 && @.category == 'fiction']", 1)]
    [InlineData("$..book[?!@.isbn || @.price > 20]", 3)]
    [InlineData("$..book[?match(@.author, 'J.*')]", 1)]
    [InlineData("$..book[?search(@.title, 'of')]", 3)]
    [InlineData("$..book[?length(@.title) > 15]", 2)]
    [InlineData("$..book[?@.price > $.store.bicycle.price]", 0)]
    [InlineData("$..*", 27)]
    [InlineData("store.bicycle.color", 1)]
    public void Selects(string path, int count) => Assert.Equal(count, Texts(path).Count);

    [Fact]
    public void Gives_normalized_paths_and_values()
    {
        var hit = Assert.Single(JsonPath.Query(Store, "$..book[?@.price > 20].title").Hits);
        Assert.Equal("$['store']['book'][3]['title']", hit.Path);
        Assert.Equal("\"The Lord of the Rings\"", hit.Text);
        Assert.Equal("""["fiction","fiction","fiction"]""", string.Concat(JsonPath.ToJsonArray(JsonPath.Query(Store, "$..book[1:].category").Hits).Where(c => !char.IsWhiteSpace(c))));
    }

    [Theory]
    [InlineData("$.store[", "never closed")]
    [InlineData("$..book[?nope(@)]", "unknown function")]
    [InlineData("$.store.", "missing")]
    public void Explains_errors(string path, string expected)
    {
        var result = JsonPath.Query(Store, path);
        Assert.Contains(expected, result.Error!, StringComparison.Ordinal);
    }
}
