using MassTransit;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using Ticketing.Booking.Data;
using Ticketing.Booking.Features;
using Ticketing.Booking.Infrastructure;
using Ticketing.Booking.Realtime;
using Ticketing.Booking.Sagas;
using Ticketing.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("booking").AddTicketingAuthentication();

builder.Services.AddDbContext<BookingDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("Booking")));

// One shared connection for the whole app; it is thread-safe and expensive to create.
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
{
    var options = ConfigurationOptions.Parse(builder.Configuration.GetConnectionString("Redis")!);
    options.AbortOnConnectFail = false; // start even if Redis is down, and keep trying
    options.BacklogPolicy = BacklogPolicy.FailFast; // while it is down, fail at once instead of queueing for seconds
    return ConnectionMultiplexer.Connect(options);
});
builder.Services.AddSingleton(services => new SeatHolds(
    services.GetRequiredService<IConnectionMultiplexer>(),
    builder.Configuration["Booking:HoldKeyPrefix"] ?? "seat-hold"));

builder.Services.AddHttpClient<CatalogClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Catalog:BaseUrl"]!);
    client.Timeout = TimeSpan.FromSeconds(3); // fail fast rather than pile up requests behind a slow service
});

builder.Services.AddSingleton(builder.Configuration.GetSection("Booking").Get<BookingOptions>() ?? new BookingOptions());
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddMediatR(config => config.RegisterServicesFromAssemblyContaining<Program>());
builder.Services.AddHostedService<ExpirySweeper>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<ISeatNotifier, SignalRSeatNotifier>();

builder.Services.AddMassTransit(bus =>
{
    bus.SetKebabCaseEndpointNameFormatter();

    bus.AddSagaStateMachine<BookingSaga, BookingState>()
        .EntityFrameworkRepository(repository =>
        {
            repository.ExistingDbContext<BookingDbContext>();
            repository.UseSqlServer();
        });

    bus.AddConsumer<IssueTicketsConsumer>();
    bus.AddConsumer<CloseReservationConsumer>();

    // Outgoing messages are written to a table in the same transaction as the data, then delivered.
    bus.AddEntityFrameworkOutbox<BookingDbContext>(outbox =>
    {
        outbox.UseSqlServer();
        outbox.UseBusOutbox();
        outbox.QueryDelay = TimeSpan.FromSeconds(1);
    });

    // The same for receivers, plus an inbox that remembers which messages were already handled.
    bus.AddConfigureEndpointsCallback((context, _, endpoint) =>
    {
        // A lost race (unique index, RowVersion) is retried and then sees what the winner did.
        endpoint.UseMessageRetry(retry => retry.Intervals(100, 500, 2000));
        endpoint.UseEntityFrameworkOutbox<BookingDbContext>(context);
    });

    bus.UsingRabbitMq((context, rabbit) =>
    {
        rabbit.Host(new Uri(builder.Configuration.GetConnectionString("RabbitMq")!));
        rabbit.ConfigureEndpoints(context);
    });
});

var app = builder.Build();

// Connect now, not on the first request: a burst hitting a cold service would block every thread on the connect.
app.Services.GetRequiredService<IConnectionMultiplexer>();

if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<BookingDbContext>().Database.MigrateAsync();
}

app.UseAuthentication();
app.UseAuthorization();
app.MapBookingEndpoints();
app.MapHub<SeatsHub>(SeatsHub.Path);
app.MapServiceDefaults();

app.Run();
