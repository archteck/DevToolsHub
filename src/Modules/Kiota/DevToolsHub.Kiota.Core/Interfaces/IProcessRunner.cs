namespace DevToolsHub.Kiota.Core.Interfaces;

public interface IProcessRunner
{
    Task<ProcessExecutionResult> ExecuteAsync(string file, CancellationToken ct = default, params string[] args);
}
