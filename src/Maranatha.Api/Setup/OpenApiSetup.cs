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
                // Non-nullable properties are required and nullable ones optional, so the generated
                // TypeScript says `title: string` and `coverUrl?: string | null`. (.NET alone marks
                // every constructor parameter required, nullable or not: a request would then have
                // to send every field.)
                if (context.JsonPropertyInfo is null && schema.Properties is { Count: > 0 })
                {
                    foreach (var property in context.JsonTypeInfo.Properties)
                    {
                        if (!schema.Properties.ContainsKey(property.Name))
                        {
                            continue;
                        }

                        if (property.IsGetNullable)
                        {
                            schema.Required?.Remove(property.Name);
                        }
                        else
                        {
                            (schema.Required ??= new HashSet<string>()).Add(property.Name);
                        }
                    }
                }

                // The web defaults also READ numbers written as strings, and say so ("integer" or
                // "string" plus a pattern). The API always writes numbers: document that, or the
                // site gets `total: number | string`.
                if (schema.Type is { } type
                    && (type & (JsonSchemaType.Integer | JsonSchemaType.Number)) != 0
                    && (type & JsonSchemaType.String) != 0)
                {
                    schema.Type = type & ~JsonSchemaType.String;
                    schema.Pattern = null;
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
