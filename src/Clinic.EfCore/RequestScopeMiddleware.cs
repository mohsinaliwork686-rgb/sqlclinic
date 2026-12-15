using Microsoft.AspNetCore.Http;

namespace SqlClinic.EfCore;

/// <summary>One scope per HTTP request, named after its method and path, such as <c>GET /orders/recent</c>.</summary>
public sealed class RequestScopeMiddleware(RequestDelegate next, NPlusOneDetector detector)
{
    public async Task InvokeAsync(HttpContext context)
    {
        using var scope = detector.BeginScope($"{context.Request.Method} {context.Request.Path}");
        await next(context);
    }
}
