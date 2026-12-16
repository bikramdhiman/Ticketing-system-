using Microsoft.AspNetCore.Mvc;
using Ticketing.FakePsp;
using Ticketing.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("fake-psp");
builder.Services.AddSingleton(new PspStore(
    builder.Configuration.GetSection("Psp").Get<PspBehaviour>() ?? new PspBehaviour()));
builder.Services.AddHttpClient(Webhooks.ClientName);
builder.Services.AddSingleton<Webhooks>();

var app = builder.Build();

app.MapPost("/charges", async (
    ChargeRequest request, [FromHeader(Name = "Idempotency-Key")] string? key, PspStore psp, Webhooks webhooks) =>
{
    if (string.IsNullOrWhiteSpace(key))
        return Results.Problem("The Idempotency-Key header is required.", statusCode: 400);

    var behaviour = psp.Behaviour;
    if (PspBehaviour.Happens(behaviour.ErrorRate))
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    if (psp.ChargeOnce(key, request) is not var (charge, isNew))
        return Results.Problem("This Idempotency-Key was used for a different request.", statusCode: 422);

    if (isNew)
        webhooks.Send(charge, behaviour);

    // Slow after charging, not before: a caller that gives up has still been charged.
    await Task.Delay(behaviour.LatencyMs);

    return isNew && PspBehaviour.Happens(behaviour.LostResponseRate)
        ? Results.StatusCode(StatusCodes.Status500InternalServerError)
        : Results.Ok(charge);
});

// Asked by Payment's reconciliation: "did you ever charge for this reference?"
app.MapGet("/charges/by-reference/{reference}", (string reference, PspStore psp) =>
    PspBehaviour.Happens(psp.Behaviour.ErrorRate)
        ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
        : psp.Charges.FirstOrDefault(c => c.Reference == reference) is { } charge
            ? Results.Ok(charge)
            : Results.NotFound());

app.MapPost("/refunds", (
    RefundRequest request, [FromHeader(Name = "Idempotency-Key")] string? key, PspStore psp) =>
{
    if (string.IsNullOrWhiteSpace(key))
        return Results.Problem("The Idempotency-Key header is required.", statusCode: 400);
    if (PspBehaviour.Happens(psp.Behaviour.ErrorRate))
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    return psp.RefundOnce(key, request.ChargeId) is { } refund
        ? Results.Ok(refund)
        : Results.Problem("No successful charge with that id.", statusCode: 422);
});

// For looking at and steering the simulator; a real provider has nothing like these.
app.MapGet("/charges", (PspStore psp) => psp.Charges);
app.MapGet("/refunds", (PspStore psp) => psp.Refunds);
app.MapPut("/behaviour", (PspBehaviour behaviour, PspStore psp) => psp.Behaviour = behaviour);
app.MapServiceDefaults();

app.Run();
