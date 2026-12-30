namespace Orderflow.Chaos;

/// <summary>
/// Kills a service every few seconds, and starts it again a moment later. The sequence is random, but every service gets
/// its turn before one is killed again, so a short run can't leave one of them nearly untouched.
/// </summary>
public sealed class Killer(Compose compose, int seed)
{
    public Dictionary<string, int> Kills { get; } = Compose.Services.ToDictionary(service => service, _ => 0);

    public async Task RunAsync(CancellationToken stop)
    {
        var random = new Random(seed);
        var round = Compose.Services.ToArray();
        while (true)
        {
            random.Shuffle(round);
            foreach (var service in round)
            {
                await Task.Delay(random.Next(1500, 4000), stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (stop.IsCancellationRequested)
                {
                    return;
                }

                await compose.KillAsync(service);
                Kills[service]++;
                await Task.Delay(random.Next(1500), CancellationToken.None);
                await compose.StartAgainAsync(service);
            }
        }
    }
}
