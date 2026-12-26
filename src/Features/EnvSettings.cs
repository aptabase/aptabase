using System.Text;

namespace Aptabase.Features;

public class EnvSettings
{
    // The base URL of the application, used for generating links
    // E.g: https://analytics.yourdomain.com
    // Variable Name: BASE_URL
    public string SelfBaseUrl { get; private set; } = "";

    // The full connection string to postgres using .NET format
    // E.g: Server=localhost;Port=5444;User Id=aptabase;Password=aptabase_pw;Database=aptabase
    // Variable Name: DATABASE_URL
    public string ConnectionString { get; private set; } = "";

    // The full connection string to ClickHouse using .NET format
    // E.g: Host=my.clickhouse;Protocol=https;Port=12345;Username=user
    // Variable Name: CLICKHOUSE_URL
    public string ClickHouseConnectionString { get; private set; } = "";

    // The base URI of the Tinybird API
    // E.g: https://api.tinybird.co
    // Variable Name: TINYBIRD_BASE_URL
    public string TinybirdBaseUrl { get; private set; } = "";

    // The token for Tinybird API, must have write and read access
    // E.g: p.eyJ1Ijo...
    // Variable Name: TINYBIRD_TOKEN
    public string TinybirdToken { get; private set; } = "";

    // A random secret key used for signing auth tokens
    // E.g: GMvqFuPEiRZt6RtaB5OT
    // Variable Name: AUTH_SECRET
    public byte[] AuthSecret { get; private set; } = [];

    public string? MailCatcherConnectionString { get; private set; }

    // The host of the SMTP server
    // E.g: smtp.someprovider.com
    // Variable Name: SMTP_HOST
    public string SmtpHost { get; private set; } = "";

    // The port used for sending emails via SMTP
    // E.g: 587
    // Variable Name: SMTP_PORT
    public int SmtpPort { get; private set; } = 0;

    // The username for the SMTP server
    // Variable Name: SMTP_USERNAME
    public string SmtpUsername { get; private set; } = "";

    // The password for the SMTP server
    // Variable Name: SMTP_PASSWORD
    public string SmtpPassword { get; private set; } = "";

    // Address to send the email from
    // E.g.: notification@yourdomain.com 
    // Variable Name: SMTP_FROM_ADDRESS
    public string SmtpFromAddress { get; private set; } = "";

    // Addresses that get no login or registration links, separated by ; or ,
    // Used to stop a flood aimed at one inbox. GitHub and Google login keep working for them.
    // Variable Name: SIGNIN_EMAIL_DISABLED_FOR
    public IReadOnlySet<string> SignInEmailDisabledFor { get; private set; } = new HashSet<string>();

    public bool IsLoginEmailDisabledFor(string email) => SignInEmailDisabledFor.Contains(email.Trim());

    // OAuth will be enabled if at least one pair is configured.
    // Set this callback: https://YOUR_BASE_URL/api/_auth/github/callback

    // The GitHub Client ID for OAuth
    // Variable Name: OAUTH_GITHUB_CLIENT_ID
    public string OAuthGitHubClientId { get; private set; } = "";

    // The GitHub Client Secret for OAuth
    // Variable Name: OAUTH_GITHUB_CLIENT_SECRET
    public string OAuthGitHubClientSecret { get; private set; } = "";

    // The Google Client ID for OAuth
    // Variable Name: OAUTH_GOOGLE_CLIENT_ID
    public string OAuthGoogleClientId { get; private set; } = "";

    // The Google Client Secret for OAuth
    // Variable Name: OAUTH_GOOGLE_CLIENT_SECRET
    public string OAuthGoogleClientSecret { get; private set; } = "";

    //  The following properties are derived from the other settings
    public bool IsManagedCloud => Region == "EU" || Region == "US";
    public bool IsBillingEnabled => IsManagedCloud || IsDevelopment;
    public bool IsProduction => !IsDevelopment;
    public bool IsDevelopment { get; private set; }
    public string Region { get; private set; } = "";
    public string LemonSqueezyApiKey { get; private set; } = "";
    public string LemonSqueezySigningSecret { get; private set; } = "";

    // The Stripe secret key (sk_...). New subscriptions are sold through Stripe once it is set.
    // Variable Name: STRIPE_SECRET_KEY
    public string StripeSecretKey { get; private set; } = "";

    // The signing secret (whsec_...) of the Stripe webhook endpoint /webhook/stripe
    // Variable Name: STRIPE_WEBHOOK_SECRET
    public string StripeWebhookSecret { get; private set; } = "";

    // The accounts that get the Stripe checkout, as e-mail addresses separated by ; or ,
    // Everyone gets it when this is empty. Used to try Stripe on a few accounts first.
    // Variable Name: STRIPE_ALLOWED_EMAILS
    public IReadOnlySet<string> StripeAllowedEmails { get; private set; } = new HashSet<string>();

    public bool IsStripeEnabled => !string.IsNullOrEmpty(StripeSecretKey);

    // Whether this account buys through Stripe. Without it, it buys through LemonSqueezy.
    public bool IsStripeEnabledFor(string email)
        => IsStripeEnabled && (StripeAllowedEmails.Count == 0 || StripeAllowedEmails.Contains(email.Trim()));

    public static IReadOnlySet<string> ParseEmailList(string value)
        => value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    public string EtcDirectoryPath { get; private set; } = "";

    // Master switch for the query API: the OAuth authorization server, /api/v1 and /mcp.
    // Variable Name: QUERY_API_ENABLED (default: false)
    public bool QueryApiEnabled { get; private set; }

    // The accounts that can use the query API, as e-mail addresses separated by ; or ,
    // Everyone can when this is empty. Used to try it on a few accounts first. It has no
    // effect while QUERY_API_ENABLED is off.
    // Variable Name: QUERY_API_ALLOWED_EMAILS
    public IReadOnlySet<string> QueryApiAllowedEmails { get; private set; } = new HashSet<string>();

    public bool IsQueryApiEnabledFor(string email)
        => QueryApiEnabled && (QueryApiAllowedEmails.Count == 0 || QueryApiAllowedEmails.Contains(email.Trim()));

    // The key that signs OAuth access tokens. Kept apart from AUTH_SECRET so that a leak of
    // one does not compromise the other. Derived from AUTH_SECRET when not set.
    // Variable Name: OAUTH_SIGNING_SECRET
    public byte[] OAuthSigningKey { get; private set; } = [];

    // Signs the short-lived consent request cookie. Always derived from AUTH_SECRET.
    public byte[] OAuthConsentKey { get; private set; } = [];

    // Tinybird read token used for query API traffic, so it can be revoked without
    // touching the dashboard. Falls back to TINYBIRD_TOKEN.
    // Variable Name: TINYBIRD_QUERY_API_TOKEN
    public string TinybirdQueryApiToken { get; private set; } = "";

    // Maximum number of in-flight analytics queries from query API traffic, per instance.
    // Variable Name: QUERY_API_MAX_CONCURRENT_QUERIES (default: 16)
    public int QueryApiMaxConcurrentQueries { get; private set; } = 16;

    // App key of the Aptabase app that receives our own usage analytics for the query API
    // (which clients call which endpoints, and how the requests end). Nothing is counted or
    // sent when it is not set.
    // Variable Name: QUERY_API_USAGE_APP_KEY
    public string QueryApiUsageAppKey { get; private set; } = "";

    // scheme://host[:port] of BASE_URL. The OAuth issuer and the canonical resource identifier.
    public string Origin { get; private set; } = "";

    // The one request header that carries the client's address, set by the proxy in front of
    // the app. Every other header is ignored, since a caller can send any of them. It must be
    // a header the proxy always overwrites. Behind BunnyCDN that is X-Real-IP:
    // https://bunny.net/docs/cdn/request-headers-to-origin.md
    // When not set, the address comes from whichever known header the request has.
    // Variable Name: TRUSTED_CLIENT_IP_HEADER
    public string TrustedClientIpHeader { get; private set; } = "";

    // Only for a header that lists several addresses, like X-Forwarded-For: how many proxies
    // append to it. The address is taken that many entries from the end.
    // Variable Name: TRUSTED_PROXY_COUNT (default: 1)
    public int TrustedProxyCount { get; private set; } = 1;

    public static EnvSettings Load()
    {
        var isDevelopment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Development";
        var region = isDevelopment ? "DEV" : Get("REGION").ToUpper();
        if (string.IsNullOrEmpty(region))
            region = "SH"; // Self Hosted

        var baseUrl = NormalizeBaseUrl(MustGet("BASE_URL"));
        var authSecret = Encoding.ASCII.GetBytes(ValidateAuthSecret(MustGet("AUTH_SECRET"), isDevelopment));
        var tinybirdToken = Get("TINYBIRD_TOKEN");
        var maxConcurrentQueries = GetInt("QUERY_API_MAX_CONCURRENT_QUERIES");

        return new EnvSettings
        {
            IsDevelopment = isDevelopment,
            Region = region,
            SelfBaseUrl = baseUrl,
            Origin = new Uri(baseUrl).GetLeftPart(UriPartial.Authority).ToLowerInvariant(),
            QueryApiEnabled = GetBool("QUERY_API_ENABLED"),
            QueryApiAllowedEmails = ParseEmailList(Get("QUERY_API_ALLOWED_EMAILS")),
            OAuthSigningKey = ResolveOAuthSigningKey(Get("OAUTH_SIGNING_SECRET"), authSecret),
            OAuthConsentKey = DeriveKey(authSecret, "aptabase-oauth-consent-v1"),
            TinybirdQueryApiToken = Get("TINYBIRD_QUERY_API_TOKEN") is { Length: > 0 } apiToken ? apiToken : tinybirdToken,
            QueryApiMaxConcurrentQueries = maxConcurrentQueries > 0 ? maxConcurrentQueries : 16,
            QueryApiUsageAppKey = Get("QUERY_API_USAGE_APP_KEY").Trim(),
            ConnectionString = GetOrNull("ConnectionStrings__postgresdb") ?? MustGet("DATABASE_URL"),
            ClickHouseConnectionString = GetOrNull("ConnectionStrings__clickhousedb") ?? Get("CLICKHOUSE_URL"),
            TinybirdBaseUrl = Get("TINYBIRD_BASE_URL"),
            TinybirdToken = tinybirdToken,
            AuthSecret = authSecret,
            LemonSqueezyApiKey = Get("LEMONSQUEEZY_API_KEY"),
            LemonSqueezySigningSecret = Get("LEMONSQUEEZY_SIGNING_SECRET"),
            StripeSecretKey = Get("STRIPE_SECRET_KEY").Trim(),
            StripeWebhookSecret = Get("STRIPE_WEBHOOK_SECRET").Trim(),
            StripeAllowedEmails = ParseEmailList(Get("STRIPE_ALLOWED_EMAILS")),

            SmtpHost = Get("SMTP_HOST"),
            SmtpPort = GetInt("SMTP_PORT"),
            SmtpUsername = Get("SMTP_USERNAME"),
            SmtpPassword = Get("SMTP_PASSWORD"),
            SmtpFromAddress = Get("SMTP_FROM_ADDRESS"),
            SignInEmailDisabledFor = ParseEmailList(Get("SIGNIN_EMAIL_DISABLED_FOR")),
            MailCatcherConnectionString = GetOrNull("ConnectionStrings__mailcatcher"),

            OAuthGitHubClientId = Get("OAUTH_GITHUB_CLIENT_ID"),
            OAuthGitHubClientSecret = Get("OAUTH_GITHUB_CLIENT_SECRET"),
            OAuthGoogleClientId = Get("OAUTH_GOOGLE_CLIENT_ID"),
            OAuthGoogleClientSecret = Get("OAUTH_GOOGLE_CLIENT_SECRET"),

            // On the container, the etc directory is mounted at ./etc
            // But during development, it's at ../etc
            EtcDirectoryPath = Directory.Exists("./etc") ? "./etc" : "../etc",
            TrustedClientIpHeader = Get("TRUSTED_CLIENT_IP_HEADER").Trim(),
            TrustedProxyCount = Math.Max(1, GetInt("TRUSTED_PROXY_COUNT"))
        };
    }

    private EnvSettings()
    {

    }

    // Minimum length of AUTH_SECRET in bytes. It is the HMAC-SHA256 key that signs
    // sign-in and registration links, so it must carry at least 256 bits of entropy.
    public const int MinAuthSecretLength = 32;

    // AUTH_SECRET values that have been published as examples. Anyone who knows one of
    // these can mint a valid sign-in link for any e-mail address, so a server must
    // refuse to start with them. The first one shipped in aptabase/self-hosting's
    // docker-compose.yml and was copied into several third-party deployment templates.
    private static readonly string[] KnownExampleAuthSecrets =
    {
        "c4rI4x8kz5DgKJ1is5Eiu9bNncSQ6ROD",
        "E9F5C811CD74B9A3921A5DB502C0EDBE64B746000663AF04D91C249687FA969B",
    };

    public static string ValidateAuthSecret(string value, bool isDevelopment)
    {
        var secret = value.Trim();

        if (secret.Length < MinAuthSecretLength)
            throw new Exception($"AUTH_SECRET must be at least {MinAuthSecretLength} characters long. Generate one with: openssl rand -base64 32");

        // Developers copy launchSettings.example.json as-is, so the example value is
        // tolerated when ASPNETCORE_ENVIRONMENT=Development. Everywhere else it is refused.
        if (!isDevelopment && KnownExampleAuthSecrets.Any(known => string.Equals(known, secret, StringComparison.Ordinal)))
            throw new Exception("AUTH_SECRET is set to a publicly known example value, which lets anyone sign in as any user. Generate your own with: openssl rand -base64 32");

        return secret;
    }

    // An explicit OAUTH_SIGNING_SECRET is used as-is and must be as long as AUTH_SECRET.
    // Without one the key is derived from AUTH_SECRET with a purpose label, which adds no
    // entropy but keeps access tokens and sign-in links from sharing a key.
    public static byte[] ResolveOAuthSigningKey(string configured, byte[] authSecret)
    {
        var secret = configured.Trim();
        if (secret.Length == 0)
            return DeriveKey(authSecret, "aptabase-oauth-signing-v1");

        if (secret.Length < MinAuthSecretLength)
            throw new Exception($"OAUTH_SIGNING_SECRET must be at least {MinAuthSecretLength} characters long. Generate one with: openssl rand -base64 32");

        return Encoding.ASCII.GetBytes(secret);
    }

    public static byte[] DeriveKey(byte[] secret, string purpose)
        => System.Security.Cryptography.HKDF.DeriveKey(System.Security.Cryptography.HashAlgorithmName.SHA256, secret, 32, info: Encoding.ASCII.GetBytes(purpose));

    private static string? GetOrNull(string name)
    {
        return Environment.GetEnvironmentVariable(name);
    }

    private static string Get(string name)
    {
        return Environment.GetEnvironmentVariable(name) ?? "";
    }

    private static int GetInt(string name)
    {
        var value = Environment.GetEnvironmentVariable(name) ?? "";
        if (int.TryParse(value, out var result))
            return result;
        return 0;
    }

    private static bool GetBool(string name)
    {
        var value = Environment.GetEnvironmentVariable(name) ?? "";
        return bool.TryParse(value, out var result) && result;
    }

    private static string MustGet(string name)
    {
        return Environment.GetEnvironmentVariable(name) ?? throw new Exception($"Missing {name} environment variable");
    }

    private static string NormalizeBaseUrl(string baseUrl)
    {
        var value = baseUrl.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(value))
            throw new Exception("BASE_URL must not be empty, e.g. https://analytics.yourdomain.com");

        if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            value = $"https://{value}";
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out _))
            throw new Exception("BASE_URL must be an absolute URL, e.g. https://analytics.yourdomain.com");

        return value;
    }
}
