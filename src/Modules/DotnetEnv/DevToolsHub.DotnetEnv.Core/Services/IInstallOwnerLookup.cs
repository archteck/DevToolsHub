using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>Asks the system what installed an SDK or runtime folder. Null when nothing claims it.</summary>
public interface IInstallOwnerLookup
{
    InstallOwner? Find(RemovalTarget target);
}
