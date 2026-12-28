using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace TaskApi.Tests;

internal static class TestSettings
{
    public static string Connection
    {
        get
        {
            var cs = Environment.GetEnvironmentVariable("TASK_TEST_CONNECTION")
                ?? throw new InvalidOperationException("Set TASK_TEST_CONNECTION to a disposable local database.");
            var options = new NpgsqlConnectionStringBuilder(cs);
            if (options.Host is not ("127.0.0.1" or "localhost") || options.Database != "sandbox_task_test")
                throw new InvalidOperationException("Only local sandbox_task_test is supported.");
            return cs;
        }
    }
}

public sealed class TestHost(bool offline = false) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var port = int.Parse(Environment.GetEnvironmentVariable("KEYCLOAK_PORT") ?? "18183");
        builder.UseEnvironment("Development").UseSetting("Apm:Enabled", "false")
            .UseSetting("ConnectionStrings:Tasks", offline ? "Host=127.0.0.1;Port=1;Database=sandbox_task_test;Timeout=1" : TestSettings.Connection)
            .UseSetting("Auth:Issuer", $"http://localhost:{port}/realms/tasks").UseSetting("Auth:Audience", "task-api")
            .UseSetting("Auth:MetadataAddress", $"http://localhost:{port}/realms/tasks/.well-known/openid-configuration")
            .UseSetting("Database:Migrate", (!offline).ToString()).UseSetting("Demo:Seed", (!offline).ToString())
            .UseSetting("Demo:Count", "100000");
    }
}

[CollectionDefinition("Local stack", DisableParallelization = true)]
public class LocalStack : ICollectionFixture<StackFixture>;

public sealed class StackFixture : IAsyncLifetime
{
    internal TestHost Host { get; } = new();
    internal HttpClient Client { get; private set; } = null!;
    private readonly Dictionary<string, string> _tokens = new();

    public string Token(string name) => _tokens[name];

    public async Task InitializeAsync()
    {
        Client = Host.CreateClient();
        var users = new[] { "alice", "bob", "carol", "dave", "eve", "guest" };
        var tokens = await Task.WhenAll(users.Select(DemoLogin.TokenAsync));
        for (var i = 0; i < users.Length; i++) _tokens[users[i]] = tokens[i];
    }

    public async Task<JsonElement> CallAsync(string user, string method, string url, int expected = 200, object? body = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/v1" + url);
        if (user != "") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.GetValueOrDefault(user, "invalid"));
        if (body != null) request.Content = JsonContent.Create(body);
        using var response = await Client.SendAsync(request);
        var content = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == expected, $"{method} {url} expected {expected}, got {(int)response.StatusCode}");
        if (expected == 204) return default;
        using var json = JsonDocument.Parse(content);
        if (expected >= 400)
        {
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(expected, json.RootElement.GetProperty("status").GetInt32());
            Assert.Equal(response.Headers.GetValues("X-Trace-Id").Single(), json.RootElement.GetProperty("traceId").GetString());
            Assert.False(string.IsNullOrEmpty(json.RootElement.GetProperty("code").GetString()));
            Assert.DoesNotContain("Bearer ", content);
        }
        return json.RootElement.Clone();
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
    }
}
