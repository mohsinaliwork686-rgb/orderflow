using System.Diagnostics;
using System.Text.Json;

using Orderflow.Chaos;

if (Options.Parse(args) is not { } options)
{
    Console.Error.WriteLine(Options.Usage);
    return 2;
}

// The broker keeps a message locked for 30 seconds after its reader died. Only after that does it come again, and a
// second charge can happen as late as that.
var quiet = TimeSpan.FromSeconds(40);
var longestWait = TimeSpan.FromMinutes(4);

var folder = FindRepository();
await using var compose = new Compose(folder, options.Safeguards);
Say("starting everything");
await compose.StartAsync();

using var http = new HttpClient { BaseAddress = new Uri("http://localhost:5090"), Timeout = TimeSpan.FromSeconds(5) };
await WaitUntilUpAsync(["http://localhost:5090/health", "http://localhost:5092/health", "http://localhost:5093/health"]);
var shelf = await Books.ReadShelfAsync();

var shop = new Shop(http, options.Seed);
var killer = new Killer(compose, options.Seed);
await shop.WarmUpAsync();
using var closing = new CancellationTokenSource();
Say($"{options.Rate} orders a second for {options.Seconds} seconds{(options.Kill ? ", and a kill every few seconds" : "")}");
var kills = options.Kill ? killer.RunAsync(closing.Token) : Task.CompletedTask;
closing.CancelAfter(TimeSpan.FromSeconds(options.Seconds));
await shop.OpenAsync(TimeSpan.FromSeconds(options.Seconds), options.Rate);
await kills;

Say("no more orders and no more kills; waiting for the last messages");
var (books, findings) = await SettleAsync();

var result = Result.From(options, shop, killer, books, findings);
Console.WriteLine();
Console.WriteLine(result);
foreach (var finding in findings.All.Take(10))
{
    Console.WriteLine($"  {finding}");
}

if (options.SaveTo is { } file)
{
    await File.WriteAllTextAsync(file, JsonSerializer.Serialize(result, Result.Json) + "\n");
}

var passed = options.Safeguards ? !findings.All.Any() : findings.Doubled.Count > 0;
Console.WriteLine();
Console.WriteLine((options.Safeguards, passed) switch
{
    (true, true) => "Passed: nothing lost, nothing doubled, nothing wrong.",
    (true, false) => "FAILED: see above.",
    (false, true) => "Passed: without the safeguards the test does find doubled orders.",
    (false, false) => "FAILED: the safeguards were off, and the test noticed nothing. Its zeros can't be trusted.",
});
if (!passed)
{
    Console.WriteLine(await compose.LogsAsync());
}

return passed ? 0 : 1;

// Ends when all is well and nothing can come again, or when the findings have stopped changing.
async Task<(Books, Findings)> SettleAsync()
{
    var waited = Stopwatch.StartNew();
    var unchanged = Stopwatch.StartNew();
    var before = "";
    while (true)
    {
        await Task.Delay(1000);
        var now = await Books.ReadAsync();
        var found = Audit.Check(shop.Accepted, shelf, now);
        var state = $"{now.Ledger.Count} {now.Reserved.Count} {string.Join('\n', found.All)}";
        if (state != before)
        {
            before = state;
            unchanged.Restart();
        }

        var clean = !found.All.Any() && waited.Elapsed > quiet;

        // A message that fails is tried for about a minute before it is put aside.
        if (clean || unchanged.Elapsed > quiet * 2 || waited.Elapsed > longestWait)
        {
            return (now, found);
        }
    }
}

async Task WaitUntilUpAsync(string[] addresses)
{
    using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
    var waited = Stopwatch.StartNew();
    foreach (var address in addresses)
    {
        while (true)
        {
            try
            {
                using var response = await probe.GetAsync(address);
                if (response.IsSuccessStatusCode)
                {
                    break;
                }
            }
            catch (Exception error) when (error is HttpRequestException or IOException or TaskCanceledException)
            {
            }

            if (waited.Elapsed > longestWait)
            {
                throw new TimeoutException($"{address} didn't come up.");
            }

            await Task.Delay(500);
        }
    }
}

static string FindRepository()
{
    for (var folder = new DirectoryInfo(Environment.CurrentDirectory); folder is not null; folder = folder.Parent)
    {
        if (File.Exists(Path.Combine(folder.FullName, "Orderflow.slnx")))
        {
            return folder.FullName;
        }
    }

    throw new InvalidOperationException("Run this inside the orderflow repository.");
}

static void Say(string text) => Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {text}");
