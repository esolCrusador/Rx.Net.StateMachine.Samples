using Shouldly;
using FoblexFlowEditor;
using Xunit;

namespace FoblexFlowEditor.Tests;

/// <summary>
/// Interpreter unit tests. This sample has no persistence, so there is no
/// Slow tier — the HTTP tests in <see cref="GraphApiTests"/> cover the API
/// surface over real HTTP instead (all Fast).
/// </summary>
[Trait("Category", "Fast")]
public sealed class GraphInterpreterTests
{
    [Fact]
    public void PaidFlow_RoutesThroughForeachAndParallel()
    {
        var result = GraphInterpreter.Run(SampleGraph.Create(), "paid");

        result.Status.ShouldBe("completed");
        result.Trace.Take(3).Select(t => t.NodeId).ShouldBe(["entry", "route", "msg-paid"]);

        // Foreach: one message per channel item.
        result.Outputs.ShouldContain("Sent via email");
        result.Outputs.ShouldContain("Sent via sms");
        result.Outputs.ShouldContain("Sent via push");

        // Parallel: both branches ran.
        result.Outputs.ShouldContain(o => o.StartsWith("Audit log entry"));
        result.Outputs.ShouldContain(o => o.StartsWith("Invoice issued"));
    }

    [Fact]
    public void FailedFlow_ShortCircuitsToSupportMessage()
    {
        var result = GraphInterpreter.Run(SampleGraph.Create(), "failed");

        result.Status.ShouldBe("completed");
        result.Outputs.ShouldBe(["Payment failed (failed) — notify support"]);
    }

    [Fact]
    public void UnknownValue_FallsBackToDefaultExit()
    {
        var result = GraphInterpreter.Run(SampleGraph.Create(), "whatever");

        result.Status.ShouldBe("completed");
        result.Outputs.ShouldBe(["Unknown status (whatever) — manual review"]);
    }

    [Fact]
    public void Cycle_FailsOnStepBudget()
    {
        var graph = new FlowGraph
        {
            EntryPointId = "entry",
            Nodes =
            [
                Node("entry", "entry", 0, [Exit("e-out", "a")]),
                Node("a", "message", 1, [Exit("a-out", "b")], text: "A {input}"),
                Node("b", "message", 2, [Exit("b-out", "a")], text: "B {input}"),
            ],
        };

        var result = GraphInterpreter.Run(graph, "x");

        result.Status.ShouldStartWith("failed:step budget");
    }

    [Fact]
    public void UnknownTargetNode_Fails()
    {
        var graph = new FlowGraph
        {
            EntryPointId = "entry",
            Nodes =
            [
                Node("entry", "entry", 0, [Exit("e-out", "missing")]),
            ],
        };

        var result = GraphInterpreter.Run(graph, "x");

        result.Status.ShouldBe("failed:unknown node 'missing'");
    }

    private static StepExit Exit(string exitId, string to) =>
        new() { ExitId = exitId, ToStepId = to };

    private static FlowNode Node(string id, string type, int x, IReadOnlyList<StepExit> exits, string? text = null) =>
        new()
        {
            Id = id,
            Type = type,
            Name = id,
            Position = new Point(x * 100, 0),
            Text = text,
            Exits = exits,
        };
}
