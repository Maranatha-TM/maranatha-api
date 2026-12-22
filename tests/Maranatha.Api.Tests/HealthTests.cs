using System.Net;

namespace Maranatha.Api.Tests;

public sealed class HealthTests : IClassFixture<MaranathaAppFactory>
{
    private readonly MaranathaAppFactory _app;

    public HealthTests(MaranathaAppFactory app) => _app = app;

    [Fact]
    public async Task Health_round_trips_the_database()
    {
        var response = await _app.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("https://maranathatm.ro", true)]
    [InlineData("https://pr-7.maranatha-web.pages.dev", true)]
    [InlineData("https://maranatha-web.pages.dev.evil.example", false)]
    [InlineData("https://evil.example", false)]
    public async Task Cors_allows_the_site_and_its_previews_only(string origin, bool allowed)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("Origin", origin);
        var response = await _app.CreateClient().SendAsync(request);

        Assert.Equal(allowed, response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values)
            && values.Single() == origin);
    }
}
