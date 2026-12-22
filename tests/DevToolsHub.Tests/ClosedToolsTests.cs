using System.Runtime.CompilerServices;
using DevToolsHub.Abstractions;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>A closed tool lets go of its memory and stops working, and following a log stays cheap.</summary>
public sealed class ClosedToolsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-closed").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task A_closed_tool_can_be_collected()
    {
        var host = TestHost.Memory();
        var closed = ModuleCatalog.All.Select(m => (m.Id, Tool: OpenAndClose(m, host))).ToList();
        for (var i = 0; i < 100 && closed.Exists(c => c.Tool.IsAlive); i++)
        {
            // Some tools ask a program for its version when they are made: the answer may still be on its way.
            await Task.Delay(50, TestContext.Current.CancellationToken);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.Empty(closed.Where(c => c.Tool.IsAlive).Select(c => c.Id));
        GC.KeepAlive(host);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndClose(IToolModule module, Services.ToolHost host)
    {
        using var scope = new ScopedWorkspace(host.Workspace);
        var tool = module.CreateViewModel(host.WithWorkspace(scope));
        (tool as IDisposable)?.Dispose();
        return new WeakReference(tool);
    }

    [Fact]
    public async Task A_closed_log_viewer_stops_following()
    {
        var path = Path.Combine(_dir, "api.clef");
        await File.WriteAllTextAsync(path, Line(0), TestContext.Current.CancellationToken);
        var vm = new JsonLogsViewModel(TestHost.Memory()) { FollowInterval = TimeSpan.FromMilliseconds(20) };
        await vm.OpenFilesAsync([path]);
        var appended = 0;
        vm.EntriesAppended += (_, _) => appended++;
        vm.Follow = true;
        await File.AppendAllTextAsync(path, Line(1), TestContext.Current.CancellationToken);
        for (var i = 0; i < 200 && (vm.Entries.Count < 2 || appended == 0); i++)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        Assert.Equal(2, vm.Entries.Count);
        vm.Dispose();
        await File.AppendAllTextAsync(path, Line(2), TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Empty(vm.Entries);
        Assert.Equal(0, await vm.PollAsync());
    }

    [Fact]
    public async Task Following_keeps_the_filter_and_drops_the_oldest_events()
    {
        var path = Path.Combine(_dir, "big.clef");
        await File.WriteAllTextAsync(path, string.Concat(Enumerable.Range(0, 10).Select(Line)), TestContext.Current.CancellationToken);
        var vm = new JsonLogsViewModel(TestHost.Memory()) { MaxFollowedEvents = 20 };
        await vm.OpenFilesAsync([path]);
        vm.Levels.Single(l => l.Level == LogLevel.Information).IsChecked = false;
        vm.Search = "event";
        Assert.Equal(["event 0", "event 3", "event 6", "event 9"], vm.Entries.Select(e => e.Message));

        // A stack trace joins event 9, and event 10 (hidden) and 12 come after it, once.
        await File.AppendAllTextAsync(path, "System.Exception: boom\n" + Line(10) + Line(11) + Line(12), TestContext.Current.CancellationToken);
        Assert.Equal(3, await vm.PollAsync());
        Assert.Equal(["event 0", "event 3", "event 6", "event 9", "event 12"], vm.Entries.Select(e => e.Message));
        Assert.Equal("System.Exception: boom", vm.Entries[3].Exception);
        Assert.Equal(5, vm.Levels.Single(l => l.Level == LogLevel.Error).Count);

        // An unfinished line shows, and isn't there twice when its end comes.
        await File.AppendAllTextAsync(path, Line(15).TrimEnd('\n'), TestContext.Current.CancellationToken);
        await vm.PollAsync();
        Assert.Equal("event 15", vm.Entries[^1].Message);
        await File.AppendAllTextAsync(path, "\n" + Line(18), TestContext.Current.CancellationToken);
        await vm.PollAsync();
        Assert.Equal(["event 12", "event 15", "event 18"], vm.Entries.TakeLast(3).Select(e => e.Message));

        // 15 events so far; 10 more pass the limit of 20: 5 too many, and a tenth of the limit with them.
        await File.AppendAllTextAsync(path, string.Concat(Enumerable.Range(20, 10).Select(Line)), TestContext.Current.CancellationToken);
        Assert.Equal(10, await vm.PollAsync());
        Assert.Equal("event 9", vm.Entries[0].Message);
        Assert.Equal("event 27", vm.Entries[^1].Message);
        Assert.StartsWith("18 events", vm.Summary, StringComparison.Ordinal);
        Assert.Contains("the oldest 7 left the list", vm.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closing_the_package_client_stops_its_requests()
    {
        using var handler = new NeverAnswers();
        var client = new NuGetClient(handler);
        var feeds = new[] { new FeedSource("nuget.org", "https://api.nuget.org/v3/index.json", null) };
        var lookups = Enumerable.Range(0, 10).Select(i => client.GetPackageAsync($"Bookstore.{i}", feeds)).ToList();
        client.Dispose();
        await Task.WhenAll(lookups.Select(async l =>
        {
            try
            {
                Assert.Null((await l).Info);
            }
            catch (OperationCanceledException)
            {
                // Stopped before it was sent.
            }
        })).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    private static string Line(int i) =>
        $$"""{"@t":"2026-12-22T10:00:{{i:00}}Z","@l":"{{(i % 3 == 0 ? "Error" : "Information")}}","@mt":"event {{i}}"}""" + "\n";

    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }
    }
}
