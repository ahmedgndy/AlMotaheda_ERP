using System.Diagnostics;
using Microsoft.AspNetCore.HttpLogging;

namespace AlMotaheda.Api.Infrastructure.Logging;

/// <summary>
/// Logs every HTTP request as one structured entry (method, path, status code, duration).
/// </summary>
/// <remarks>
/// Logging uses the built-in .NET providers, configured in the "Logging" section of appsettings:
/// readable single-line text locally, one JSON object per line in Production.
/// Trace and span ids are attached to every entry automatically, so all logs of one request can be correlated
/// with the <c>traceId</c> returned in error responses.
/// </remarks>
internal static class RequestLoggingSetup
{
    public static IServiceCollection AddRequestLogging(this IServiceCollection services)
    {
        services.AddHttpLogging(options =>
        {
            // Never log headers, query strings, or bodies.
            // They can hold access tokens, personal data, or uploaded file content.
            options.LoggingFields =
                HttpLoggingFields.RequestMethod
                | HttpLoggingFields.RequestPath
                | HttpLoggingFields.ResponseStatusCode
                | HttpLoggingFields.Duration;

            // One log entry per request instead of separate request and response entries.
            options.CombineLogs = true;
        });

        return services;
    }

    public static WebApplication UseRequestLogging(this WebApplication app)
    {
        app.UseHttpLogging();
        app.UseMiddleware<SlowRequestLogging>();
        return app;
    }
}

/// <summary>
/// A warning for every request slower than <c>Monitoring:SlowRequestMs</c> (default 1000 ms), with the route template
/// (<c>/api/projects/{projectId}/expenses</c>), never the path's ids or the query string. The per-request entry above
/// stays at Information; this one is what to alert on (engineering audit 2026-12-13).
/// </summary>
internal sealed partial class SlowRequestLogging(RequestDelegate next, ILogger<SlowRequestLogging> logger, IConfiguration configuration)
{
    public const string Setting = "Monitoring:SlowRequestMs";
    private readonly long _thresholdMs = configuration.GetValue(Setting, 1_000L);

    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (elapsed >= _thresholdMs)
            {
                var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(no endpoint)";
                SlowRequest(logger, context.Request.Method, route, context.Response.StatusCode, elapsed);
            }
        }
    }

    [LoggerMessage(EventId = 9001, Level = LogLevel.Warning, Message = "Slow request: {Method} {Route} answered {StatusCode} in {ElapsedMs} ms")]
    private static partial void SlowRequest(ILogger logger, string method, string route, int statusCode, long elapsedMs);
}
