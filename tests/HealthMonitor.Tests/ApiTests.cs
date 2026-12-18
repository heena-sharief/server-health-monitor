using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HealthMonitor.Tests;

/// <summary>
/// End-to-end tests: start the real API in memory (no sample data, in-memory storage)
/// and call it over HTTP the way the collector and dashboard do.
/// </summary>
public class ApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ApiTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Storage:Provider", "InMemory");
            b.UseSetting("Storage:SeedSampleData", "false");
            b.UseSetting("Collector:ApiKey", "test-key");
        });
    }

    private static object ValidCheck(string server) => new
    {
        serverName = server,
        collectedAtUtc = DateTime.UtcNow,
        cpuPercent = 20,
        memoryPercent = 40,
        uptimeHours = 10,
        disks = new[] { new { drive = "C:", sizeGb = 100, freeGb = 50 } },
        services = new[] { new { name = "W3SVC", status = "Stopped" } },
        ports = Array.Empty<object>(),
        backup = (object?)null,
    };

    [Fact]
    public async Task Health_endpoint_is_up()
    {
        var response = await _factory.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Posting_without_the_api_key_is_rejected()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/checks", ValidCheck("no-key-01"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Posted_check_shows_up_with_its_alert()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        var post = await client.PostAsJsonAsync("/api/checks", ValidCheck("api-test-01"));
        Assert.Equal(HttpStatusCode.Created, post.StatusCode);

        var detail = await client.GetStringAsync("/api/servers/api-test-01");
        Assert.Contains("\"status\":\"Critical\"", detail);
        Assert.Contains("W3SVC", detail);
    }

    [Fact]
    public async Task Invalid_check_returns_400()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        var bad = new { serverName = "", collectedAtUtc = DateTime.UtcNow, cpuPercent = 500, memoryPercent = 10, uptimeHours = 1 };
        var response = await client.PostAsJsonAsync("/api/checks", bad);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_server_returns_404()
    {
        var response = await _factory.CreateClient().GetAsync("/api/servers/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
