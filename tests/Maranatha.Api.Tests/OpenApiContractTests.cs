using System.Text.Json;

namespace Maranatha.Api.Tests;

/// <summary>
/// openapi/v1.json is the contract maranatha-web generates its types from. These tests keep the
/// committed file equal to what the API serves, and refuse an endpoint that doesn't say what it
/// returns (an untyped <c>Results.Ok(...)</c> documents a 200 with no body, which the site would
/// then type as nothing).
/// </summary>
public sealed class OpenApiContractTests : IClassFixture<MaranathaAppFactory>
{
    private readonly MaranathaAppFactory _app;

    public OpenApiContractTests(MaranathaAppFactory app) => _app = app;

    [Fact]
    public async Task The_committed_contract_is_what_the_api_serves()
    {
        var served = Normalize(await _app.CreateClient().GetStringAsync("/openapi/v1.json"));
        var path = ContractPath();
        var committed = File.Exists(path) ? Normalize(await File.ReadAllTextAsync(path)) : "";

        if (served == committed)
        {
            return;
        }

        // Rewrite it, so running the tests locally is all it takes to update the contract.
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, served);
        Assert.Fail("openapi/v1.json did not match the API and has been rewritten: review the diff and commit it. "
            + "(In CI this means the PR changed an endpoint without committing the new contract: run "
            + "`dotnet test` locally and commit openapi/v1.json.)");
    }

    [Fact]
    public async Task Every_endpoint_says_what_it_returns()
    {
        using var document = JsonDocument.Parse(await _app.CreateClient().GetStringAsync("/openapi/v1.json"));
        var untyped = new List<string>();

        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                var responses = operation.Value.GetProperty("responses").EnumerateObject().ToList();
                var success = responses.Where(r => r.Name.StartsWith('2')).ToList();
                var described = success.Count > 0 && success.All(r =>
                    r.Name == "204"
                    || (r.Value.TryGetProperty("content", out var content)
                        && content.EnumerateObject().All(media =>
                            !media.Name.Contains("json") || media.Value.TryGetProperty("schema", out _))
                        && content.EnumerateObject().Any()));

                if (!described)
                {
                    untyped.Add($"{operation.Name.ToUpperInvariant()} {path.Name}");
                }
            }
        }

        Assert.True(untyped.Count == 0,
            "These endpoints don't document their success response; return TypedResults (or add "
            + ".Produces<T>()) so the site's generated types know the shape:\n  " + string.Join("\n  ", untyped));
    }

    [Fact]
    public async Task The_docs_page_is_served_where_the_document_is()
    {
        var response = await _app.CreateClient().GetAsync("/docs");

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    private static string Normalize(string json) => json.Replace("\r\n", "\n").TrimEnd() + "\n";

    /// <summary>openapi/v1.json at the repository root (found from the test's bin folder).</summary>
    private static string ContractPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Maranatha.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "openapi", "v1.json");
    }
}
