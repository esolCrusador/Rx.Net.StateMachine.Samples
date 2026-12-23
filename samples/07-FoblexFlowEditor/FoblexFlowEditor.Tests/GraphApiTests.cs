using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;
using Xunit;

namespace FoblexFlowEditor.Tests;

/// <summary>HTTP surface tests over <c>WebApplicationFactory</c> (Fast tier).</summary>
[Trait("Category", "Fast")]
public sealed class GraphApiTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _factory = new WebApplicationFactory<Program>();
        _client = _factory.CreateClient();
        await Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task GetGraph_ServesNodesWithExitsAndEntryPoint()
    {
        var response = await _client.GetAsync("/api/graph");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("entryPointId").GetString().ShouldBe("entry");

        var nodes = doc.RootElement.GetProperty("nodes");
        nodes.GetArrayLength().ShouldBeGreaterThanOrEqualTo(10);

        var hasConnectedExit = nodes.EnumerateArray().Any(n =>
            n.GetProperty("exits").EnumerateArray().Any(e =>
                e.GetProperty("toStepId").ValueKind != JsonValueKind.Null));
        hasConnectedExit.ShouldBeTrue();
    }

    [Fact]
    public async Task RunGraph_PaidCompletesWithChannelOutputs()
    {
        var response = await _client.PostAsJsonAsync("/api/graph/run", new { input = "paid" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("status").GetString().ShouldBe("completed");

        var outputs = doc.RootElement.GetProperty("outputs").EnumerateArray().Select(o => o.GetString()).ToList();
        outputs.ShouldContain("Sent via sms");
        outputs.ShouldContain(o => o!.StartsWith("Invoice issued"));
    }
}
