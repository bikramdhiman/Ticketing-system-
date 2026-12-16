using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Ticketing.ServiceDefaults;

public static class Observability
{
    public static WebApplicationBuilder AddServiceDefaults(this WebApplicationBuilder builder, string serviceName)
    {
        // Structured logs: one JSON object per line, with every {Placeholder} as a field of its own and the
        // trace id, so a log line can be matched to its trace. Set Logging:Json to false for plain text.
        if (builder.Configuration.GetValue("Logging:Json", true))
            builder.Logging.AddJsonConsole(json => json.IncludeScopes = true);

        var telemetry = builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation(http => http.Filter = context => !IsProbe(context.Request.Path))
                .AddHttpClientInstrumentation()
                .AddSqlClientInstrumentation()
                .AddSource("MassTransit")
                .AddSource("Experimental.Microsoft.Extensions.AI") // one span per call to the language model
                .AddProcessor(new DropBackgroundQueries()))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddMeter("MassTransit", TicketingMetrics.MeterName)
                .AddPrometheusExporter());

        // Traces are only sent somewhere when told where, as `dotnet run` is by launchSettings.json.
        if (!string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            telemetry.WithTracing(tracing => tracing.AddOtlpExporter());

        builder.Services.AddSingleton<TicketingMetrics>();
        builder.Services.AddHealthChecks();
        return builder;
    }

    /// <summary>/health says the service is up; /metrics is what Prometheus would read.</summary>
    public static WebApplication MapServiceDefaults(this WebApplication app)
    {
        app.MapHealthChecks("/health");
        app.MapPrometheusScrapingEndpoint("/metrics");
        return app;
    }

    private static bool IsProbe(PathString path) =>
        path.StartsWithSegments("/health") || path.StartsWithSegments("/metrics");

    /// <summary>
    /// The outbox and the expiry sweeper ask the database for work every few seconds. Those queries belong to
    /// no request, and would bury the traces worth reading.
    /// </summary>
    private sealed class DropBackgroundQueries : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity activity)
        {
            if (activity.Parent is null && activity.ParentSpanId == default
                && activity.Source.Name.Contains("SqlClient", StringComparison.Ordinal))
                activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
        }
    }
}
