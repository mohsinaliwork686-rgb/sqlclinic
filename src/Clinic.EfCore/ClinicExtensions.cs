using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace SqlClinic.EfCore;

public static class ClinicExtensions
{
    /// <summary>Registers one detector and its interceptor for the app.</summary>
    public static IServiceCollection AddNPlusOneDetector(this IServiceCollection services, Action<NPlusOneOptions>? configure = null)
    {
        var options = new NPlusOneOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);
        services.AddSingleton<NPlusOneDetector>();
        services.AddSingleton<NPlusOneInterceptor>();
        return services;
    }

    /// <summary>Adds the detector's interceptor to a context's options.</summary>
    public static DbContextOptionsBuilder UseNPlusOneDetector(this DbContextOptionsBuilder options, IServiceProvider services) =>
        options.AddInterceptors(services.GetRequiredService<NPlusOneInterceptor>());

    /// <summary>Counts each request's commands in its own scope. Add it before the endpoints.</summary>
    public static IApplicationBuilder UseNPlusOneDetector(this IApplicationBuilder app) =>
        app.UseMiddleware<RequestScopeMiddleware>();
}
