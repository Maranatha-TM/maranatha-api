using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Scalar.AspNetCore;

namespace Maranatha.Api.Setup;

/// <summary>
/// The OpenAPI document is the contract with maranatha-web: the site's TypeScript types are
/// generated from <c>openapi/v1.json</c>, which <c>OpenApiContractTests</c> keeps equal to what
/// this code serves. So the document has to be exact, not just present.
/// </summary>
public static class OpenApiSetup
{
    public static IServiceCollection AddMaranathaOpenApi(this IServiceCollection services) =>
        services.AddOpenApi(o =>
        {
            o.AddDocumentTransformer((document, _, _) =>
            {
                document.Info = new OpenApiInfo
                {
                    Title = "Maranatha API",
                    Version = "v1",
                    Description = "The API of the Maranatha Timișoara church website (maranatha-web).",
                };
                // A served copy names the host it was fetched from; the committed one must not.
                document.Servers?.Clear();
                return Task.CompletedTask;
            });

            o.AddSchemaTransformer((schema, context, _) =>
            {
                // Every non-nullable property is required, so the generated TypeScript says
                // `title: string`, not `title?: string`. Nullable ones stay optional and say null.
                if (context.JsonPropertyInfo is null && schema.Properties is { Count: > 0 })
                {
                    foreach (var property in context.JsonTypeInfo.Properties)
                    {
                        if (!property.IsGetNullable && schema.Properties.ContainsKey(property.Name))
                        {
                            (schema.Required ??= new HashSet<string>()).Add(property.Name);
                        }
                    }
                }
                return Task.CompletedTask;
            });
        });

    /// <summary>
    /// The document (<c>/openapi/v1.json</c>) and its docs page (<c>/docs</c>): locally, in the
    /// tests, and wherever <c>OpenApi:Public</c> is true (stage). Prod serves neither.
    /// </summary>
    public static WebApplication MapMaranathaOpenApi(this WebApplication app)
    {
        if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing")
            || app.Configuration.GetValue<bool>("OpenApi:Public"))
        {
            app.MapOpenApi();
            app.MapScalarApiReference("/docs", o => o.WithTitle("Maranatha API"));
        }
        return app;
    }
}
