using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Hoshin.Tests.Statecharts;

public sealed class HostTests
{
    private const string OneStateChart = """
        {
          "entityType": "probe-chart",
          "version": 1,
          "dataSchema": { "type": "object" },
          "initial": "only",
          "states": { "only": { } }
        }
        """;

    [Fact]
    public async Task Anonymous_request_is_refused()
    {
        await using var host = await HostFixture.Start();
        using var anonymous = new HttpClient { BaseAddress = host.Client.BaseAddress };

        var response = await anonymous.GetAsync("/v1/entities");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Token_request_lists_entities()
    {
        await using var host = await HostFixture.Start();

        var response = await host.Client.GetAsync("/v1/entities");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        Assert.Empty(body["items"]!.AsArray());
    }

    [Fact]
    public async Task Store_survives_a_restart()
    {
        await using var host = await HostFixture.Start();
        await host.PublishDefinition(OneStateChart);
        var created = await host.Client.PostAsync("/v1/entities", new StringContent(
            new JsonObject { ["id"] = "survivor", ["definitionId"] = "probe-chart", ["data"] = new JsonObject() }.ToJsonString(),
            System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        await host.Restart();

        var entity = await host.Entity("survivor");
        Assert.Equal("survivor", entity["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Program_exits_2_without_a_token()
    {
        var hostDll = Path.Combine(AppContext.BaseDirectory, "Hoshin.Host.dll");
        Assert.True(File.Exists(hostDll), $"Hoshin.Host.dll not found at {hostDll}");
        var start = new ProcessStartInfo("dotnet") { RedirectStandardError = true, RedirectStandardOutput = true };
        start.ArgumentList.Add(hostDll);
        start.Environment.Remove("HOSHIN_HOST_TOKEN");
        start.Environment["Hoshin__StoreRoot"] = Path.Combine(Path.GetTempPath(), "hoshin-notoken-" + Guid.NewGuid().ToString("N"));
        start.Environment["Hoshin__Port"] = "1";

        using var process = Process.Start(start)!;
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(2, process.ExitCode);
        Assert.Contains("HOSHIN_HOST_TOKEN", stderr);
    }
}
