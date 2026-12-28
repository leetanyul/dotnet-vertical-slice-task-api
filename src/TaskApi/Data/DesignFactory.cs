using Microsoft.EntityFrameworkCore.Design;

namespace TaskApi.Data;

public sealed class DesignFactory : IDesignTimeDbContextFactory<TaskDb>
{
    public TaskDb CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Tasks");
        return new TaskDb(new DbContextOptionsBuilder<TaskDb>().UseNpgsql(connection)
            .UseSnakeCaseNamingConvention().Options);
    }
}
