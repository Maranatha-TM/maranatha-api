using System.Net;
using System.Net.Http.Json;
using Maranatha.Api.Contracts;
using Maranatha.Api.Setup;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Maranatha.Api.Tests.MaranathaAppFactory;

namespace Maranatha.Api.Tests;

/// <summary>
/// The ways into an account that must stay shut: old links, old sessions, the bootstrap list, the
/// temporary password, and every admin route for a non-administrator.
/// </summary>
public sealed class AccountSafetyTests : IClassFixture<MaranathaAppFactory>
{
    private readonly MaranathaAppFactory _app;

    public AccountSafetyTests(MaranathaAppFactory app) => _app = app;

    private static string NewEmail() => $"s{Guid.NewGuid():N}@maranatha.test";

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static string TokenOf(InviteLink link) => link.Url.Split("token=")[1];

    private async Task<(HttpClient Client, Guid Id, string Email)> MemberAsync(HttpClient admin)
    {
        var email = NewEmail();
        var created = await Read<UserCreated>(await admin.PostAsJsonAsync("/admin/users", new { email, password = "temporar1" }, Json));
        return (await _app.SignInAsync(email, "temporar1"), created.User.Id, email);
    }

    private static IConfiguration Bootstrap(string email, string password) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bootstrap:Admins:0:Email"] = email,
            ["Bootstrap:Admins:0:Password"] = password,
        })
        .Build();

    [Fact]
    public async Task An_open_link_dies_when_an_administrator_sets_a_password()
    {
        var admin = await _app.AdminAsync();
        var created = await Read<UserCreated>(await admin.PostAsJsonAsync("/admin/users", new { email = NewEmail() }, Json));

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PostAsJsonAsync($"/admin/users/{created.User.Id}/password", new { password = "temporar2" })).StatusCode);

        var anonymous = _app.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/invites/{TokenOf(created.Invite!)}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await anonymous.PostAsJsonAsync($"/invites/{TokenOf(created.Invite!)}/accept", new { password = "preluat!" })).StatusCode);
    }

    [Fact]
    public async Task An_open_link_dies_when_they_change_their_own_password()
    {
        var admin = await _app.AdminAsync();
        var (client, id, _) = await MemberAsync(admin);
        var link = await Read<InviteLink>(await admin.PostAsync($"/admin/users/{id}/invite", null));

        var changed = await client.PostAsJsonAsync("/auth/manage/info", new { oldPassword = "temporar1", newPassword = "a-mea-acum" });
        Assert.True(changed.IsSuccessStatusCode, await changed.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await _app.CreateClient().GetAsync($"/invites/{TokenOf(link)}")).StatusCode);
    }

    [Fact]
    public async Task A_password_reset_ends_the_sessions_opened_before_it()
    {
        var admin = await _app.AdminAsync();
        var (client, id, email) = await MemberAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/me")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PostAsJsonAsync($"/admin/users/{id}/password", new { password = "dupa-reset" })).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await (await _app.SignInAsync(email, "dupa-reset")).GetAsync("/me")).StatusCode);
    }

    [Fact]
    public async Task A_session_from_before_a_reset_cannot_change_the_password_or_edit()
    {
        var admin = await _app.AdminAsync();
        var section = await Read<SectionPage>(await admin.PostAsJsonAsync("/admin/sections", new { name = "Sesiune veche" }, Json));
        var editors = await Read<RoleDto>(await admin.PostAsJsonAsync("/admin/roles",
            new { name = $"Editori {Guid.NewGuid():N}", permissions = new[] { new { permission = "section.edit", sectionId = (int?)null } } }, Json));
        var email = NewEmail();
        var created = await Read<UserCreated>(await admin.PostAsJsonAsync("/admin/users",
            new { email, password = "temporar1", roleIds = new[] { editors.Id } }, Json));
        var stolen = await _app.SignInAsync(email, "temporar1");

        await admin.PostAsJsonAsync($"/admin/users/{created.User.Id}/password", new { password = "dupa-reset" });

        Assert.Equal(HttpStatusCode.Unauthorized, (await stolen.GetAsync("/auth/manage/info")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await stolen.PostAsJsonAsync("/auth/manage/info", new { oldPassword = "dupa-reset", newPassword = "al-hotului" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await stolen.PutAsJsonAsync($"/sections/{section.Id}", new { summary = "x", bodyHtml = "<p>x</p>" })).StatusCode);
    }

    [Fact]
    public async Task Two_factor_sign_in_is_not_offered()
    {
        var admin = await _app.AdminAsync();
        var (client, _, _) = await MemberAsync(admin);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/auth/manage/2fa", new { enable = true })).StatusCode);
    }

    [Theory]
    [InlineData("/auth/forgotPassword")]
    [InlineData("/auth/resetPassword")]
    public async Task What_needs_email_is_not_offered_yet(string path)
    {
        var response = await _app.CreateClient().PostAsJsonAsync(path, new { email = AdminEmail, resetCode = "x", newPassword = "y" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_temporary_password_cannot_become_the_permanent_one()
    {
        var admin = await _app.AdminAsync();
        var (client, _, _) = await MemberAsync(admin);

        var same = await client.PostAsJsonAsync("/auth/manage/info", new { oldPassword = "temporar1", newPassword = "temporar1" });

        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        Assert.True((await Read<AccountInfo>(await client.GetAsync("/me"))).MustChangePassword);
    }

    [Fact]
    public async Task A_reset_lifts_a_lockout_from_wrong_attempts()
    {
        var admin = await _app.AdminAsync();
        var (_, id, email) = await MemberAsync(admin);
        var anonymous = _app.CreateClient();
        for (var i = 0; i < 10; i++)
        {
            await anonymous.PostAsJsonAsync("/auth/login", new { email, password = "gresit" });
        }

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync("/auth/login", new { email, password = "temporar1" })).StatusCode);

        await admin.PostAsJsonAsync($"/admin/users/{id}/password", new { password = "deblocat1" });
        Assert.Equal(HttpStatusCode.OK, (await (await _app.SignInAsync(email, "deblocat1")).GetAsync("/me")).StatusCode);
    }

    [Fact]
    public async Task Bootstrap_never_promotes_an_account_someone_signed_up_with_that_email()
    {
        await using var app = new MaranathaAppFactory { WithBootstrapAdmin = false };
        var email = NewEmail();
        Assert.Equal(HttpStatusCode.NoContent, (await app.CreateClient().PostAsJsonAsync("/auth/signup",
            new { email, password = "al-strainului", displayName = "Străin" })).StatusCode);
        var stranger = await app.SignInAsync(email, "al-strainului");

        await StartupTasks.RunAsync(app.Services, Bootstrap(email, "a-adminului"), NullLogger.Instance);

        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync("/admin/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await app.CreateClient().PostAsJsonAsync("/auth/login", new { email, password = "a-adminului" })).StatusCode);
    }

    [Fact]
    public async Task Bootstrap_changes_nothing_once_there_is_an_administrator()
    {
        var admin = await _app.AdminAsync();
        var (client, id, email) = await MemberAsync(admin);
        var gone = NewEmail();

        await StartupTasks.RunAsync(_app.Services, Bootstrap(email, "temporar1"), NullLogger.Instance);
        await StartupTasks.RunAsync(_app.Services, Bootstrap(gone, "recreat-1"), NullLogger.Instance);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/admin/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _app.CreateClient().PostAsJsonAsync("/auth/login", new { email = gone, password = "recreat-1" })).StatusCode);
        Assert.False((await Read<UserRow>(await admin.GetAsync($"/admin/users/{id}"))).IsAdmin);
    }

    [Fact]
    public async Task Everyone_renames_themselves()
    {
        var admin = await _app.AdminAsync();
        var (client, _, _) = await MemberAsync(admin);

        var renamed = await Read<AccountInfo>(await client.PatchAsJsonAsync("/me", new { displayName = "  Maria  " }));
        Assert.Equal("Maria", renamed.DisplayName);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync("/me", new { displayName = "" })).StatusCode);
    }

    [Fact]
    public async Task Sections_are_renamed_without_moving_and_put_in_order()
    {
        var admin = await _app.AdminAsync();
        var a = await Read<SectionPage>(await admin.PostAsJsonAsync("/admin/sections", new { name = "Ordine A" }, Json));
        var b = await Read<SectionPage>(await admin.PostAsJsonAsync("/admin/sections", new { name = "Ordine B" }, Json));

        var renamed = await Read<SectionPage>(await admin.PatchAsJsonAsync($"/admin/sections/{a.Id}", new { name = "Altfel" }));
        Assert.Equal("Altfel", renamed.Name);
        Assert.Equal(a.Slug, renamed.Slug);

        var all = await Read<List<SectionSummary>>(await _app.CreateClient().GetAsync("/sections"));
        var ids = all.Select(s => s.Id).ToList();
        ids.Remove(b.Id);
        ids.Insert(0, b.Id);
        var ordered = await Read<List<SectionSummary>>(await admin.PutAsJsonAsync("/admin/sections/order", new { ids }));
        Assert.Equal(b.Id, ordered[0].Id);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync("/admin/sections/order", new { ids = new[] { b.Id } })).StatusCode);
    }

    [Fact]
    public async Task Every_admin_route_refuses_someone_who_is_not_an_administrator()
    {
        var admin = await _app.AdminAsync();
        var (client, _, _) = await MemberAsync(admin);

        var routes = _app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/admin", StringComparison.Ordinal) == true)
            .SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods
                .Select(m => (Method: m, Path: e.RoutePattern.RawText!
                    .Replace("{id:guid}", Guid.Empty.ToString()).Replace("{id:int}", "1"))))
            .ToList();
        Assert.NotEmpty(routes);

        var allowed = new List<string>();
        foreach (var (method, path) in routes)
        {
            var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (method is "POST" or "PUT" or "PATCH")
            {
                request.Content = JsonContent.Create(new { });
            }

            var status = (await client.SendAsync(request)).StatusCode;
            if (status != HttpStatusCode.Forbidden)
            {
                allowed.Add($"{method} {path} -> {(int)status}");
            }
        }

        Assert.True(allowed.Count == 0, "Not refused:\n" + string.Join("\n", allowed));
    }
}
