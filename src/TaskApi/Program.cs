using System.Text.Json;
using System.Text.Json.Serialization;
using TaskApi.Features.History;
using TaskApi.Features.Members;
using TaskApi.Features.Organizations;
using TaskApi.Features.Projects;
using TaskApi.Features.Tasks;
using TaskApi.Features.Users;

var builder = WebApplication.CreateBuilder(args);
#if DEBUG
if (builder.Environment.IsDevelopment() && args.Contains("--TaskApi:IdeLaunch=true") &&
    System.Reflection.Assembly.GetEntryAssembly() == typeof(Program).Assembly)
{
    await LocalDebug.PrepareAsync(builder, args.Contains("--TaskApi:Standalone=true"));
}
#endif
builder.Logging.ClearProviders().AddJsonConsole();
builder.Logging.AddFilter("Microsoft", LogLevel.None).AddFilter("Npgsql", LogLevel.None);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(15));
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 32768);
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
    options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
});
builder.Services.AddValidatorsFromAssemblyContaining<Program>();
var connection = builder.Configuration.GetConnectionString("Tasks") ?? throw new InvalidOperationException("Database is required.");
builder.Services.AddScoped<TaskWriter>();
builder.Services.AddScoped<MemberWriter>();
builder.Services.AddSingleton<ApmTracing>();
builder.Services.AddSingleton<DatabaseTracing>();
builder.Services.AddDbContext<TaskDb>((services, options) =>
{
    options.UseNpgsql(connection).UseSnakeCaseNamingConvention();
    if (builder.Configuration.GetValue<bool>("Apm:Enabled"))
        options.AddInterceptors(services.GetRequiredService<DatabaseTracing>());
});
builder.AddIdentity();
var app = builder.Build();

if (app.Configuration.GetValue<bool>("Database:Migrate") || app.Configuration.GetValue<bool>("Demo:Seed"))
{
    await using var services = app.Services.CreateAsyncScope();
    var db = services.ServiceProvider.GetRequiredService<TaskDb>();
    if (app.Configuration.GetValue<bool>("Database:Migrate")) await db.Database.MigrateAsync();
    if (app.Configuration.GetValue<bool>("Demo:Seed"))
    {
        if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Demo requires Development.");
        await DemoSeed.PopulateAsync(db, app.Configuration.GetValue("Demo:Count", 1000), CancellationToken.None);
    }
}

var tracing = app.Services.GetRequiredService<ApmTracing>();
app.Use((HttpContext http, RequestDelegate next) => ApiError.HandleAsync(http, next, tracing));
app.UseStatusCodePages(context => ApiError.Problem(context.HttpContext, context.HttpContext.Response.StatusCode)
    .ExecuteAsync(context.HttpContext));
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Tasks v1");
        options.OAuthClientId("task-swagger");
        options.OAuthUsePkce();
        options.OAuthScopes("openid");
    });
}
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health/live", () => Results.Ok()).AllowAnonymous().ExcludeFromDescription();
app.MapGet("/health/ready", async (TaskDb db, CancellationToken ct) =>
{
    await db.Organizations.AnyAsync(ct);
    return Results.Ok();
}).AllowAnonymous().ExcludeFromDescription();

var api = app.MapGroup("/api/v1").RequireAuthorization();
var organization = api.MapGroup("/organizations/{organizationId:guid}").AddEndpointFilter<ScopeFilter>();
var project = organization.MapGroup("/projects/{projectId:guid}");
api.MapProfile();
api.MapOrganizations(organization);
organization.MapProjects(project);
organization.MapMembers(project);
organization.MapHistory(project);
project.MapTaskCommands();
project.MapTaskQueries();
await app.RunAsync();

public partial class Program;
