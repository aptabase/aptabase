using Aptabase.Features.OAuth;

namespace Aptabase.Features.QueryApi;

public static class QueryApiExtensions
{
    public static IServiceCollection AddQueryApi(this IServiceCollection services)
    {
        services.AddSingleton<IOAuthTokenService, OAuthTokenService>();
        services.AddSingleton<IOAuthStore, OAuthStore>();
        services.AddSingleton<IClientMetadataFetcher>(_ => new ClientMetadataFetcher());
        services.AddSingleton<IClientResolver, ClientResolver>();
        services.AddSingleton<TokenFailureLimiter>();

        services.AddSingleton<QueryApiLimits>();
        services.AddSingleton(provider => new QueryApiSlots(provider.GetRequiredService<EnvSettings>().QueryApiMaxConcurrentQueries));
        services.AddSingleton<IQueryApiAccess, QueryApiAccess>();
        services.AddSingleton<IQueryApiTiers, QueryApiTiers>();
        services.AddSingleton<IQueryApiMetering, QueryApiMetering>();
        services.AddSingleton(provider => QueryApiUsageOptions.From(provider.GetRequiredService<EnvSettings>()));
        services.AddSingleton<QueryApiUsageTracker>();
        services.AddSingleton<IQueryApiService, QueryApiService>();

        // Stateless Streamable HTTP: no session affinity, so it works behind a load balancer
        // with several instances, and every request is authenticated on its own
        services.AddMcpServer(options =>
        {
            options.ServerInfo = new() { Name = "aptabase", Title = "Aptabase", Version = "1.0.0" };
            options.ServerInstructions = "Read-only access to Aptabase app analytics. Call list_apps first to get an app id, then query it. "
                + "Prefer period presets over explicit dates, and daily granularity over hourly. "
                + $"This connection runs {QueryApiSlots.PerGrant} queries at the same time, so send at most {QueryApiSlots.PerGrant} tool calls in parallel. "
                + $"Further calls wait up to {QueryApiSlots.MaxWait.TotalSeconds:0} seconds for their turn, then fail with the error busy. "
                + $"A busy call did not run and was not counted: wait {QueryApiSlots.MaxWait.TotalSeconds:0} seconds and retry only the calls that failed.";
        })
        .WithHttpTransport(options => options.Stateless = true)
        .WithTools<McpTools>();

        services.AddOpenApi("v1", options =>
        {
            options.ShouldInclude = description => description.RelativePath?.StartsWith("api/v1", StringComparison.OrdinalIgnoreCase) == true;
            options.AddDocumentTransformer<QueryApiDocumentTransformer>();
        });

        return services;
    }

    public static WebApplication UseQueryApi(this WebApplication app)
    {
        // In front of /api/v1 and /mcp, after CORS so that a 401 still carries the headers
        // a browser-based client needs to read it
        app.UseWhen(context => QueryApiGate.Covers(context.Request.Path), branch => branch.UseMiddleware<QueryApiGate>());

        app.MapMcp("/mcp").RequireCors(OAuthController.PublicCorsPolicy).ExcludeFromDescription();

        app.MapOpenApi(QueryApiGate.OpenApiPath).RequireCors(OAuthController.PublicCorsPolicy);

        // The single-page app answers every unmapped path with index.html and a 200. An
        // OAuth or MCP client would try to parse that as metadata, so anything under these
        // prefixes that is not a real route is a 404. /oauth/consent is the one page of
        // the app that lives there.
        static IResult NotFound() => Results.NotFound();
        app.Map("/.well-known/{**rest}", NotFound).ExcludeFromDescription();
        app.Map("/oauth/{**rest:regex(^(?!consent$).*)}", NotFound).ExcludeFromDescription();
        app.Map("/mcp/{**rest}", NotFound).ExcludeFromDescription();

        return app;
    }
}
