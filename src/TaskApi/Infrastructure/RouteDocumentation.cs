using System.Text.RegularExpressions;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace TaskApi.Infrastructure;

public sealed class RouteDocumentation : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        // 필터에서 소비하는 경로 변수는 Minimal API의 매개변수 목록에 자동으로 들어가지 않는다.
        operation.Parameters ??= [];
        foreach (Match match in Regex.Matches(context.ApiDescription.RelativePath ?? "", @"\{(\w+)(?::guid)?\}"))
        {
            var name = match.Groups[1].Value;
            if (operation.Parameters.Any(p => p.Name == name && p.In == ParameterLocation.Path)) continue;
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = name,
                In = ParameterLocation.Path,
                Required = true,
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" }
            });
        }
        foreach (var status in new[] { "400", "401", "403", "404", "409", "503" })
        {
            operation.Responses ??= new OpenApiResponses();
            operation.Responses.TryAdd(status, new OpenApiResponse
            {
                Description = Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(int.Parse(status)),
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/problem+json"] = new() { Schema = context.SchemaGenerator.GenerateSchema(typeof(ProblemResponse), context.SchemaRepository) }
                }
            });
        }
    }

    private sealed record ProblemResponse(string Type, string Title, int Status, string Code, string TraceId, string[] Fields);
}
