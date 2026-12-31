using System.Net;

using Orderflow.Testing;

namespace Orderflow.Orders.Tests;

public sealed class StartTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Copies_that_start_together_make_the_database_once()
    {
        var database = postgres.NewDatabase();
        var copies = Enumerable.Range(0, 6).Select(_ => new OrdersApp(database)).ToList();
        try
        {
            await Task.WhenAll(copies.Select(copy => Task.Run(() => copy.Server, TestContext.Current.CancellationToken)));

            foreach (var copy in copies)
            {
                using var client = copy.CreateClient();
                using var response = await client.GetAsync("/products", TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
        }
        finally
        {
            foreach (var copy in copies)
            {
                await copy.DisposeAsync();
            }
        }
    }
}
