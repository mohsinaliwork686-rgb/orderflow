using Orderflow.DeadLetters;
using Orderflow.Messaging;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddServiceBus(builder.Configuration);
builder.Services.AddSingleton<DeadLetterQueues>();
builder.Services.AddRazorPages();

var app = builder.Build();

app.UseStaticFiles();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapRazorPages();

app.Run();
