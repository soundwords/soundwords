using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SoundWords.Tools;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SoundWords.Tests.Smoke;

public class HealthTests
{
    [ClassDataSource<SoundWordsApp>(Shared = SharedType.PerTestSession)]
    public required SoundWordsApp App { get; init; }

    [Test]
    [Arguments("/health/live")]
    [Arguments("/health/ready")]
    public async Task A_running_app_is_healthy(string path)
    {
        HttpResponseMessage response = await App.Factory.CreateClient().GetAsync(path);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("Healthy");
    }

    [Test]
    public async Task Without_its_database_the_app_is_alive_but_not_ready()
    {
        await using WebApplicationFactory<Program> factory = App.Factory.WithWebHostBuilder(
            builder => builder.ConfigureTestServices(
                services => services.Configure<HealthCheckServiceOptions>(
                    options => options.Registrations.Single(r => r.Name == "database").Factory = _ => new DatabaseHealthCheck(LostDatabase()))));
        HttpClient client = factory.CreateClient();

        HttpResponseMessage live = await client.GetAsync("/health/live");
        HttpResponseMessage ready = await client.GetAsync("/health/ready");

        await Assert.That(live.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(ready.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
        await Assert.That(await ready.Content.ReadAsStringAsync()).IsEqualTo("Unhealthy");
    }

    private static IConfiguration LostDatabase() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
                                   {
                                       ["DB_TYPE"] = "SQLite",
                                       ["CONNECTION_STRING"] = $"Data Source={Path.Combine(Path.GetTempPath(), "no-such-folder", "lost.db")}"
                                   })
            .Build();
}
