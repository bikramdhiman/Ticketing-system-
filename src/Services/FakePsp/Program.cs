using Microsoft.AspNetCore.Mvc;
using Ticketing.FakePsp;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(new PspStore(
    builder.Configuration.GetSection("Psp").Get<PspBehaviour>() ?? new PspBehaviour()));
builder.Services.AddHealthChecks();

var app = builder.Build();

app.MapPost("/charges", async (
    ChargeRequest request, [FromHeader(Name = "Idempotency-Key")] string? key, PspStore psp) =>
{
    if (string.IsNullOrWhiteSpace(key))
        return Results.Problem("The Idempotency-Key header is required.", statusCode: 400);

    var behaviour = psp.Behaviour;
    if (PspBehaviour.Happens(behaviour.ErrorRate))
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    if (psp.ChargeOnce(key, request) is not var (charge, isNew))
        return Results.Problem("This Idempotency-Key was used for a different request.", statusCode: 422);

    // Slow after charging, not before: a caller that gives up has still been charged.
    await Task.Delay(behaviour.LatencyMs);

    return isNew && PspBehaviour.Happens(behaviour.LostResponseRate)
        ? Results.StatusCode(StatusCodes.Status500InternalServerError)
        : Results.Ok(charge);
});

// For looking at and steering the simulator; a real provider has nothing like these.
app.MapGet("/charges", (PspStore psp) => psp.Charges);
app.MapPut("/behaviour", (PspBehaviour behaviour, PspStore psp) => psp.Behaviour = behaviour);
app.MapHealthChecks("/health");

app.Run();
