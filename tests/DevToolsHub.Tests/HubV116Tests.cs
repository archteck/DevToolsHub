using System.Text;
using DevToolsHub.Controls;
using DevToolsHub.Controls.Syntax;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Services;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.ViewModels;

namespace DevToolsHub.Tests;

public sealed class HubV116Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("hub116-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static byte[] WithBom(string text) => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text)];

    private string Write(string relative, string text = "")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private MainWindowViewModel Shell() =>
        new(ModuleCatalog.All, new HubSettingsStore(Path.Combine(_root, "settings.json")), NSubstitute.Substitute.For<IUpdateService>());

    [Theory]
    [InlineData("sql", "sql-")]
    [InlineData("connection string", "sql-connection-string")]
    [InlineData("jwt", "jwt")]
    [InlineData("cron", "cron")]
    [InlineData("guid", "guids")]
    [InlineData("appsettings", "appsettings")]
    [InlineData("exception", "stack-trace")]
    public void The_first_result_is_the_tool_the_search_is_about(string search, string id)
    {
        var vm = Shell();
        vm.SearchText = search;
        Assert.StartsWith(id, vm.Tools[0].Id, StringComparison.Ordinal);
    }

    [Fact]
    public void Searching_json_starts_with_the_json_tools_and_not_with_global_json()
    {
        var vm = Shell();
        vm.SearchText = "json";
        Assert.All(vm.Tools.Take(3), t => Assert.StartsWith("JSON", t.Title, StringComparison.Ordinal));
        Assert.Contains(vm.Tools, t => t.Id == "dotnet-sdks" || t.Title.Contains("SDK", StringComparison.Ordinal));
        Assert.Single(vm.Entries.OfType<GroupHeaderViewModel>());
    }

    [Fact]
    public void Errors_stay_in_the_message_history()
    {
        var vm = Shell();
        vm.ShowError("It broke");
        vm.ShowInfo("Copied");
        Assert.Equal(["Copied", "It broke"], vm.Messages.Select(m => m.Message));
        Assert.Equal("Messages (1 error)", vm.MessagesText);
        vm.ClearMessagesCommand.Execute(null);
        Assert.False(vm.HasMessages);
    }

    [Fact]
    public async Task A_batch_that_fails_puts_every_file_back()
    {
        var first = Write("a.txt", "one");
        var blocked = Path.Combine(_root, "folder", "missing", "b.txt");
        await Assert.ThrowsAnyAsync<IOException>(() => FileBatch.WriteAsync(
            [new FileChange(first, "one", "two"), new FileChange(Path.Combine(_root, "new.txt"), null, "n"), new FileChange(blocked, null, "x")], TestContext.Current.CancellationToken));
        Assert.Equal("one", await File.ReadAllTextAsync(first, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(_root, "new.txt")));
    }

    [Fact]
    public async Task Undo_restores_the_bytes_deletes_new_files_and_leaves_edited_ones()
    {
        var token = TestContext.Current.CancellationToken;
        var file = Path.Combine(_root, "a.props");
        var original = WithBom("one\r\n");
        await File.WriteAllBytesAsync(file, original, token);
        var added = Path.Combine(_root, "new.props");
        var batch = await FileBatch.WriteAsync([new FileChange(file, "one\r\n", "two\r\n"), new FileChange(added, null, "n")], token);
        Assert.Equal(WithBom("two\r\n"), await File.ReadAllBytesAsync(file, token));

        await File.WriteAllTextAsync(added, "edited", token);
        Assert.Equal(["new.props"], batch.Undo());
        await File.WriteAllTextAsync(added, "n", token);
        Assert.Empty(batch.Undo());
        Assert.Equal(original, await File.ReadAllBytesAsync(file, token));
        Assert.False(File.Exists(added));
    }

    [Fact]
    public async Task A_file_changed_since_the_scan_stops_the_batch()
    {
        var file = Write("a.txt", "changed");
        await Assert.ThrowsAsync<IOException>(() => FileBatch.WriteAsync([new FileChange(file, "one", "two")], TestContext.Current.CancellationToken));
        Assert.Equal("changed", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_cancelled_walk_stops()
    {
        Write("a/b.txt");
        Assert.Throws<OperationCanceledException>(() => FolderWalker.Files(_root, _ => true, cancellationToken: new CancellationToken(true)).ToList());
    }

    private static List<(string, SyntaxKind)> Tokens(string text, SyntaxLanguage language) =>
        [.. SyntaxHighlighter.Highlight(text, language).Select(s => (text.Substring(s.Start, s.Length), s.Kind))];

    [Fact]
    public void Sql_colours()
    {
        var tokens = Tokens("SELECT [Order], N'it''s' FROM Books -- all\nWHERE Id = @id AND x > 10 /* a\nb */", SyntaxLanguage.Sql);
        Assert.Contains(("SELECT", SyntaxKind.Keyword), tokens);
        Assert.Contains(("[Order]", SyntaxKind.PropertyName), tokens);
        Assert.Contains(("N'it''s'", SyntaxKind.StringLiteral), tokens);
        Assert.Contains(("-- all", SyntaxKind.Comment), tokens);
        Assert.Contains(("@id", SyntaxKind.Variable), tokens);
        Assert.Contains(("10", SyntaxKind.Number), tokens);
        Assert.Contains(("/* a\nb */", SyntaxKind.Comment), tokens);
        Assert.DoesNotContain(tokens, t => t.Item1 == "Books");
    }

    [Fact]
    public void CSharp_colours()
    {
        const string text = "[Key]\npublic int Id { get; set; } = 0x1F; // id\nvar a = $\"x{b}\"; var c = @\"a\"\"b\"; var d = \"\"\"q \" q\"\"\";\n#nullable enable";
        var tokens = Tokens(text, SyntaxLanguage.CSharp);
        Assert.Contains(("Key", SyntaxKind.HeaderName), tokens);
        Assert.Contains(("public", SyntaxKind.Keyword), tokens);
        Assert.Contains(("0x1F", SyntaxKind.Number), tokens);
        Assert.Contains(("// id", SyntaxKind.Comment), tokens);
        Assert.Contains(("@\"a\"\"b\"", SyntaxKind.StringLiteral), tokens);
        Assert.Contains(("\"\"\"q \" q\"\"\"", SyntaxKind.StringLiteral), tokens);
        Assert.Contains(("#nullable enable", SyntaxKind.Directive), tokens);
    }

    [Fact]
    public void Yaml_colours_and_block_texts()
    {
        var tokens = Tokens("# hi\nsteps:\n- script: |\n    name: not a key\n  ok: true\nurl: http://a:80 # c\nn: 10", SyntaxLanguage.Auto);
        Assert.Contains(("# hi", SyntaxKind.Comment), tokens);
        Assert.Contains(("steps", SyntaxKind.PropertyName), tokens);
        Assert.Contains(("script", SyntaxKind.PropertyName), tokens);
        Assert.DoesNotContain(("name", SyntaxKind.PropertyName), tokens);
        Assert.Contains(("ok", SyntaxKind.PropertyName), tokens);
        Assert.Contains(("true", SyntaxKind.Keyword), tokens);
        Assert.Contains(("# c", SyntaxKind.Comment), tokens);
        Assert.Contains(("10", SyntaxKind.Number), tokens);
    }

    [Theory]
    [InlineData(SyntaxLanguage.Sql)]
    [InlineData(SyntaxLanguage.CSharp)]
    [InlineData(SyntaxLanguage.Yaml)]
    public void Half_typed_code_never_breaks_the_colours(SyntaxLanguage language)
    {
        const string text = "a: 'x\n\"\\\n/* \"\"\" @\" $@\"\" [b 'c' -- N' | \\";
        for (var i = 0; i <= text.Length; i++)
        {
            Assert.All(SyntaxHighlighter.Highlight(text[..i], language), s => Assert.True(s.Start >= 0 && s.Length > 0 && s.End <= i));
        }
    }

    [Theory]
    [InlineData("260|*", true)]
    [InlineData("1.5*|2*", true)]
    [InlineData("260|300", false)]
    [InlineData("rubbish", false)]
    [InlineData("x|y", false)]
    public void Pane_sizes_are_read_with_care(string text, bool valid) => Assert.Equal(valid, PaneSplitter.TryRead(text, out _, out _));

    private static SettingsMatrixResult Matrix(string baseJson, (string Name, string Json)[] files, params SettingsLibrary[] libraries) =>
        SettingsMatrix.Build(SettingsFlattener.Flatten(baseJson).Entries,
            [.. files.Select(f => new SettingsFile(f.Name, SettingsFlattener.Flatten(f.Json).Entries))], libraries);

    [Fact]
    public void Matrix_says_what_each_environment_lacks()
    {
        var matrix = Matrix("""{ "A": 1, "B": "x" }""", [("Production", """{ "A": 2, "Token": "#{Db}#" }"""), ("Staging", """{ "B": "x", "Only": "s", "Token": "t" }""")]);
        Assert.Equal(["Base", "Production", "Staging"], matrix.Columns);
        SettingCellState State(string key, int column) => matrix.Rows.Single(r => r.Key == key).Cells[column].State;
        Assert.Equal(SettingCellState.Set, State("A", 1));
        Assert.Equal(SettingCellState.FromBase, State("A", 2));
        Assert.Equal(SettingCellState.Repeated, State("B", 2));
        Assert.Equal(SettingCellState.Missing, State("Only", 1));
        Assert.Equal(SettingCellState.NeedsValue, State("Token", 1));
        Assert.Equal(SettingCellState.Set, State("Token", 2));
    }

    [Fact]
    public void Matrix_reads_the_library_by_key_and_by_token()
    {
        var library = new SettingsLibrary("Production", SettingsMatrix.ReadLibrary("Name\tValue\nDb\tServer=sql\nBook.Key\t********\nTypo\t1").Entries);
        var matrix = Matrix("""{ "Book": { "Key": "" }, "Conn": "a" }""", [("Production", """{ "Conn": "#{Db}#;x" }""")], library);
        Assert.Equal("Production Library", matrix.Columns[2]);
        Assert.Equal(new SettingCell(SettingCellState.Set, "Server=sql;x"), matrix.Rows.Single(r => r.Key == "Conn").Cells[2]);
        Assert.False(matrix.Rows.Single(r => r.Key == "Conn").HasProblem);
        Assert.Equal(new SettingCell(SettingCellState.Set, SettingsMatrix.Secret), matrix.Rows.Single(r => r.Key == "Book:Key").Cells[2]);
        Assert.Equal(SettingCellState.Unused, matrix.Rows.Single(r => r.Key == "Typo").Cells[2].State);
    }

    [Theory]
    [InlineData("""{ "id": 3, "variables": { "A": { "value": "1" }, "B": { "isSecret": true, "value": null } } }""")]
    [InlineData("A=1\nB=***")]
    [InlineData("A\t1\nB\t***")]
    public void Library_formats(string text) =>
        Assert.Equal([new SettingEntry("A", "1"), new SettingEntry("B", SettingsMatrix.Secret)], SettingsMatrix.ReadLibrary(text).Entries);

    [Fact]
    public async Task Matrix_tool_masks_secrets_also_in_the_csv()
    {
        var host = TestHost.Memory();
        var vm = new SettingsMatrixViewModel(host);
        vm.Load("x", """{ "Db": "Server=a;Password=hunter2222;", "Mail": { "Password": "correct-horse-99" }, "F": "=1+1" }""", []);
        await vm.CopyCsvCommand.ExecuteAsync(null);
        var csv = await host.Clipboard.GetTextAsync();
        Assert.DoesNotContain("hunter2222", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("correct-horse-99", csv, StringComparison.Ordinal);
        Assert.Contains("\"'=1+1\"", csv, StringComparison.Ordinal);
        vm.ShowSecrets = true;
        Assert.Contains(vm.Rows, r => r.Cells[0].Text == "correct-horse-99");
        vm.LoadExample();
        Assert.Contains(vm.Rows, r => r.HasProblem);
    }

    private const string Trace = """
        System.InvalidOperationException: Can't close (order 7)
         ---> System.Collections.Generic.KeyNotFoundException: No 'EUR'
           at System.Collections.Generic.Dictionary`2.get_Item(TKey key)
           at Shop.Prices.<>c__DisplayClass3_0.<Total>b__0(Line line) in C:\src\shop\Orders\Prices.cs:line 27
           --- End of inner exception stack trace ---
           at Shop.Orders.OrderService.<CloseAsync>d__4.MoveNext() in C:\src\shop\Orders\OrderService.cs:line 58
        --- End of stack trace from previous location ---
           at System.Runtime.CompilerServices.TaskAwaiter.HandleNonSuccessAndDebuggerNotification(Task task)
           at Shop.Repo`1..ctor(System.String name, System.Threading.CancellationToken ct)
           at Program.<<Main>$>g__Run|0_1(String[] args) in /src/shop/Program.cs:line 3
        """;

    [Fact]
    public void Stack_trace_names_are_the_ones_in_the_source()
    {
        var errors = StackTraceParser.Parse(Trace);
        Assert.Equal(["InvalidOperationException", "KeyNotFoundException"], errors.Select(e => e.ShortType));
        Assert.Equal("Can't close (order 7)", errors[0].Message);
        Assert.Equal(["OrderService.CloseAsync(...)", "Repo.new Repo(String name, CancellationToken ct)", "Program.Main.Run(String[] args)"], errors[0].Frames.Select(f => f.Call));
        Assert.Equal(58, errors[0].Frames[0].Line);
        Assert.Equal("Prices.Total, lambda", errors[1].Frames[1].Call);
        Assert.True(errors[1].Frames[0].IsFramework);
        Assert.False(errors[1].Frames[1].IsFramework);
        var clean = StackTraceParser.ToText(errors, onlyMine: true);
        Assert.Contains("Caused by System.Collections.Generic.KeyNotFoundException", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("TaskAwaiter", clean, StringComparison.Ordinal);
    }

    [Fact]
    public void Stack_trace_from_a_json_string_and_in_portuguese()
    {
        var json = Trace.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
        Assert.Equal(StackTraceParser.ToText(StackTraceParser.Parse(Trace), false), StackTraceParser.ToText(StackTraceParser.Parse(json), false));
        var frame = StackTraceParser.Parse("System.Exception: x\r\n   em Loja.Pedido.Fechar(Int32 id) na C:\\a\\Pedido.cs:linha 5\r\n   em Loja.Pedido.Abrir() em C:\\a\\Pedido.cs:linha 9")[0].Frames;
        Assert.Equal(9, frame[^1].Line);
    }

    [Theory]
    [InlineData(Trace, "stack-trace")]
    [InlineData("meet me at the shop (5 pm)\nor at home (later)", "text-tools")]
    public void Paste_anything_knows_a_stack_trace(string text, string tool) => Assert.Equal(tool, ContentDetector.Detect(text)[0].ToolId);

    [Fact]
    public void Trace_paths_from_another_machine_find_the_file_here()
    {
        string[] files = ["/ws/shop/Orders/Prices.cs", "/ws/other/Prices.cs", "/ws/a/Same.cs", "/ws/b/Same.cs"];
        Assert.Equal(files[0], StackTraceParser.Match(@"C:\src\shop\Orders\Prices.cs", files));
        Assert.Null(StackTraceParser.Match(@"C:\x\Same.cs", files));
        Assert.Null(StackTraceParser.Match(@"C:\x\None.cs", files));
    }

    [Fact]
    public async Task Stack_trace_tool_finds_the_files_of_the_workspace()
    {
        var path = Write("shop/Orders/Prices.cs");
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_root);
        var vm = new StackTraceViewModel(host, () => []) { Input = Trace };
        await vm.LocateAsync();
        Assert.Equal(path, vm.Rows.OfType<TraceFrameViewModel>().Single(f => f.PlaceText == "Prices.cs:27").LocalPath);
        Assert.Contains("hidden", vm.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clean_finds_only_the_output_of_projects_and_deletes_it()
    {
        var token = TestContext.Current.CancellationToken;
        Write("App/App.csproj");
        Write("App/bin/Debug/a.dll", "12345");
        Write("App/obj/x.json", "1");
        Write("tools/bin/keep.exe", "1");
        var output = new BuildOutput(new GitRunner());
        var scan = await output.ScanAsync(_root, token);
        Assert.Equal(["bin", "obj"], scan.Folders.Select(f => f.Name));
        Assert.Equal(5, scan.Folders[0].Bytes);
        Assert.Null(await output.DeleteAsync(scan.Folders[0], token));
        Assert.False(Directory.Exists(scan.Folders[0].Path));
        Assert.True(File.Exists(Path.Combine(_root, "tools/bin/keep.exe")));

        File.Delete(Path.Combine(_root, "App/App.csproj"));
        Assert.NotNull(await output.DeleteAsync(scan.Folders[1], token));
        Assert.True(Directory.Exists(scan.Folders[1].Path));
    }

    [Fact]
    public async Task Clean_leaves_a_bin_with_files_git_keeps()
    {
        var token = TestContext.Current.CancellationToken;
        Write("App/App.csproj");
        Write("App/bin/lib.dll", "1");
        var git = new GitRunner();
        await git.RunAsync(_root, ["init", "-q"], TimeSpan.FromSeconds(20), token);
        await git.RunAsync(_root, ["add", "-f", "App/bin/lib.dll"], TimeSpan.FromSeconds(20), token);
        var scan = await new BuildOutput(git).ScanAsync(_root, token);
        Assert.Empty(scan.Folders);
        Assert.Single(scan.KeptByGit);
    }
}
