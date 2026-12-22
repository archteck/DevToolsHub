using DevToolsHub.Abstractions;
using DevToolsHub.Collector.UI.ViewModels;

namespace DevToolsHub.Collector.UI;

public sealed class CollectorModule : IToolModule
{
    public string Id => "test-coverage";

    public string Title => "Test coverage";

    public string Description => "Run the tests of a solution with coverage and open the HTML report, with the trend of each project";

    public ToolGroup Group => ToolGroup.BuildAndDiagnose;

    public string Icon => "Coverage";

    public IReadOnlyList<string> Keywords { get; } =
        ["coverage", "coverlet", "reportgenerator", "tests", "cobertura", "report", "collector"];

    public object CreateViewModel(IToolHost host) => new CollectorViewModel(host);
}
