using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using Ticketing.Booking.Data;
using Ticketing.Booking.Features;
using Ticketing.Booking.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<BookingDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("Booking")));

// One shared connection for the whole app; it is thread-safe and expensive to create.
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(builder.Configuration.GetConnectionString("Redis")!));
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
builder.Services.AddHealthChecks();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<BookingDbContext>().Database.MigrateAsync();
}

app.MapBookingEndpoints();
app.MapHealthChecks("/health");

app.Run();
