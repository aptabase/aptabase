using System.Net;
using Aptabase.Features;
using Aptabase.Features.Billing.LemonSqueezy;
using Aptabase.Features.Billing.Stripe;
using AwesomeAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aptabase.UnitTests.Features.Billing;

// What each provider client makes of the answers to "cancel this subscription": only a
// subscription that will not be charged again may let an account deletion go ahead.
public class SubscriptionCancelTests
{
    private const string StripeActive = """{"id":"sub_1","customer":"cus_1","status":"active"}""";
    private const string StripeCanceled = """{"id":"sub_1","customer":"cus_1","status":"canceled"}""";
    private const string StripeError = """{"error":{"message":"nope"}}""";

    [Fact]
    public async Task Stripe_cancels_with_a_delete_on_the_subscription()
    {
        var api = new StubApi((HttpStatusCode.OK, StripeCanceled));

        await Stripe(api).CancelSubscription("sub_1", default);

        api.Requests.Should().Equal("DELETE /v1/subscriptions/sub_1");
    }

    [Fact]
    public async Task Stripe_subscription_that_no_longer_exists_counts_as_cancelled()
    {
        var api = new StubApi((HttpStatusCode.NotFound, StripeError));

        await Stripe(api).CancelSubscription("sub_1", default);
    }

    [Fact]
    public async Task Stripe_refusal_of_a_subscription_that_already_ended_counts_as_cancelled()
    {
        var api = new StubApi((HttpStatusCode.BadRequest, StripeError), (HttpStatusCode.OK, StripeCanceled));

        await Stripe(api).CancelSubscription("sub_1", default);

        api.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task Stripe_refusal_of_a_subscription_still_running_is_a_failure()
    {
        var api = new StubApi((HttpStatusCode.BadRequest, StripeError), (HttpStatusCode.OK, StripeActive));

        await Assert.ThrowsAsync<HttpRequestException>(() => Stripe(api).CancelSubscription("sub_1", default));
    }

    [Fact]
    public async Task Stripe_outage_is_a_failure()
    {
        var api = new StubApi((HttpStatusCode.InternalServerError, StripeError), (HttpStatusCode.InternalServerError, StripeError));

        await Assert.ThrowsAsync<HttpRequestException>(() => Stripe(api).CancelSubscription("sub_1", default));
    }

    [Fact]
    public async Task LemonSqueezy_cancels_with_a_delete_on_the_subscription()
    {
        var api = new StubApi((HttpStatusCode.OK, LemonSqueezySub("cancelled")));

        await LemonSqueezy(api).CancelSubscription("123", default);

        api.Requests.Should().Equal("DELETE /v1/subscriptions/123");
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("expired")]
    public async Task LemonSqueezy_refusal_of_a_subscription_already_cancelled_counts_as_cancelled(string status)
    {
        var api = new StubApi((HttpStatusCode.UnprocessableEntity, "{}"), (HttpStatusCode.OK, LemonSqueezySub(status)));

        await LemonSqueezy(api).CancelSubscription("123", default);
    }

    [Fact]
    public async Task LemonSqueezy_subscription_that_no_longer_exists_counts_as_cancelled()
    {
        var api = new StubApi((HttpStatusCode.NotFound, "{}"));

        await LemonSqueezy(api).CancelSubscription("123", default);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("past_due")]
    [InlineData("paused")]
    public async Task LemonSqueezy_refusal_of_a_subscription_still_running_is_a_failure(string status)
    {
        var api = new StubApi((HttpStatusCode.UnprocessableEntity, "{}"), (HttpStatusCode.OK, LemonSqueezySub(status)));

        await Assert.ThrowsAsync<HttpRequestException>(() => LemonSqueezy(api).CancelSubscription("123", default));
    }

    [Fact]
    public async Task LemonSqueezy_outage_is_a_failure()
    {
        var api = new StubApi((HttpStatusCode.ServiceUnavailable, ""), (HttpStatusCode.ServiceUnavailable, ""));

        await Assert.ThrowsAsync<HttpRequestException>(() => LemonSqueezy(api).CancelSubscription("123", default));
    }

    private static string LemonSqueezySub(string status)
        => "{\"data\":{\"type\":\"subscriptions\",\"id\":\"123\",\"attributes\":{\"status\":\"" + status + "\",\"urls\":{\"customer_portal\":\"https://portal.test\"}}}}";

    private static EnvSettings Env()
        => (EnvSettings)Activator.CreateInstance(typeof(EnvSettings), nonPublic: true)!;

    private static StripeClient Stripe(StubApi api)
        => new(api, Env(), new MemoryCache(new MemoryCacheOptions()), NullLogger<StripeClient>.Instance);

    private static LemonSqueezyClient LemonSqueezy(StubApi api)
        => new(api, Env(), NullLogger<LemonSqueezyClient>.Instance);

    // Answers each request with the next response in line, and remembers what was asked
    private class StubApi : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _responses;
        public List<string> Requests { get; } = new();

        public StubApi(params (HttpStatusCode Status, string Body)[] responses)
        {
            _responses = new Queue<(HttpStatusCode, string)>(responses);
        }

        public HttpClient CreateClient(string name)
            => new(this, disposeHandler: false) { BaseAddress = new Uri("https://api.test") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            var (status, body) = _responses.Dequeue();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }
    }
}
