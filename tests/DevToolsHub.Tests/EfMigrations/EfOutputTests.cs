using DevToolsHub.EfMigrations.Core.Models;
using DevToolsHub.EfMigrations.Core.Services;

namespace DevToolsHub.Tests.EfMigrations;

public class EfOutputTests
{
    // What dotnet ef 10 writes for `migrations list --json --prefix-output`.
    private static readonly string[] ListOutput =
    [
        "info:    Build started...",
        "info:    Build succeeded.",
        "data:    [",
        "data:      {",
        "data:        \"id\": \"20250101120000_InitialCreate\",",
        "data:        \"name\": \"InitialCreate\",",
        "data:        \"safeName\": \"InitialCreate\",",
        "data:        \"applied\": true",
        "data:      },",
        "data:      {",
        "data:        \"id\": \"20250203093000_AddBookIsbn\",",
        "data:        \"name\": \"AddBookIsbn\",",
        "data:        \"safeName\": \"AddBookIsbn\",",
        "data:        \"applied\": false",
        "data:      },",
        "data:      {",
        "data:        \"id\": \"20250301000000_Third\",",
        "data:        \"name\": \"Third\",",
        "data:        \"safeName\": \"Third\",",
        "data:        \"applied\": null",
        "data:      }",
        "data:    ]",
    ];

    [Theory]
    [InlineData("info:    Build started...", OutputLevel.Info, "Build started...")]
    [InlineData("warn:    No migrations were found.", OutputLevel.Warning, "No migrations were found.")]
    [InlineData("error:   Build failed.", OutputLevel.Error, "Build failed.")]
    [InlineData("verbose: Using project 'x'.", OutputLevel.Verbose, "Using project 'x'.")]
    [InlineData("data:        \"id\": 1", OutputLevel.Data, "    \"id\": 1")]
    [InlineData("      Executed DbCommand (0ms)", OutputLevel.Info, "      Executed DbCommand (0ms)")]
    public void Classifies_prefixed_lines(string line, OutputLevel level, string text)
    {
        var parsed = EfOutput.ParseLine(line, fromStandardError: false);
        Assert.Equal(level, parsed.Level);
        Assert.Equal(text, parsed.Text);
    }

    [Fact]
    public void Unprefixed_standard_error_is_an_error() =>
        Assert.Equal(OutputLevel.Error, EfOutput.ParseLine("Could not execute because...", fromStandardError: true).Level);

    [Fact]
    public void Parses_the_migration_list()
    {
        var lines = ListOutput.Select(l => EfOutput.ParseLine(l, false));

        var list = EfOutput.ParseMigrationList(lines);

        Assert.NotNull(list);
        Assert.Equal(
            [
                new MigrationStatus("20250101120000_InitialCreate", "InitialCreate", true),
                new MigrationStatus("20250203093000_AddBookIsbn", "AddBookIsbn", false),
                new MigrationStatus("20250301000000_Third", "Third", null),
            ],
            list);
    }

    [Fact]
    public void No_list_without_data_lines() =>
        Assert.Null(EfOutput.ParseMigrationList([new OutputLine(OutputLevel.Error, "Build failed.")]));

    [Fact]
    public void Reads_the_tool_version()
    {
        OutputLine[] lines =
        [
            new(OutputLevel.Info, ""),
            new(OutputLevel.Info, "Entity Framework Core .NET Command-line Tools"),
            new(OutputLevel.Info, "10.0.1"),
        ];
        Assert.Equal("10.0.1", EfOutput.ParseToolVersion(lines));
        // What dotnet ef really does when its output is redirected: both lines on standard error.
        Assert.Equal("11.0.1", EfOutput.ParseToolVersion(
            [new OutputLine(OutputLevel.Error, "Entity Framework Core .NET Command-line Tools"), new OutputLine(OutputLevel.Error, "11.0.1")]));
        Assert.Null(EfOutput.ParseToolVersion([new OutputLine(OutputLevel.Info, "Could not execute because the specified command or file was not found.")]));
    }

    [Fact]
    public void Finds_dotnet_ef_in_the_global_tool_list()
    {
        OutputLine[] lines =
        [
            new(OutputLevel.Info, "Package Id                Version      Commands"),
            new(OutputLevel.Info, "------------------------------------------------------"),
            new(OutputLevel.Info, "dotnet-reportgenerator    5.4.1        reportgenerator"),
            new(OutputLevel.Info, "dotnet-ef                 11.0.1       dotnet-ef"),
        ];

        Assert.Equal("11.0.1", EfOutput.ParseGlobalToolVersion(lines, "dotnet-ef"));
        Assert.Null(EfOutput.ParseGlobalToolVersion(lines[..3], "dotnet-ef"));
    }

    [Theory]
    [InlineData("You must install or update .NET to run this application.", "it needs a .NET runtime")]
    [InlineData("Framework: 'Microsoft.NETCore.App', version '11.0.0' (x64)", "it needs a .NET runtime")]
    [InlineData("  * You intended to execute a .NET program, but dotnet-ef does not exist.", "dotnet can't find")]
    [InlineData("A compatible .NET SDK was not found.", "the repository's global.json")]
    public void Explains_why_dotnet_ef_does_not_run(string line, string expected)
    {
        var why = DotnetEfTool.Explain([new OutputLine(OutputLevel.Error, line)]);
        Assert.StartsWith(expected, why, StringComparison.Ordinal);
    }

    [Fact]
    public void Already_installed_is_recognised()
    {
        Assert.True(DotnetEfTool.IsAlreadyInstalled([new OutputLine(OutputLevel.Error, "Tool 'dotnet-ef' is already installed.")]));
        Assert.False(DotnetEfTool.IsAlreadyInstalled([new OutputLine(OutputLevel.Info, "Tool 'dotnet-ef' was successfully installed.")]));
    }
}
