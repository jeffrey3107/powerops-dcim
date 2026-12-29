using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using PowerOps.Application;
using PowerOps.Domain;

namespace PowerOps.Api;

/// <summary>Maps the exceptions the use cases throw to Problem Details. Anything else stays a plain 500.</summary>
public class DomainExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        // The browser left before the answer was ready. SQL Server reports that as an error, but nothing failed.
        if (http.RequestAborted.IsCancellationRequested) return true;
        ProblemDetails? problem = exception switch
        {
            NotFoundException e => new() { Status = 404, Title = "Not found", Detail = e.Message },
            ConflictException e => new() { Status = 409, Title = "Conflict", Detail = e.Message },
            InvalidRequestException e => new ValidationProblemDetails(new Dictionary<string, string[]> { [e.Field] = [e.Message] })
                { Status = 400, Title = "Invalid request", Detail = e.Message },
            DeliveryUnavailableException => new() { Status = 503, Title = "Queue unavailable", Detail = "RabbitMQ is not available right now. Try again shortly." },
            _ => null,
        };
        if (problem is null) return false;
        http.Response.StatusCode = problem.Status!.Value;
        return await problems.TryWriteAsync(new() { HttpContext = http, ProblemDetails = problem });
    }
}

/// <summary>One id per request, returned to the caller and attached to logs, errors and audit records.</summary>
public class CorrelationMiddleware(RequestDelegate next, ILogger<CorrelationMiddleware> log)
{
    public async Task InvokeAsync(HttpContext http)
    {
        http.TraceIdentifier = Guid.NewGuid().ToString("N");
        http.Response.Headers["X-Correlation-Id"] = http.TraceIdentifier;
        using (log.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = http.TraceIdentifier }))
            await next(http);
    }
}
