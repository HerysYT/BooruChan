using KinoshitaProductions.BooruNav.Boorus;
using Shouldly;
using Xunit;

namespace KinoshitaProductions.BooruNav.UnitTests;

public sealed class DapiCredentialsTests
{
    [Theory]
    [InlineData("api_key=fake+key&user_id=123")]
    [InlineData("?user_id=123&api_key=fake%2Bkey")]
    [InlineData(" &api_key=fake%2Bkey&user_id=123 ")]
    public void Accepts_the_site_fragment_in_either_parameter_order(string input)
    {
        DapiCredentials.TryParse(input, out var userId, out var apiKey).ShouldBeTrue();
        userId.ShouldBe("123");
        apiKey.ShouldBe("fake+key");
    }

    [Theory]
    [InlineData("&api_key=fake")]
    [InlineData("&user_id=123&api_key=")]
    [InlineData("&user_id=123&api_key=%20")]
    [InlineData("&user_id=123&api_key=%0A")]
    [InlineData("&user_id=123&api_key=bad%2")]
    [InlineData("&user_id=123&user_id=456&api_key=fake")]
    [InlineData("&api_key=fake&user_id=123&api_key=extra")]
    [InlineData("https://example.org/?user_id=123&api_key=fake")]
    public void Rejects_missing_ambiguous_or_malformed_credentials(string input)
    {
        DapiCredentials.TryParse(input, out var userId, out var apiKey).ShouldBeFalse();
        userId.ShouldBeEmpty();
        apiKey.ShouldBeEmpty();
    }
}
