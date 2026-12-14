using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Microsoft.JSInterop;
using Tracker.Serialization;

namespace Tracker.Services;

/// <summary>Contents of wwwroot/version.json, written by build.sh on every deploy.</summary>
public sealed record VersionInfo(string? Commit);

/// <summary>
/// Notices when a newer version has been deployed while this tab stays open (people keep it open
/// for reminders), so the app can offer a refresh. Compares the commit this app was built from
/// with the commit in version.json. Does nothing in local development, where there's no version.json.
/// </summary>
public sealed class UpdateService(HttpClient http, NavigationManager navigation, IJSRuntime js, TimeProvider clock, ILogger<UpdateService> logger)
    : IDisposable
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(30);

    private CancellationTokenSource? _loop;

    public event Action? Changed;

    /// <summary>The commit this running app was built from, or null if unknown (e.g. no git info).</summary>
    public string? RunningCommit { get; } = ReadRunningCommit();

    public bool UpdateAvailable { get; private set; }

    /// <summary>True when the user pressed "Later" for the update currently on offer.</summary>
    public bool Dismissed { get; private set; }

    public void Start()
    {
        if (RunningCommit is null || _loop is not null)
        {
            return;
        }

        _loop = new CancellationTokenSource();
        _ = RunAsync(_loop.Token);
    }

    public async Task CheckAsync()
    {
        try
        {
            var url = new Uri(new Uri(navigation.BaseUri), $"version.json?t={clock.GetUtcNow().ToUnixTimeMilliseconds()}");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
            using var response = await http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            var info = JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(), AppJsonContext.Default.VersionInfo);
            if (!UpdateAvailable && IsNewDeployment(RunningCommit, info?.Commit))
            {
                UpdateAvailable = true;
                Changed?.Invoke();

                // Reload by itself when that can't interrupt anyone (tab in the background, nothing being
                // typed). If the tab is in front, the banner shows and tracker.js reloads once it's hidden.
                await js.InvokeAsync<bool>("tracker.updates.autoReload", info!.Commit);
            }
            else if (UpdateAvailable && Dismissed)
            {
                // "Later" hides the banner until the next check, then it comes back.
                Dismissed = false;
                Changed?.Invoke();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or JSException)
        {
            // Offline, or not deployed with a version file (e.g. local dev): just try again later.
            logger.LogDebug(ex, "Update check skipped.");
        }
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

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(FirstCheck, clock, cancellationToken);
            await CheckAsync();

            using var timer = new PeriodicTimer(CheckInterval, clock);
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await CheckAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        _loop?.Cancel();
        _loop?.Dispose();
    }
}
