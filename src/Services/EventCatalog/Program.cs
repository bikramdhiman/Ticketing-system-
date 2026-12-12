using Microsoft.EntityFrameworkCore;
using Ticketing.EventCatalog.Data;
using Ticketing.EventCatalog.Features;
using Ticketing.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("event-catalog");

builder.Services.AddDbContext<CatalogDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("Catalog")));
builder.Services.AddMediatR(config => config.RegisterServicesFromAssemblyContaining<Program>());

var app = builder.Build();

// Convenient on a laptop. In production, migrations run as their own deployment step,
// so that several instances starting together do not change the schema at once.
if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
    await db.Database.MigrateAsync();
    await CatalogSeeder.SeedAsync(db);
}

app.MapEventEndpoints();
app.MapServiceDefaults();

app.Run();
