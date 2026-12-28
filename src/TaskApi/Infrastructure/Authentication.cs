using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

namespace TaskApi.Infrastructure;

public static class Authentication
{
    internal static TokenValidationParameters Parameters(string issuer, string audience) => new()
    {
        ValidateIssuerSigningKey = true,
        RequireSignedTokens = true,
        ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
        ValidateIssuer = true,
        ValidIssuer = issuer,
        IssuerValidator = (actual, _, _) => actual == issuer ? actual : throw new SecurityTokenInvalidIssuerException(),
        ValidateAudience = true,
        ValidAudience = audience,
        IgnoreTrailingSlashWhenValidatingAudience = false,
        ValidateLifetime = true,
        RequireExpirationTime = true,
        ClockSkew = TimeSpan.FromSeconds(10)
    };

    public static void AddIdentity(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        var issuer = config["Auth:Issuer"]?.TrimEnd('/') ?? throw new InvalidOperationException("Auth:Issuer is required.");
        var audience = config["Auth:Audience"] ?? "task-api";
        var metadata = config["Auth:MetadataAddress"] ?? issuer + "/.well-known/openid-configuration";
        var development = builder.Environment.IsDevelopment();
        if (!development && (!issuer.StartsWith("https://", StringComparison.Ordinal) ||
            !metadata.StartsWith("https://", StringComparison.Ordinal)))
            throw new InvalidOperationException("HTTPS is required.");

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.Authority = issuer;
            options.MetadataAddress = metadata;
            options.MapInboundClaims = false;
            options.RequireHttpsMetadata = !development;
            options.IncludeErrorDetails = false;
            options.SaveToken = false;
            options.TokenValidationParameters = Parameters(issuer, audience);
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    if (context.Principal?.FindFirst("typ")?.Value != "Bearer" ||
                        string.IsNullOrWhiteSpace(context.Principal.FindFirst("sub")?.Value))
                        context.Fail("Access token required.");
                    return Task.CompletedTask;
                }
            };
        });
        builder.Services.AddAuthorization(options =>
        {
            options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser()
                .RequireClaim("task_roles", "task-user").Build();
            options.FallbackPolicy = options.DefaultPolicy;
        });
        builder.Services.AddSingleton<IAuthorizationHandler, AccessHandler>();
        builder.Services.AddScoped<RequestScope>();
        if (!development) return;
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(options =>
        {
            options.DescribeAllParametersInCamelCase();
            options.SupportNonNullableReferenceTypes();
            options.SchemaFilter<ContractSchema>();
            options.OperationFilter<RouteDocumentation>();
            options.SwaggerDoc("v1", new OpenApiInfo { Title = "Project Tasks", Version = "v1" });
            options.AddSecurityDefinition("oidc", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows
                {
                    AuthorizationCode = new OpenApiOAuthFlow
                    {
                        AuthorizationUrl = new Uri(issuer + "/protocol/openid-connect/auth"),
                        TokenUrl = new Uri(issuer + "/protocol/openid-connect/token"),
                        Scopes = new Dictionary<string, string> { ["openid"] = "OpenID Connect" }
                    }
                }
            });
            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("oidc", document)] = ["openid"]
            });
        });
    }
}
