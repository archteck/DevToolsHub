using System.Collections.ObjectModel;
using NSubstitute;
using Xunit;
#pragma warning disable xUnit1051
using DevToolsHub.Collector.Core.ViewModels;
using DevToolsHub.Collector.Core.Models;
using DevToolsHub.Collector.UI.ViewModels;
using DevToolsHub.Collector.Core.Services;

namespace DevToolsHub.Tests.Collector;

public class CollectorViewModelServiceTests
{
    [Fact(DisplayName = "GenerateCoverage calls report generator and persists selection")]
    public async Task GenerateCoverage_CallsReportGeneratorAndSavesSelection()
    {
        // Arrange
        var selectionService = Substitute.For<ISelectionService>();
        var reportService = Substitute.For<IReportGeneratorService>();

        reportService.CreateReportAsync(Arg.Any<string?>(), Arg.Any<List<ProjectModel>>(), Arg.Any<ReportOptions?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var list = ci.ArgAt<List<ProjectModel>>(1);
                if (list.Count > 0)
                {
                    list[0].CoverageReportIndexPath = "/tmp/index.html";
                }
                return Task.FromResult("Success");
            });

        var vm = new CollectorViewModel(TestHost.Memory(), selectionService, reportService)
        {
            SolutionPath = "/tmp/test.sln"
        };

        var project = new ProjectModel { Name = "P", FullPath = "/tmp/p.csproj", IsTestProject = true, IsSelected = true };
        vm.TestProjects = new ObservableCollection<ProjectModel>(new[] { project });

        // Act
        await vm.GenerateCoverage();

        // Assert
        Assert.Equal("Success", vm.StatusMessage);
        selectionService.Received(1).SaveDeselectedForSolution(Arg.Is<string>(s => s == vm.SolutionPath), Arg.Any<IEnumerable<(string, IEnumerable<string>)>>());
        selectionService.Received(1).UpsertSolutionReport(Arg.Is<string>(s => s == vm.SolutionPath));
    }

    [Fact(DisplayName = "CancelOperation cancels running coverage generation")]
    public async Task CancelOperation_GenerateCoverageInProgress_SetsCanceledStatus()
    {
        var selectionService = Substitute.For<ISelectionService>();
        var reportService = Substitute.For<IReportGeneratorService>();

        reportService.CreateReportAsync(Arg.Any<string?>(), Arg.Any<List<ProjectModel>>(), Arg.Any<ReportOptions?>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                var ct = ci.ArgAt<CancellationToken>(3);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return "Success";
            });

        var vm = new CollectorViewModel(TestHost.Memory(), selectionService, reportService)
        {
            SolutionPath = "/tmp/test.sln",
            TestProjects = [new() { Name = "P", FullPath = "/tmp/p.csproj", IsTestProject = true, IsSelected = true }]
        };

        var runTask = vm.GenerateCoverage();
        await Task.Delay(100);

        vm.CancelOperation();
        await runTask;

        Assert.Equal("Operation canceled.", vm.StatusMessage);
        Assert.False(vm.IsOperationCancelable);
    }
}
#pragma warning restore xUnit1051