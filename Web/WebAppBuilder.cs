using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace PAB.CMA;

public static class WebAppBuilder
{
    public static void AddWeb(this WebApplicationBuilder builder)
    {
        builder.Services.AddRouting();
        builder.Services.AddEndpointsApiExplorer();
    }

    public static WebApplication BuildWebApp(this WebApplicationBuilder builder)
    {
        var app = builder.Build();
        // Serve static files first so resources under wwwroot (js, partials) are available
        app.UseDefaultFiles();
        app.UseStaticFiles();

        // Then map APIs and pages
        app.MapLabelApi();
        return app;
    }
}
