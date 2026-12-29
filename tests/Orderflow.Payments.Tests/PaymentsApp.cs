using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Orderflow.Payments.Data;
using Orderflow.Payments.Provider;
using Orderflow.Testing;

[assembly: AssemblyFixture(typeof(PostgresFixture))]

namespace Orderflow.Payments.Tests;

/// <summary>The service and the provider, each with its own database.</summary>
public sealed class PaymentsApp(string payments, string provider)
    : ServiceApp<Program, PaymentsDbContext>(("Payments", payments), ("Provider", provider))
{
    public IPaymentProvider Provider => Services.GetRequiredService<IPaymentProvider>();

    public LedgerDbContext Ledger() => Services.GetRequiredService<IDbContextFactory<LedgerDbContext>>().CreateDbContext();

    /// <summary>What the provider has done for this order, in that sequence. This is where a doubled charge would show.</summary>
    public async Task<List<(LedgerEntryKind Kind, long AmountCents)>> BooksAsync(Guid orderId)
    {
        await using var ledger = Ledger();
        var entries = await ledger.Entries.Where(e => e.OrderId == orderId).OrderBy(e => e.Id).ToListAsync(TestContext.Current.CancellationToken);
        return entries.ConvertAll(e => (e.Kind, e.AmountCents));
    }

    public async Task<Payment?> PaymentAsync(Guid orderId)
    {
        await using var db = Db();
        return await db.Payments.SingleOrDefaultAsync(p => p.OrderId == orderId, TestContext.Current.CancellationToken);
    }
}

public static class PaymentsAppSetup
{
    public static PaymentsApp NewApp(this PostgresFixture postgres)
    {
        var app = new PaymentsApp(postgres.NewDatabase(), postgres.NewDatabase());
        _ = app.Server;
        return app;
    }
}
