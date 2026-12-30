using System.Diagnostics;

namespace Orderflow.Chaos;

/// <summary>Everything in Docker, under a name of its own, so it never touches what "docker compose up" has stored.</summary>
public sealed class Compose(string folder, bool safeguards) : IAsyncDisposable
{
    private const string Project = "orderflow-chaos";

    public static readonly string[] Services = ["orders", "payments", "stock"];

    public async Task StartAsync()
    {
        await ComposeAsync("down", "--volumes", "--remove-orphans");
        await ComposeAsync(["up", "--build", "--detach", "postgres", "servicebus", .. Services]);
    }

    /// <summary>SIGKILL: no goodbye, and no chance to finish anything.</summary>
    public Task KillAsync(string service) => DockerAsync("kill", $"{Project}-{service}-1");

    public Task StartAgainAsync(string service) => DockerAsync("start", $"{Project}-{service}-1");

    public Task<string> LogsAsync() => ComposeAsync(["logs", "--no-color", "--tail", "200", .. Services]);

    public async ValueTask DisposeAsync() => await ComposeAsync("down", "--volumes");

    private Task<string> ComposeAsync(params string[] arguments) => DockerAsync([
        "compose",
        "--project-name", Project,
        "--file", Path.Combine(folder, "compose.yaml"),
        "--file", Path.Combine(folder, "chaos", "compose.yaml"),
        .. arguments,
    ]);

    private async Task<string> DockerAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo("docker", arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["SAFEGUARDS"] = safeguards ? "true" : "false";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("docker didn't start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 0
            ? await output
            : throw new InvalidOperationException($"docker {string.Join(' ', arguments)} failed:\n{await errors}");
    }
}
