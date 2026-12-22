using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Maranatha.Api.Contracts;
using Maranatha.Domain;
using static Maranatha.Api.Tests.MaranathaAppFactory;

namespace Maranatha.Api.Tests;

/// <summary>
/// Accounts (sign-up, invitation links, temporary passwords), roles and permissions, and the
/// section pages a scoped permission applies to.
/// </summary>
public sealed class AccountsAndRolesTests : IClassFixture<MaranathaAppFactory>
{
    private readonly MaranathaAppFactory _app;

    public AccountsAndRolesTests(MaranathaAppFactory app) => _app = app;

    private static string NewEmail() => $"u{Guid.NewGuid():N}@maranatha.test";

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private async Task<AccountInfo> MeAsync(HttpClient client) => await Read<AccountInfo>(await client.GetAsync("/me"));

    private async Task<SectionPage> SectionAsync(HttpClient admin, string name) =>
        await Read<SectionPage>(await admin.PostAsJsonAsync("/admin/sections", new { name }, Json));

    private async Task<RoleDto> RoleAsync(HttpClient admin, string name, params GrantDto[] permissions) =>
        await Read<RoleDto>(await admin.PostAsJsonAsync("/admin/roles", new { name, permissions }, Json));

    /// <summary>An account made by an admin with a temporary password and these roles, signed in.</summary>
    private async Task<(HttpClient Client, Guid Id, string Email)> MemberAsync(HttpClient admin, params Guid[] roleIds)
    {
        var email = NewEmail();
        var created = await Read<UserCreated>(await admin.PostAsJsonAsync("/admin/users",
            new { email, displayName = "Membru", password = "temporar1", roleIds }, Json));
        return (await _app.SignInAsync(email, "temporar1"), created.User.Id, email);
    }

    private static object Content(string body) => new { summary = "Despre noi", bodyHtml = body };

    [Fact]
    public async Task Anyone_can_sign_up_and_gets_an_account_with_no_roles()
    {
        var email = NewEmail();
        var signup = await _app.CreateClient().PostAsJsonAsync("/auth/signup",
            new { email, password = "parola-mea", displayName = "Ana" });
        Assert.Equal(HttpStatusCode.NoContent, signup.StatusCode);

        var client = await _app.SignInAsync(email, "parola-mea");
        var me = await MeAsync(client);
        Assert.Equal("Ana", me.DisplayName);
        Assert.False(me.IsAdmin);
        Assert.False(me.MustChangePassword);
        Assert.Empty(me.Roles);
        Assert.Empty(me.Permissions);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/admin/users")).StatusCode);
    }

    [Fact]
    public async Task Identity_register_is_not_offered()
    {
        var response = await _app.CreateClient().PostAsJsonAsync("/auth/register", new { email = NewEmail(), password = "parola-mea" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Sign_up_explains_what_is_wrong_in_romanian()
    {
        var response = await _app.CreateClient().PostAsJsonAsync("/auth/signup",
            new { email = MaranathaAppFactory.AdminEmail, password = "123", displayName = "" });
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(problem.GetProperty("errors").TryGetProperty("displayName", out _));
    }

    [Fact]
    public async Task An_account_made_with_a_temporary_password_signs_in_and_is_asked_for_its_own()
    {
        var admin = await _app.AdminAsync();
        var membru = await RoleAsync(admin, $"Membru {Guid.NewGuid():N}");
        var (client, id, email) = await MemberAsync(admin, membru.Id);

        var me = await MeAsync(client);
        Assert.True(me.MustChangePassword);
        Assert.Equal([membru.Name], me.Roles.Select(r => r.Name));
        Assert.Empty(me.Permissions);
        Assert.Equal(AccountState.TemporaryPassword,
            (await Read<UserRow>(await admin.GetAsync($"/admin/users/{id}"))).State);

        var changed = await client.PostAsJsonAsync("/auth/manage/info", new { oldPassword = "temporar1", newPassword = "a-mea-acum" });
        Assert.True(changed.IsSuccessStatusCode, await changed.Content.ReadAsStringAsync());

        Assert.False((await MeAsync(await _app.SignInAsync(email, "a-mea-acum"))).MustChangePassword);
        Assert.Equal(AccountState.Active, (await Read<UserRow>(await admin.GetAsync($"/admin/users/{id}"))).State);
    }

    [Fact]
    public async Task An_account_made_without_a_password_gets_a_link_to_choose_one()
    {
        var admin = await _app.AdminAsync();
        var email = NewEmail();
        var created = await Read<UserCreated>(await admin.PostAsJsonAsync("/admin/users", new { email, displayName = "Ion" }, Json));

        Assert.Equal(AccountState.Invited, created.User.State);
        Assert.NotNull(created.Invite);
        Assert.StartsWith("https://site.test/cont/activare?token=", created.Invite!.Url);
        var token = created.Invite.Url[(created.Invite.Url.IndexOf("token=", StringComparison.Ordinal) + 6)..];

        var anonymous = _app.CreateClient();
        var info = await Read<InviteInfo>(await anonymous.GetAsync($"/invites/{token}"));
        Assert.Equal(email, info.Email);

        var accepted = await anonymous.PostAsJsonAsync($"/invites/{token}/accept", new { password = "aleasa-de-mine" });
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        Assert.False((await MeAsync(await _app.SignInAsync(email, "aleasa-de-mine"))).MustChangePassword);

        // Used once; gone after.
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/invites/{token}")).StatusCode);
        Assert.Equal(AccountState.Active, (await Read<UserRow>(await admin.GetAsync($"/admin/users/{created.User.Id}"))).State);
    }

    [Fact]
    public async Task A_new_link_ends_the_previous_one()
    {
        var admin = await _app.AdminAsync();
        var created = await Read<UserCreated>(await admin.PostAsJsonAsync("/admin/users", new { email = NewEmail() }, Json));
        var second = await Read<InviteLink>(await admin.PostAsync($"/admin/users/{created.User.Id}/invite", null));

        var anonymous = _app.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/invites/{created.Invite!.Url.Split("token=")[1]}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"/invites/{second.Url.Split("token=")[1]}")).StatusCode);
    }

    [Fact]
    public async Task A_role_scoped_to_one_section_edits_that_page_and_no_other()
    {
        var admin = await _app.AdminAsync();
        var tineret = await SectionAsync(admin, "Tineret");
        var muzica = await SectionAsync(admin, "Muzică");
        var role = await RoleAsync(admin, $"Tineret {Guid.NewGuid():N}", new GrantDto(Permissions.SectionEdit, tineret.Id));
        var (client, _, _) = await MemberAsync(admin, role.Id);

        var me = await MeAsync(client);
        Assert.Equal([new AccountGrant(Permissions.SectionEdit, tineret.Id, tineret.Slug, "Tineret")], me.Permissions);

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/sections/{tineret.Id}", Content("<p>Salut</p>"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/sections/{muzica.Id}", Content("<p>Nu</p>"))).StatusCode);
        Assert.Equal("<p>Salut</p>", (await Read<SectionPage>(await _app.CreateClient().GetAsync($"/sections/{tineret.Slug}"))).BodyHtml);
    }

    [Fact]
    public async Task A_role_on_every_section_edits_them_all()
    {
        var admin = await _app.AdminAsync();
        var a = await SectionAsync(admin, "Comitet");
        var b = await SectionAsync(admin, "Pastor");
        var role = await RoleAsync(admin, $"Redactor {Guid.NewGuid():N}", new GrantDto(Permissions.SectionEdit, null));
        var (client, _, _) = await MemberAsync(admin, role.Id);

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/sections/{a.Id}", Content("<p>1</p>"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/sections/{b.Id}", Content("<p>2</p>"))).StatusCode);
    }

    [Fact]
    public async Task A_label_role_grants_nothing()
    {
        var admin = await _app.AdminAsync();
        var section = await SectionAsync(admin, "Diaconie");
        var prezbiter = await RoleAsync(admin, $"Prezbiter {Guid.NewGuid():N}");
        var (client, _, _) = await MemberAsync(admin, prezbiter.Id);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/sections/{section.Id}", Content("<p>x</p>"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/admin/roles")).StatusCode);
    }

    [Fact]
    public async Task Changing_a_role_applies_at_once_to_tokens_already_issued()
    {
        var admin = await _app.AdminAsync();
        var section = await SectionAsync(admin, "Muzica veche");
        var name = $"Muzicieni {Guid.NewGuid():N}";
        var role = await RoleAsync(admin, name, new GrantDto(Permissions.SectionEdit, section.Id));
        var (client, _, _) = await MemberAsync(admin, role.Id);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/sections/{section.Id}", Content("<p>a</p>"))).StatusCode);

        await Read<RoleDto>(await admin.PutAsJsonAsync($"/admin/roles/{role.Id}", new { name, permissions = Array.Empty<object>() }, Json));

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/sections/{section.Id}", Content("<p>b</p>"))).StatusCode);
    }

    [Fact]
    public async Task Making_someone_an_administrator_and_undoing_it_apply_at_once()
    {
        var admin = await _app.AdminAsync();
        var roles = await Read<List<RoleDto>>(await admin.GetAsync("/admin/roles"));
        var administrator = roles.Single(r => r.IsSystem);
        var (client, id, _) = await MemberAsync(admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/admin/users")).StatusCode);

        await Read<UserRow>(await admin.PutAsJsonAsync($"/admin/users/{id}", new { displayName = "Marc", roleIds = new[] { administrator.Id } }, Json));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/users")).StatusCode);
        Assert.True((await MeAsync(client)).IsAdmin);

        await Read<UserRow>(await admin.PutAsJsonAsync($"/admin/users/{id}", new { displayName = "Marc", roleIds = Array.Empty<Guid>() }, Json));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/admin/users")).StatusCode);
    }

    [Fact]
    public async Task Nobody_removes_their_own_administrator_role_or_account()
    {
        var admin = await _app.AdminAsync();
        var me = await MeAsync(admin);

        var demote = await admin.PutAsJsonAsync($"/admin/users/{me.Id}", new { displayName = "Sebastian", roleIds = Array.Empty<Guid>() }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, demote.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/admin/users/{me.Id}")).StatusCode);
        Assert.True((await MeAsync(admin)).IsAdmin);
    }

    [Fact]
    public async Task The_administrator_role_is_fixed()
    {
        var admin = await _app.AdminAsync();
        var administrator = (await Read<List<RoleDto>>(await admin.GetAsync("/admin/roles"))).Single(r => r.IsSystem);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync($"/admin/roles/{administrator.Id}", new { name = "Șef", permissions = Array.Empty<object>() }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/admin/roles/{administrator.Id}")).StatusCode);
    }

    [Theory]
    [InlineData("nu.exista", null, "permissions[0].permission")]
    [InlineData(Permissions.SectionEdit, 999999, "permissions[0].sectionId")]
    public async Task A_role_refuses_what_the_catalog_does_not_have(string permission, int? sectionId, string field)
    {
        var admin = await _app.AdminAsync();
        var response = await admin.PostAsJsonAsync("/admin/roles",
            new { name = $"Rol {Guid.NewGuid():N}", permissions = new[] { new { permission, sectionId } } }, Json);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), problem.ToString());
    }

    [Fact]
    public async Task Role_names_are_unique()
    {
        var admin = await _app.AdminAsync();
        var name = $"Diacon {Guid.NewGuid():N}";
        await RoleAsync(admin, name);

        var again = await admin.PostAsJsonAsync("/admin/roles", new { name = name.ToUpperInvariant() }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
    }

    [Fact]
    public async Task Deleting_a_section_takes_what_was_granted_on_it()
    {
        var admin = await _app.AdminAsync();
        var section = await SectionAsync(admin, "Temporară");
        var role = await RoleAsync(admin, $"Temp {Guid.NewGuid():N}", new GrantDto(Permissions.SectionEdit, section.Id));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/admin/sections/{section.Id}")).StatusCode);

        var after = (await Read<List<RoleDto>>(await admin.GetAsync("/admin/roles"))).Single(r => r.Id == role.Id);
        Assert.Empty(after.Permissions);
    }

    [Fact]
    public async Task A_page_keeps_only_safe_html()
    {
        var admin = await _app.AdminAsync();
        var section = await SectionAsync(admin, "Sanitizare");

        var saved = await Read<SectionPage>(await admin.PutAsJsonAsync($"/sections/{section.Id}",
            Content("<p onclick=\"x()\">Bun<script>alert(1)</script> <a href=\"javascript:x\">link</a></p>"), Json));

        Assert.DoesNotContain("script", saved.BodyHtml);
        Assert.DoesNotContain("onclick", saved.BodyHtml);
        Assert.DoesNotContain("javascript", saved.BodyHtml);
        Assert.Contains("Bun", saved.BodyHtml);
    }

    [Fact]
    public async Task A_deleted_account_is_signed_out_at_once()
    {
        var admin = await _app.AdminAsync();
        var (client, id, _) = await MemberAsync(admin);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/admin/users/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/me")).StatusCode);
    }

    [Fact]
    public async Task Nobody_signed_in_reads_pages_and_nothing_else()
    {
        var admin = await _app.AdminAsync();
        var section = await SectionAsync(admin, "Publică");
        var anonymous = _app.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/sections")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"/sections/{section.Slug}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/admin/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PutAsJsonAsync($"/sections/{section.Id}", Content("<p>x</p>"))).StatusCode);
    }

    [Fact]
    public async Task An_administrator_gives_a_temporary_password_to_someone_who_forgot_theirs()
    {
        var admin = await _app.AdminAsync();
        var (_, id, email) = await MemberAsync(admin);

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PostAsJsonAsync($"/admin/users/{id}/password", new { password = "uitata-noua" })).StatusCode);
        Assert.True((await MeAsync(await _app.SignInAsync(email, "uitata-noua"))).MustChangePassword);
    }
}
