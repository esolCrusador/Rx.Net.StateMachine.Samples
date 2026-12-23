namespace FoblexFlowEditor;

/// <summary>
/// Wire shape shared with the Angular editor. Mirrors the production Wisk
/// scenario model (<c>IStep</c>/<c>IStepExit</c>): a step has typed exits,
/// each exit either is unconnected (<see cref="StepExit.ToStepId"/> null) or
/// points at the next step. Positions are canvas coordinates for Foblex.
/// </summary>
public sealed class FlowGraph
{
    public required string EntryPointId { get; init; }
    public required IReadOnlyList<FlowNode> Nodes { get; init; }
}

public sealed class FlowNode
{
    public required string Id { get; init; }

    /// <summary>entry | message | switch | parallel | foreach | end</summary>
    public required string Type { get; init; }

    public required string Name { get; init; }

    /// <summary>Canvas position (Foblex fNodePosition).</summary>
    public required Point Position { get; init; }

    /// <summary>Message template; <c>{input}</c> is replaced by the incoming value.</summary>
    public string? Text { get; init; }

    /// <summary>Foreach items (one branch walk per item).</summary>
    public IReadOnlyList<string>? Items { get; init; }

    public IReadOnlyList<StepExit> Exits { get; init; } = [];
}

public sealed class StepExit
{
    /// <summary>Stable id of the exit handle (Foblex fOutputId).</summary>
    public required string ExitId { get; init; }

    /// <summary>Display name; for switch exits this is the value matched against the input.</summary>
    public string? Name { get; init; }

    public string? ToStepId { get; init; }
}

public sealed record Point(double X, double Y);

/// <summary>The sample scenario ("order notification") served to the editor.</summary>
public static class SampleGraph
{
    public static FlowGraph Create() => new()
    {
        EntryPointId = "entry",
        Nodes =
        [
            new()
            {
                Id = "entry", Type = "entry", Name = "Start",
                Position = new Point(40, 180),
                Exits = [new() { ExitId = "entry-out", ToStepId = "route" }],
            },
            new()
            {
                Id = "route", Type = "switch", Name = "Route by status",
                Position = new Point(240, 180),
                Exits =
                [
                    new() { ExitId = "route-paid", Name = "paid", ToStepId = "msg-paid" },
                    new() { ExitId = "route-failed", Name = "failed", ToStepId = "msg-failed" },
                    new() { ExitId = "route-default", Name = "default", ToStepId = "msg-review" },
                ],
            },
            new()
            {
                Id = "msg-paid", Type = "message", Name = "Payment received",
                Text = "Payment received ({input})",
                Position = new Point(470, 80),
                Exits = [new() { ExitId = "msg-paid-out", ToStepId = "notify" }],
            },
            new()
            {
                Id = "notify", Type = "foreach", Name = "Notify channels",
                Items = ["email", "sms", "push"],
                Position = new Point(470, 240),
                Exits =
                [
                    new() { ExitId = "notify-body", Name = "body", ToStepId = "msg-channel" },
                    new() { ExitId = "notify-next", Name = "next", ToStepId = "fanout" },
                ],
            },
            new()
            {
                Id = "msg-channel", Type = "message", Name = "Via channel",
                Text = "Sent via {input}",
                Position = new Point(700, 240),
                Exits = [new() { ExitId = "msg-channel-out", ToStepId = "end-branch" }],
            },
            new()
            {
                Id = "end-branch", Type = "end", Name = "Branch done",
                Position = new Point(930, 240),
            },
            new()
            {
                Id = "fanout", Type = "parallel", Name = "Audit + invoice",
                Position = new Point(700, 420),
                Exits =
                [
                    new() { ExitId = "fanout-audit", Name = "audit", ToStepId = "msg-audit" },
                    new() { ExitId = "fanout-invoice", Name = "invoice", ToStepId = "msg-invoice" },
                    new() { ExitId = "fanout-next", Name = "next", ToStepId = "end-final" },
                ],
            },
            new()
            {
                Id = "msg-audit", Type = "message", Name = "Write audit",
                Text = "Audit log entry for {input}",
                Position = new Point(930, 360),
                Exits = [new() { ExitId = "msg-audit-out", ToStepId = "end-audit" }],
            },
            new()
            {
                Id = "end-audit", Type = "end", Name = "Audit done",
                Position = new Point(1130, 360),
            },
            new()
            {
                Id = "msg-invoice", Type = "message", Name = "Issue invoice",
                Text = "Invoice issued for {input}",
                Position = new Point(930, 500),
                Exits = [new() { ExitId = "msg-invoice-out", ToStepId = "end-invoice" }],
            },
            new()
            {
                Id = "end-invoice", Type = "end", Name = "Invoice done",
                Position = new Point(1130, 500),
            },
            new()
            {
                Id = "msg-failed", Type = "message", Name = "Payment failed",
                Text = "Payment failed ({input}) — notify support",
                Position = new Point(470, 420),
                Exits = [new() { ExitId = "msg-failed-out", ToStepId = "end-final" }],
            },
            new()
            {
                Id = "msg-review", Type = "message", Name = "Needs review",
                Text = "Unknown status ({input}) — manual review",
                Position = new Point(470, 560),
                Exits = [new() { ExitId = "msg-review-out", ToStepId = "end-final" }],
            },
            new()
            {
                Id = "end-final", Type = "end", Name = "Done",
                Position = new Point(1130, 180),
            },
        ],
    };
}
