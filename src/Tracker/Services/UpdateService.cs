using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Tracker.Services;

/// <summary>Contents of wwwroot/version.json, written by build.sh on every deploy.</summary>
public sealed record VersionInfo(string? Commit);

/// <summary>
/// Notices when a newer version has been deployed while this tab stays open (people keep it open
/// for reminders). The checking itself runs in tracker.js on a Web Worker timer (every 2 minutes and
/// whenever the user switches tabs), because Chrome pauses .NET/page timers in background tabs.
/// tracker.js reloads a hidden tab by itself and calls <see cref="OnNewVersion"/> to show the banner.
/// Does nothing in local development, where there's no version.json.
/// </summary>
public sealed class UpdateService(NavigationManager navigation, IJSRuntime js, ILogger<UpdateService> logger)
    : IDisposable
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(2);

    private DotNetObjectReference<UpdateService>? _self;

    public event Action? Changed;

    /// <summary>The commit this running app was built from, or null if unknown (e.g. no git info).</summary>
    public string? RunningCommit { get; } = ReadRunningCommit();

    public bool UpdateAvailable { get; private set; }

    /// <summary>True when the user pressed "Later" for the update currently on offer.</summary>
    public bool Dismissed { get; private set; }

    public async Task StartAsync()
    {
        if (RunningCommit is null || _self is not null)
        {
            return;
        }

        try
        {
            _self = DotNetObjectReference.Create(this);
            await js.InvokeAsync<bool>("tracker.updates.watch", _self, RunningCommit, (int)CheckInterval.TotalSeconds);
        }
        catch (JSException ex)
        {
            logger.LogWarning(ex, "Update checks could not start.");
        }
    }

    /// <summary>Called from tracker.js when version.json names a different commit.</summary>
    [JSInvokable]
    public void OnNewVersion(string deployedCommit)
    {
        if (UpdateAvailable || !IsNewDeployment(RunningCommit, deployedCommit))
        {
            return;
        }

        UpdateAvailable = true;
        Dismissed = false;
        Changed?.Invoke();
    }

    public void Dismiss()
    {
        Dismissed = true;
        Changed?.Invoke();
    }

    /// <summary>Reloads the page from the server; saved data lives in the browser and is kept.</summary>
    public void Reload() => navigation.Refresh(forceReload: true);

    /// <summary>True when the deployed commit is known and differs from the one this app was built from.</summary>
    public static bool IsNewDeployment(string? runningCommit, string? deployedCommit) =>
        !string.IsNullOrWhiteSpace(runningCommit)
        && !string.IsNullOrWhiteSpace(deployedCommit)
        && !string.Equals(deployedCommit, "unknown", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(runningCommit, deployedCommit, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads "1.0.0+&lt;commit&gt;" from the assembly's informational version.</summary>
    public static string? CommitFromInformationalVersion(string? informationalVersion)
    {
        var plus = informationalVersion?.IndexOf('+') ?? -1;
        if (plus < 0)
        {
            return null;
        }

        var commit = informationalVersion![(plus + 1)..].Trim();
        return commit.Length == 0 || commit.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? null : commit;
    }

    private static string? ReadRunningCommit() =>
        CommitFromInformationalVersion(typeof(UpdateService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    public void Dispose() => _self?.Dispose();
}
