using LinqToDB;
using LinqToDB.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SoundWords.Data;

namespace SoundWords.Tools;

/// <summary>
/// Asks the database of the recordings and the database of the users for an
/// answer. Most sites use one database for both.
/// </summary>
public sealed class DatabaseHealthCheck : IHealthCheck
{
    private readonly IConfiguration _configuration;

    public DatabaseHealthCheck(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
                                                          CancellationToken cancellationToken = default)
    {
        string provider = SoundWordsDb.GetProvider(_configuration["DB_TYPE"]!);
        string main = _configuration["CONNECTION_STRING"]!;
        string users = _configuration["CONNECTION_STRING_USERS"] ?? main;

        foreach (string connectionString in new[] { main, users }.Distinct())
        {
            await using DataConnection db = new(new DataOptions().UseConnectionString(provider, connectionString));
            await db.ExecuteAsync<int>("SELECT 1", cancellationToken);
        }

        return HealthCheckResult.Healthy();
    }
}
