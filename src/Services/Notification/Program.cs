using MassTransit;
using StackExchange.Redis;
using Ticketing.Notification;
using Ticketing.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("notification");

builder.Services.AddSingleton<IConnectionMultiplexer>(services =>
{
    var options = ConfigurationOptions.Parse(
        services.GetRequiredService<IConfiguration>().GetConnectionString("Redis")!);
    options.AbortOnConnectFail = false;
    return ConnectionMultiplexer.Connect(options);
});

builder.Services.AddMassTransit(bus =>
{
    bus.SetKebabCaseEndpointNameFormatter();
    bus.AddConsumer<BookingConfirmedConsumer>();
    // If the mail server is down: try again, then park the message in booking-confirmed_error.
    bus.AddConfigureEndpointsCallback((_, _, endpoint) =>
        endpoint.UseMessageRetry(retry => retry.Intervals(500, 2000, 5000)));
    bus.UsingRabbitMq((context, rabbit) =>
    {
        rabbit.Host(new Uri(builder.Configuration.GetConnectionString("RabbitMq")!));
        rabbit.ConfigureEndpoints(context);
    });
});

var app = builder.Build();
app.Services.GetRequiredService<IConnectionMultiplexer>(); // connect now, not while handling the first message
app.MapServiceDefaults();

app.Run();
