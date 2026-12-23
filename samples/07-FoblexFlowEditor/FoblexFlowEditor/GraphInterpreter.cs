namespace FoblexFlowEditor;

public sealed record TraceRecord(string NodeId, string Type, string? Output);

public sealed record RunResult(string Status, IReadOnlyList<TraceRecord> Trace, IReadOnlyList<string> Outputs);

/// <summary>
/// Simplified interpreter in the spirit of Wisk's
/// <c>ModuleScenarioWorkflow.BuildChain</c>: start at the entry node, execute
/// the node, follow the chosen exit to the next node, repeat.
///
/// Deliberate simplifications vs. production (see sample README):
/// <list type="bullet">
/// <item>synchronous in-memory walk — no persisted sessions, no parking on events;</item>
/// <item><c>parallel</c> branches walk sequentially (production uses scoped `WhenAll` flows — sample 04);</item>
/// <item><c>foreach</c> reuses the same exit-chasing walk per item.</item>
/// </list>
/// </summary>
public static class GraphInterpreter
{
    private const int MaxSteps = 100;

    public static RunResult Run(FlowGraph graph, string input)
    {
        var nodes = graph.Nodes.ToDictionary(n => n.Id);
        var trace = new List<TraceRecord>();
        var outputs = new List<string>();
        var budget = MaxSteps;

        string? Walk(string? nodeId, string value, bool stopAtEnd)
        {
            while (nodeId is not null)
            {
                if (!nodes.TryGetValue(nodeId, out var node))
                {
                    return $"failed:unknown node '{nodeId}'";
                }

                if (budget-- <= 0)
                {
                    return "failed:step budget exceeded (cycle?)";
                }

                switch (node.Type)
                {
                    case "entry":
                        trace.Add(new TraceRecord(node.Id, node.Type, value));
                        nodeId = FirstExit(node)?.ToStepId;
                        break;

                    case "message":
                    {
                        var output = (node.Text ?? "{input}").Replace("{input}", value, StringComparison.Ordinal);
                        trace.Add(new TraceRecord(node.Id, node.Type, output));
                        outputs.Add(output);
                        nodeId = FirstExit(node)?.ToStepId;
                        value = output;
                        break;
                    }

                    case "switch":
                    {
                        var exit = node.Exits.FirstOrDefault(e =>
                                        string.Equals(e.Name, value, StringComparison.OrdinalIgnoreCase))
                                    ?? node.Exits.FirstOrDefault(e =>
                                        string.Equals(e.Name, "default", StringComparison.OrdinalIgnoreCase));
                        if (exit is null)
                        {
                            trace.Add(new TraceRecord(node.Id, node.Type, $"no exit for '{value}'"));
                            return $"failed:switch '{node.Id}' has no exit for value '{value}'";
                        }

                        trace.Add(new TraceRecord(node.Id, node.Type, $"{value} -> {exit.Name}"));
                        nodeId = exit.ToStepId;
                        break;
                    }

                    case "foreach":
                    {
                        var body = node.Exits.FirstOrDefault(e => e.Name == "body") ?? FirstExit(node);
                        trace.Add(new TraceRecord(node.Id, node.Type, $"items={(node.Items?.Count ?? 0).ToString()}"));

                        foreach (var item in node.Items ?? [])
                        {
                            var error = Walk(body?.ToStepId, item, stopAtEnd: true);
                            if (error is not null)
                            {
                                return error;
                            }
                        }

                        nodeId = node.Exits.FirstOrDefault(e => e.Name == "next")?.ToStepId;
                        break;
                    }

                    case "parallel":
                    {
                        trace.Add(new TraceRecord(node.Id, node.Type, "branching"));

                        foreach (var exit in node.Exits.Where(e => e.Name != "next"))
                        {
                            var error = Walk(exit.ToStepId, value, stopAtEnd: true);
                            if (error is not null)
                            {
                                return error;
                            }
                        }

                        nodeId = node.Exits.FirstOrDefault(e => e.Name == "next")?.ToStepId;
                        break;
                    }

                    case "end":
                        // Terminal for both the main walk and any branch walk.
                        trace.Add(new TraceRecord(node.Id, node.Type, value));
                        return null;

                    default:
                        return $"failed:unknown node type '{node.Type}'";
                }
            }

            return null;
        }

        var error = Walk(graph.EntryPointId, input, stopAtEnd: false);
        return new RunResult(error ?? "completed", trace, outputs);
    }

    private static StepExit? FirstExit(FlowNode node) => node.Exits.FirstOrDefault();
}
