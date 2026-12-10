namespace ResourceBooking.Endpoints;

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        // "build" is the commit baked into the image (Dockerfile ARG BUILD_SHA); the deploy job waits until it matches.
        // A build without --build-arg sets BUILD_SHA to "", which is reported as null like an unset value.
        app.MapGet("/healthz", (IConfiguration configuration) =>
        {
            var build = configuration["BUILD_SHA"];
            return Results.Ok(new { status = "ok", build = string.IsNullOrEmpty(build) ? null : build });
        });
        return app;
    }
}
