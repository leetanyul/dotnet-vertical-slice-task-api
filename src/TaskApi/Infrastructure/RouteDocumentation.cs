using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace TaskApi.Infrastructure;

public sealed class ContractSchema : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema is not OpenApiSchema { Properties.Count: > 0 } model || context.Type.Assembly != typeof(Program).Assembly)
            return;
        model.Required = model.Properties.Keys.ToHashSet(StringComparer.Ordinal);
        if (!context.Type.Name.EndsWith("Command", StringComparison.Ordinal)) return;
        foreach (var (name, value) in model.Properties)
        {
            if (value is not OpenApiSchema field) continue;
            if (name == "version") field.Minimum = "1";
            if (name is "title" or "name" or "displayName")
            {
                field.MinLength = 1;
                field.MaxLength = name switch { "title" => 160, "displayName" => 60, _ => 100 };
                field.Description = "공백만 있는 문자열과 NUL 문자는 사용할 수 없습니다.";
            }
        }
    }
}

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
        var path = context.ApiDescription.RelativePath ?? "";
        var tasks = path.EndsWith("/tasks", StringComparison.Ordinal);
        var taskUpdate = path.Contains("/tasks/{taskId", StringComparison.Ordinal) && context.ApiDescription.HttpMethod == "PUT";
        var read = context.ApiDescription.HttpMethod == "GET";
        var history = path.EndsWith("/history", StringComparison.Ordinal) || path.EndsWith("/audit-events", StringComparison.Ordinal);
        if (history) operation.Description = "최신순으로 한 페이지에 최대 50건을 반환합니다.";
        if (path.Contains("/members/{userId", StringComparison.Ordinal) && context.ApiDescription.HttpMethod == "PUT")
            operation.Description = path.Contains("/projects/", StringComparison.Ordinal)
                ? "프로젝트 역할은 Viewer 또는 Member입니다."
                : "Owner 변경은 불가하며 Admin 권한은 Owner만 부여하거나 회수할 수 있습니다.";
        foreach (var parameter in operation.Parameters.OfType<OpenApiParameter>())
        {
            if (parameter.In != ParameterLocation.Query || parameter.Schema is not OpenApiSchema schema) continue;
            switch (parameter.Name)
            {
                case "page":
                case "pageSize":
                    schema.Minimum = "1";
                    schema.Maximum = parameter.Name == "page" ? "10000" : "100";
                    schema.Default = JsonValue.Create(parameter.Name == "page" ? 1 : 25);
                    break;
                case "search": schema.MaxLength = 80; break;
                case "sort": schema.Enum = [JsonValue.Create("newest"), JsonValue.Create("oldest"), JsonValue.Create("title")]; break;
            }
        }

        operation.Responses ??= new OpenApiResponses();
        if (operation.Responses.ContainsKey("201") || operation.Responses.ContainsKey("204"))
            operation.Responses.Remove("200");
        if (tasks && operation.Responses.TryGetValue("201", out var created) &&
            created.Content?["application/json"] is OpenApiMediaType body)
        {
            body.Example = JsonNode.Parse("""{"id":"00000000-0000-4000-8000-000000000001","version":1}""");
            if (operation.RequestBody?.Content?["application/json"] is OpenApiMediaType request)
                request.Example = JsonNode.Parse("""{"title":"릴리스 검토"}""");
        }
        if (tasks && operation.Responses.TryGetValue("200", out var page) && page.Content?["application/json"] is OpenApiMediaType list)
        {
            list.Example = JsonNode.Parse("""{"items":[],"page":1,"pageSize":25,"hasMore":false}""");
            operation.Description = "page는 1부터 시작하며 hasMore가 true이면 다음 페이지가 있습니다.";
        }

        foreach (var status in new[] { 400, 401, 403, 404, 409, 500, 503 })
        {
            if (status == 409 && read) continue;
            if (status == 400 && read && !tasks && !history) continue;
            var code = status switch
            {
                400 when tasks => "validation_failed",
                400 when history => "invalid_page",
                400 => "invalid_request",
                401 => "authentication_required",
                403 => "access_denied",
                404 => "resource_not_found",
                409 when taskUpdate => "stale_version",
                409 when path.EndsWith("/organizations", StringComparison.Ordinal) => "profile_required",
                409 when context.ApiDescription.HttpMethod == "DELETE" => "resource_in_use",
                409 => "already_exists",
                500 => "internal_error",
                _ => "dependency_unavailable"
            };
            var title = ReasonPhrases.GetReasonPhrase(status);
            string[] fields = status == 400 && tasks ? [context.ApiDescription.HttpMethod == "POST" ? "title" : "search"] : [];
            operation.Responses.TryAdd(status.ToString(), new OpenApiResponse
            {
                Description = title,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/problem+json"] = new()
                    {
                        Schema = context.SchemaGenerator.GenerateSchema(typeof(ProblemResponse), context.SchemaRepository),
                        Example = JsonSerializer.SerializeToNode(new ProblemResponse("urn:task-api:error:" + code, title,
                            status, code, "0123456789abcdef0123456789abcdef", fields), JsonSerializerOptions.Web)
                    }
                }
            });
        }
        foreach (var (status, value) in operation.Responses)
        {
            if (value is not OpenApiResponse response) continue;
            response.Headers ??= new Dictionary<string, IOpenApiHeader>();
            response.Headers["X-Trace-Id"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String } };
            if (status == "201")
                response.Headers["Location"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String } };
        }
    }

    private sealed record ProblemResponse(string Type, string Title, int Status, string Code, string TraceId, string[] Fields);
}
