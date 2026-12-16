using MassTransit;
using Microsoft.EntityFrameworkCore;
using Ticketing.Contracts;
using Ticketing.Payment.Consumers;
using Ticketing.Payment.Data;
using Ticketing.Payment.Features;
using Ticketing.Payment.Infrastructure;
using Ticketing.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("payment").AddTicketingAuthentication();

builder.Services.AddDbContext<PaymentDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("Payment")));

builder.Services.AddHttpClient<PspClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Provider:BaseUrl"]!);
    client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue("Provider:TimeoutSeconds", 5));
});

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHostedService<PaymentReconciler>();

builder.Services.AddMassTransit(bus =>
{
    bus.SetKebabCaseEndpointNameFormatter();
    bus.AddConsumer<RequestPaymentConsumer>().Endpoint(endpoint => endpoint.Name = Queues.RequestPayment);
    bus.AddConsumer<ChargePaymentConsumer>();

    bus.AddConsumer<RefundPaymentConsumer>();

    bus.AddEntityFrameworkOutbox<PaymentDbContext>(outbox =>
    {
        outbox.UseSqlServer();
        // For the webhook, which publishes from an HTTP request.
        outbox.UseBusOutbox();
        outbox.QueryDelay = TimeSpan.FromSeconds(1);
        // A webhook may settle a payment while a consumer is waiting for the provider. Read committed keeps no
        // read lock, so the webhook is not blocked; RowVersion catches the clash instead.
        outbox.IsolationLevel = System.Data.IsolationLevel.ReadCommitted;
    });

    bus.AddConfigureEndpointsCallback((context, _, endpoint) =>
    {
        // Retry wraps the outbox: each attempt is a fresh transaction. When they are used up, the message
        // moves to the queue's _error queue and the payment stays Pending.
        var delays = builder.Configuration.GetSection("Payment:RetryDelaysMs").Get<int[]>() ?? [500, 2000, 5000];
        endpoint.UseMessageRetry(retry => retry.Intervals(delays));
        endpoint.UseEntityFrameworkOutbox<PaymentDbContext>(context);
    });

    bus.UsingRabbitMq((context, rabbit) =>
    {
        rabbit.Host(new Uri(builder.Configuration.GetConnectionString("RabbitMq")!));
        rabbit.ConfigureEndpoints(context);
    });
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<PaymentDbContext>().Database.MigrateAsync();
}

app.UseAuthentication();
app.UseAuthorization();
app.MapPaymentEndpoints();
app.MapPspWebhook();
app.MapServiceDefaults();

app.Run();
