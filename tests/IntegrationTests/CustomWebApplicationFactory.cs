using Aptabase.Features.Billing.Stripe;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;

namespace Aptabase.IntegrationTests;

public class CustomWebApplicationFactory<TProgram>
    : WebApplicationFactory<TProgram> where TProgram : class
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Development");
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");
        Environment.SetEnvironmentVariable("BASE_URL", "http://localhost:3000");
        Environment.SetEnvironmentVariable("DATABASE_URL", "Server=localhost;Port=5432;User Id=aptabase;Password=aptabase_pw;Database=aptabase");
        Environment.SetEnvironmentVariable("CLICKHOUSE_URL", "Host=localhost;Port=8123;Username=aptabase;Password=aptabase_pw");
        Environment.SetEnvironmentVariable("AUTH_SECRET", "qjrp73j3lm3ypZgR07sC9XfviHFP9CensnwEJouYEZw=");
        Environment.SetEnvironmentVariable("SMTP_HOST", "localhost");
        Environment.SetEnvironmentVariable("SMTP_PORT", "1025");
        Environment.SetEnvironmentVariable("SMTP_FROM_ADDRESS", "abc@hi.com");
        // Stripe is on, and answered by a fake: no test reaches the real API
        Environment.SetEnvironmentVariable("STRIPE_SECRET_KEY", "sk_test_integration_tests");
        Environment.SetEnvironmentVariable("STRIPE_WEBHOOK_SECRET", FakeStripeClient.WebhookSecret);

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IStripeClient>(new FakeStripeClient());
            // ...and neither does one reach LemonSqueezy
            var lemonSqueezy = new FakeLemonSqueezyApi();
            services.AddSingleton(lemonSqueezy);
            services.AddHttpClient("LemonSqueezy").ConfigurePrimaryHttpMessageHandler(() => lemonSqueezy);
        });
    }
}