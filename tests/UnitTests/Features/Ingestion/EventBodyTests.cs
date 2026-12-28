using Xunit;
using System.Text.Json;
using Aptabase.Features.Ingestion;
using AwesomeAssertions;

namespace Aptabase.UnitTests.Features.Ingestion;

public class EventBodyTests
{
    [Fact]
    public void Past_dates_should_bot_be_changed()
    {
        var ts = DateTime.UtcNow.AddMinutes(-10);
        var body = new EventBody { Timestamp = ts };

        body.Timestamp.Should().Be(ts);
    }

    [Fact]
    public void Future_dates_should_be_normalized_to_now()
    {
        var body = new EventBody { Timestamp = DateTime.UtcNow.AddDays(5) };

        body.Timestamp.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void SplitProps_should_ignore_nonprimitive_types()
    {
        var body = new EventBody
        {
            Timestamp = DateTime.UtcNow.AddDays(5),
            Props = JsonDocument.Parse(@"{
                ""name"": ""Bob"",
                ""age"": 10,
                ""isAdult"": true,
                ""array"": [1,2,3],
                ""object"": { ""foo"": ""bar"" }
            }")
        };

        var (stringProps, numericProps) = body.SplitProps();
        stringProps.Count.Should().Be(4);
        stringProps["name"]!.GetValue<string>().Should().Be("Bob");
        stringProps["isAdult"]!.GetValue<string>().Should().Be("true");
        stringProps["array"]!.GetValue<string>().Should().Be("[Array]");
        stringProps["object"]!.GetValue<string>().Should().Be("{Object}");

        numericProps.Count.Should().Be(1);
        numericProps["age"]!.GetValue<decimal>().Should().Be(10);
    }

    [Fact]
    public void SplitProps_should_truncate_long_values()
    {
        var body = new EventBody
        {
            Timestamp = DateTime.UtcNow.AddDays(5),
            Props = JsonDocument.Parse(@"{
                ""type"": ""ERROR"",
                ""value"": ""12345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890""
            }")
        };

        var (stringProps, numericProps) = body.SplitProps();
        stringProps.Count.Should().Be(2);
        stringProps["type"]!.GetValue<string>().Should().Be("ERROR");
        stringProps["value"]!.GetValue<string>().Should().Be("123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567...");
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("-42", "-42")]
    [InlineData("19.90", "19.90")]
    [InlineData("1.5e3", "1500")]
    [InlineData("12345678901234567890", "12345678901234567890")]
    [InlineData("79228162514264337593543950335", "79228162514264337593543950335")]
    [InlineData("1e29", "1E+29")]
    [InlineData("-1e29", "-1E+29")]
    [InlineData("3.4e38", "3.4E+38")]
    public void SplitProps_should_keep_numbers_as_numbers(string json, string stored)
    {
        var body = new EventBody { Props = JsonDocument.Parse($"{{\"score\":{json}}}") };

        var (stringProps, numericProps) = body.SplitProps();
        stringProps.Count.Should().Be(0);
        numericProps.ToJsonString().Should().Be($"{{\"score\":{stored}}}");
    }

    [Theory]
    [InlineData("3.5e38")]
    [InlineData("-3.5e38")]
    [InlineData("1e308")]
    [InlineData("1e400")]
    public void SplitProps_should_leave_out_numbers_the_queries_cant_hold(string json)
    {
        var body = new EventBody { Props = JsonDocument.Parse($"{{\"level\":7,\"name\":\"Bob\",\"score\":{json}}}") };

        var (stringProps, numericProps) = body.SplitProps();
        stringProps.ToJsonString().Should().Be("{\"name\":\"Bob\"}");
        numericProps.ToJsonString().Should().Be("{\"level\":7}");
    }

    [Theory]
    [InlineData("{\"late\":1,\"late\":2}", "{}", "{\"late\":2}")]
    [InlineData("{\"late\":\"a\",\"b\":\"x\",\"late\":\"c\"}", "{\"b\":\"x\",\"late\":\"c\"}", "{}")]
    [InlineData("{\"late\":1,\"late\":\"yes\"}", "{\"late\":\"yes\"}", "{}")]
    [InlineData("{\"late\":true,\"late\":2}", "{}", "{\"late\":2}")]
    public void SplitProps_should_keep_the_last_value_of_a_repeated_key(string json, string strings, string numbers)
    {
        var body = new EventBody { Props = JsonDocument.Parse(json) };

        var (stringProps, numericProps) = body.SplitProps();
        stringProps.ToJsonString().Should().Be(strings);
        numericProps.ToJsonString().Should().Be(numbers);
    }
}
