using System.Net;
using System.Net.Http.Json;
using Maranatha.Api.Contracts;
using Maranatha.Api.Setup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static Maranatha.Api.Tests.MaranathaAppFactory;

namespace Maranatha.Api.Tests;

/// <summary>maranatha-admin: administrator accounts written from the server, past the site's password rules.</summary>
public sealed class AdminCommandTests : IClassFixture<MaranathaAppFactory>
{
    private readonly MaranathaAppFactory _app;

    public AdminCommandTests(MaranathaAppFactory app) => _app = app;

    private async Task<(int Code, string Output)> RunAsync(string password, params string[] args)
    {
        var output = new StringWriter();
        var code = await AdminCommand.RunAsync(_app.Services, ["admins", .. args], new StringReader(password), output);
        return (code, output.ToString());
    }

    [Fact]
    public async Task Add_makes_an_administrator_with_a_password_shorter_than_the_sites_rule()
    {
        var email = $"c{Guid.NewGuid():N}@maranatha.test";

        var (code, output) = await RunAsync("10lei", "add", email, "Marc");

        Assert.Equal(0, code);
        Assert.Contains("now an administrator", output);
        var me = await (await _app.SignInAsync(email, "10lei")).GetFromJsonAsync<AccountInfo>("/me", Json);
        Assert.True(me!.IsAdmin);
        Assert.Equal("Marc", me.DisplayName);
        Assert.False(me.MustChangePassword);
        Assert.Contains(email, (await RunAsync("", "list")).Output);
    }

    [Fact]
    public async Task Add_takes_over_an_existing_sign_up_and_ends_its_sessions()
    {
        var email = $"c{Guid.NewGuid():N}@maranatha.test";
        await _app.CreateClient().PostAsJsonAsync("/auth/signup", new { email, password = "a-cuiva-1", displayName = "Cineva" });
        var before = await _app.SignInAsync(email, "a-cuiva-1");

        Assert.Equal(0, (await RunAsync("al-nostru", "add", email)).Code);

        Assert.Equal(HttpStatusCode.Unauthorized, (await before.GetAsync("/me")).StatusCode);
        var row = (await (await _app.AdminAsync()).GetFromJsonAsync<List<UserRow>>($"/admin/users?q={email}", Json))!.Single();
        Assert.True(row.IsAdmin);
        Assert.True(row.EmailVerified);
        Assert.Equal(HttpStatusCode.OK, (await (await _app.SignInAsync(email, "al-nostru")).GetAsync("/admin/users")).StatusCode);
    }

    [Theory]
    [InlineData("parola", "add", "nu-e-email")]
    [InlineData("", "add", "x@maranatha.test")]
    [InlineData("", "sterge")]
    public async Task Bad_requests_change_nothing(string password, params string[] args)
    {
        Assert.Equal(2, (await RunAsync(password, args)).Code);
    }

    [Fact]
    public async Task A_request_dropped_in_the_folder_is_run_and_answered()
    {
        var dir = Path.Combine(Path.GetTempPath(), "maranatha-admin-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var email = $"r{Guid.NewGuid():N}@maranatha.test";
            var request = Path.Combine(dir, "1.req");
            await File.WriteAllLinesAsync(request, ["add", email, "Sebastian", "scurta"]);
            var service = new AdminRequestService(_app.Services,
                Options.Create(new AdminRequestsOptions { Path = dir }), NullLogger<AdminRequestService>.Instance);

            await service.HandleAsync(request);

            Assert.False(File.Exists(request));
            Assert.StartsWith("exit=0", await File.ReadAllTextAsync(Path.Combine(dir, "1.out")));
            Assert.Equal(HttpStatusCode.OK, (await (await _app.SignInAsync(email, "scurta")).GetAsync("/admin/users")).StatusCode);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
