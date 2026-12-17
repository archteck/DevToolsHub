using DevToolsHub.Collector.Core.Models;

namespace DevToolsHub.Collector.Core.Services;

public interface IReportGeneratorService
{
    Task<string> CreateReportAsync(string? solutionPath, List<ProjectModel> testProjects,
        ReportOptions? options = null, CancellationToken cancellationToken = default);
}