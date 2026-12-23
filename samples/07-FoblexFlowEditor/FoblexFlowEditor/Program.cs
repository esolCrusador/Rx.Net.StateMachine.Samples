using FoblexFlowEditor;

// FoblexFlowEditor backend: serves the sample scenario graph to the Angular
// editor (foblex-app/) and "runs" it with the simplified GraphInterpreter.
//
//   GET  /api/graph        the FlowGraph (nodes + exits + positions)
//   POST /api/graph/run    { "input": "paid" } -> { status, trace[], outputs[] }
//   GET  /health

var builder = WebApplication.CreateBuilder(args);

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls("http://127.0.0.1:5190");
}

builder.Services.AddCors(options =>
{
    // Dev-only convenience so the Angular dev server (4200) can call the API.
    // Do not ship permissive CORS in production.
    options.AddDefaultPolicy(policy => policy
        .AllowAnyOrigin()
        .AllowAnyHeader()
        .AllowAnyMethod());
});

var app = builder.Build();
app.UseCors();

var graph = SampleGraph.Create();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapGet("/api/graph", () => Results.Ok(graph));

app.MapPost("/api/graph/run", (RunRequest request) =>
{
    var result = GraphInterpreter.Run(graph, request.Input ?? string.Empty);
    return Results.Ok(new
    {
        status = result.Status,
        trace = result.Trace.Select(t => new { nodeId = t.NodeId, type = t.Type, output = t.Output }),
        outputs = result.Outputs,
    });
});

app.Run();

public sealed record RunRequest(string? Input);
