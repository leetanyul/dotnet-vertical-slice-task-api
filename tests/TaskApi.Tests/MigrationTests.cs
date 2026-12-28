using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using TaskApi.Data;

namespace TaskApi.Tests;

[Trait("Category", "Integration")]
public class MigrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyAndExistingSchemaReachCurrentModel(bool upgrade)
    {
        var schema = "migration_" + Guid.NewGuid().ToString("N");
        var builder = new NpgsqlConnectionStringBuilder(TestSettings.Connection) { SearchPath = schema, Pooling = false };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", connection);
        await create.ExecuteNonQueryAsync();
        try
        {
            await using var current = new NpgsqlCommand("SELECT current_schema()", connection);
            Assert.Equal(schema, await current.ExecuteScalarAsync());
            var options = new DbContextOptionsBuilder<TaskDb>().UseNpgsql(connection).UseSnakeCaseNamingConvention().Options;
            await using var db = new TaskDb(options);
            Assert.Empty(await db.Database.GetAppliedMigrationsAsync());
            var marker = Guid.NewGuid();
            if (upgrade)
            {
                await db.GetService<IMigrator>().MigrateAsync("20261228085718_InitialSchema");
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO organizations (id, name, is_deleted, created_at, updated_at)
                    VALUES ($1, 'Upgrade check', false, now(), now())
                    """, connection);
                insert.Parameters.AddWithValue(marker);
                await insert.ExecuteNonQueryAsync();
            }

            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.False(db.Database.HasPendingModelChanges());
            Assert.Equal(upgrade, await db.Organizations.AnyAsync(o => o.Id == marker && o.Name == "Upgrade check"));
            Assert.Empty(await db.WorkItems.Take(1).ToListAsync());
        }
        finally
        {
            await using var cleanup = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", connection);
            await cleanup.ExecuteNonQueryAsync();
        }
    }
}
