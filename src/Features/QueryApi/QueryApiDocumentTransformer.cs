using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Aptabase.Features.QueryApi;

/// <summary>
/// Adds what the generator cannot infer to the OpenAPI document: where the API lives,
/// and that every operation needs an OAuth 2.1 bearer token.
/// </summary>
public class QueryApiDocumentTransformer : IOpenApiDocumentTransformer
{
    private readonly EnvSettings _env;

    public QueryApiDocumentTransformer(EnvSettings env)
    {
        _env = env;
    }

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Info = new OpenApiInfo
        {
            Title = "Aptabase Query API",
            Version = "v1",
            Description = "Read access to the analytics of your Aptabase apps. Authenticate with an OAuth 2.1 access token: "
                + "interactive clients use the authorization code flow with PKCE, unattended clients use client credentials with a service client created in the app settings. "
                + $"Request tokens with resource={_env.Origin}. "
                + "The app key that ships inside your apps is public and never grants read access. "
                + $"A connection runs {QueryApiSlots.PerGrant} queries at the same time. Further requests wait up to {QueryApiSlots.MaxWait.TotalSeconds:0} seconds for their turn, "
                + "then get a 429 with the error busy and a Retry-After header. They are not counted against the allowance.",
        };

        document.Servers = [new OpenApiServer { Url = _env.Origin }];

        var scheme = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.OAuth2,
            Description = "OAuth 2.1. Discovery document at /.well-known/oauth-authorization-server.",
            Flows = new OpenApiOAuthFlows
            {
                AuthorizationCode = new OpenApiOAuthFlow
                {
                    AuthorizationUrl = new Uri($"{_env.Origin}/oauth/authorize"),
                    TokenUrl = new Uri($"{_env.Origin}/oauth/token"),
                    Scopes = Scopes(),
                },
                ClientCredentials = new OpenApiOAuthFlow
                {
                    TokenUrl = new Uri($"{_env.Origin}/oauth/token"),
                    Scopes = Scopes(),
                },
            },
        };

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["oauth2"] = scheme;

        document.Security = [Requires(document, OAuth.OAuthScopes.StatsRead)];

        // The two session operations ask for their own scope, a stats-only token gets a 403 there
        foreach (var (path, item) in document.Paths)
        {
            if (!path.Contains("/sessions", StringComparison.Ordinal) || item.Operations is null)
                continue;

            foreach (var operation in item.Operations.Values)
                operation.Security = [Requires(document, OAuth.OAuthScopes.SessionsRead)];
        }

        return Task.CompletedTask;
    }

    private static OpenApiSecurityRequirement Requires(OpenApiDocument document, string scope) => new()
    {
        [new OpenApiSecuritySchemeReference("oauth2", document)] = [scope],
    };

    private static Dictionary<string, string> Scopes() => new()
    {
        [OAuth.OAuthScopes.StatsRead] = "Aggregated statistics, app list and usage",
        [OAuth.OAuthScopes.SessionsRead] = "Individual sessions and events, which may contain personal data in event properties",
    };
}
