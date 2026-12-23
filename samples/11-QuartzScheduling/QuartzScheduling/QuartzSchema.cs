using Npgsql;

namespace QuartzScheduling;

/// <summary>
/// Applies the vendored Quartz PostgreSQL schema (<c>quartz_tables_postgres.sql</c>,
/// from quartznet/quartznet, Apache-2.0) when the QRTZ_* tables are absent.
/// Quartz itself never creates tables — AdoJobStore expects them to exist.
/// </summary>
public static class QuartzSchema
{
    public static async Task EnsureCreatedAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using (var probe = new NpgsqlCommand(
            "SELECT 1 FROM pg_tables WHERE tablename = 'qrtz_job_details'", connection))
        {
            if (await probe.ExecuteScalarAsync(cancellationToken) is not null)
            {
                return;
            }
        }

        var scriptPath = Path.Combine(AppContext.BaseDirectory, "quartz_tables_postgres.sql");
        var script = await File.ReadAllTextAsync(scriptPath, cancellationToken);

        // The whole script (DO block + CREATE TABLEs) is valid as one Npgsql batch.
        await using var command = new NpgsqlCommand(script, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
