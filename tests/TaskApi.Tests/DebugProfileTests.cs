#if DEBUG
using Npgsql;
using TaskApi.Infrastructure;

namespace TaskApi.Tests;

public class DebugProfileTests
{
    private static NpgsqlConnectionStringBuilder Settings(string host, string database) => new()
    {
        Host = host,
        Database = database,
        Username = "example",
        Password = "example"
    };

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("192.0.2.1,127.0.0.1")]
    public void IdeRejectsLocalOrAmbiguousHosts(string host)
    {
        var settings = Settings(host, "sandbox_task_dotnet_dev");
        Assert.Throws<InvalidOperationException>(() => LocalDebug.ValidateTarget(settings.ConnectionString, false));
    }

    [Fact]
    public void OnlyStandaloneModeAllowsTheLocalDemo()
    {
        var settings = Settings("127.0.0.1", "sandbox_task_dev");
        settings.Port = 15483;
        Assert.Throws<InvalidOperationException>(() => LocalDebug.ValidateTarget(settings.ConnectionString, false));
        Assert.Equal("TaskApi.Standalone", LocalDebug.ValidateTarget(settings.ConnectionString, true).ApplicationName);
    }

    [Fact]
    public void SharedProfileRequiresDedicatedDatabaseAndRedactedErrors()
    {
        var settings = Settings("192.0.2.1", "sandbox_task_test");
        Assert.Throws<InvalidOperationException>(() => LocalDebug.ValidateTarget(settings.ConnectionString, false));
        settings.Database = "sandbox_task_dotnet_dev";
        Assert.Equal("TaskApi.VisualStudio", LocalDebug.ValidateTarget(settings.ConnectionString, false).ApplicationName);
        settings.IncludeErrorDetail = true;
        Assert.Throws<InvalidOperationException>(() => LocalDebug.ValidateTarget(settings.ConnectionString, false));
    }
}
#endif
