#if DEBUG
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace TaskApi.Infrastructure;

internal static class LocalDebug
{
    private const string _issuer = "http://localhost:18183/realms/tasks";

    internal static async Task PrepareAsync(WebApplicationBuilder builder, bool standalone)
    {
        // 일반 Development 실행과 테스트 호스트에는 F5 전용 연결 정보가 적용되지 않는다.
        var local = builder.Configuration.GetSection("TaskApiLocal");
        // 공유 DB 연결에 실패해도 다른 DB에 쓰지 않는다. 독립 데모는 명시적인 실행 인수로만 선택한다.
        var connection = standalone ? local.GetConnectionString("Tasks") : ReadProtectedConnection();
        var database = ValidateTarget(connection, standalone);

        if (local.GetValue("ManageServices", true))
            await StartServicesAsync(builder.Environment.ContentRootPath, standalone);

        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Tasks"] = database.ConnectionString,
            ["Auth:Issuer"] = _issuer,
            ["Auth:MetadataAddress"] = _issuer + "/.well-known/openid-configuration",
            ["Auth:Audience"] = "task-api",
            ["Database:Migrate"] = standalone.ToString(),
            ["Demo:Seed"] = "true",
            ["Demo:Count"] = "1000",
            ["Apm:Enabled"] = local["Apm:Enabled"] ?? "false"
        };
        foreach (var key in new[] { "Endpoint", "Authorization", "Environment", "ServiceName", "ServiceVersion", "SampleRate" })
            settings[$"Apm:{key}"] = local[$"Apm:{key}"];

        builder.Configuration.AddInMemoryCollection(settings);
    }

    internal static NpgsqlConnectionStringBuilder ValidateTarget(string? connection, bool standalone)
    {
        var database = new NpgsqlConnectionStringBuilder(connection);
        var valid = standalone
            ? database.Host == "127.0.0.1" && database.Port == 15483 && database.Database == "sandbox_task_dev"
            : database.Database == "sandbox_task_dotnet_dev" && IPAddress.TryParse(database.Host, out var ip) &&
                !IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip) &&
                !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any);
        if (!valid || database.IncludeErrorDetail || database.LogParameters || database.PersistSecurityInfo ||
            string.IsNullOrWhiteSpace(database.Username) || string.IsNullOrWhiteSpace(database.Password))
            throw new InvalidOperationException("Invalid TaskApi development database settings. See docs/visual-studio.md.");
        database.ApplicationName = standalone ? "TaskApi.Standalone" : "TaskApi.VisualStudio";
        database.MaxPoolSize = 12;
        return database;
    }

    private static string ReadProtectedConnection()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The shared development profile requires Windows.");
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SandboxDev", "task-api-dev-v1.dpapi");
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new InvalidOperationException("TaskApi development credentials unavailable. See docs/visual-studio.md.");
        }
    }

    private static async Task StartServicesAsync(string contentRoot, bool standalone)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Automatic service startup requires Windows.");

        var root = Path.GetFullPath(Path.Combine(contentRoot, "..", ".."));
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-File", "scripts/Start-DebugServices.ps1" }
        };
        if (standalone) start.ArgumentList.Add("-Standalone");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start local dependencies.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(140));
        await process.WaitForExitAsync(timeout.Token);
        if (process.ExitCode != 0)
            throw new InvalidOperationException("Check the Keycloak and API ports and docs/visual-studio.md.");
    }
}
#endif
