using System.Diagnostics;

using Xunit;

namespace Orderflow.Testing;

public static class Wait
{
    /// <summary>Looks again and again until it is true, and fails the test if that takes too long.</summary>
    public static async Task UntilAsync(string what, Func<Task<bool>> isTrue, int seconds = 15)
    {
        var waited = Stopwatch.StartNew();
        while (!await isTrue())
        {
            if (waited.Elapsed > TimeSpan.FromSeconds(seconds))
            {
                throw new TimeoutException($"Waited {seconds} seconds, and still not: {what}.");
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
