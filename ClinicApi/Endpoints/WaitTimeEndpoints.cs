using ClinicApi.Data;
using ClinicApi.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.Endpoints;

/// <summary>
/// In Program.cs:
///   builder.Services.AddWaitTime();   // right below AddNotificationAndHistory();
///   app.MapWaitTimeEndpoints();       // right below MapNotificationAndHistoryEndpoints();
/// </summary>
public static class WaitTimeEndpoints
{
    public static IServiceCollection AddWaitTime(this IServiceCollection services)
    {
        services.AddSingleton<WaitTimeService>();

        // Final project smart feature: learns each provider's real pace from QueueEntry history
        services.AddSingleton(sp => DatabaseSetup.Pick<SmartWaitService>(sp,
            db => new SmartWaitService(new SqlSmartWaitRepository(db)),
            () => new SmartWaitService(null)));
        return services;
    }

    public static WebApplication MapWaitTimeEndpoints(this WebApplication app)
    {
        // GET /api/wait-time?position=3&durationMinutes=15
        app.MapGet("/api/wait-time", GetEstimate);

        // GET /api/wait-time/smart?service=Dr. Nate&position=3   (leave out position = "if I join now")
        app.MapGet("/api/wait-time/smart", GetSmartEstimate);
        return app;
    }

    public static IResult GetEstimate(int? position, int? durationMinutes, WaitTimeService service)
    {
        try
        {
            return Results.Ok(new { minutes = service.EstimateMinutes(position, durationMinutes) });
        }
        catch (ApiValidationException ex)
        {
            return Results.BadRequest(new { errors = ex.Errors });
        }
    }

    public static IResult GetSmartEstimate(string? service, int? position, SmartWaitService smart)
    {
        if (!smart.Available)
            return Results.Json(new { error = "The smart wait estimate needs the database." },
                statusCode: StatusCodes.Status503ServiceUnavailable);

        return NotificationHistoryEndpoints.Handle(() => Results.Ok(smart.Estimate(service, position)));
    }
}
