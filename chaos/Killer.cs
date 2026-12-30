namespace Orderflow.Chaos;

/// <summary>Kills a random service every few seconds, and starts it again a moment later.</summary>
public sealed class Killer(Compose compose, int seed)
{
    public Dictionary<string, int> Kills { get; } = Compose.Services.ToDictionary(service => service, _ => 0);

    public async Task RunAsync(CancellationToken stop)
    {
        var random = new Random(seed);
        while (true)
        {
            await Task.Delay(random.Next(1500, 4000), stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (stop.IsCancellationRequested)
            {
                return;
            }

            var service = Compose.Services[random.Next(Compose.Services.Length)];
            await compose.KillAsync(service);
            Kills[service]++;
            await Task.Delay(random.Next(1500), CancellationToken.None);
            await compose.StartAgainAsync(service);
        }
    }
}
