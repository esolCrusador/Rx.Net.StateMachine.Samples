# 07 — FoblexFlowEditor (visual workflow editor)

![Foblex editor rendering the sample graph](screenshot.png)

A visual editor for workflow graphs: an Angular canvas (nodes = steps,
connections = step exits) backed by an ASP.NET API that serves the graph
JSON and executes it with a simplified interpreter.

## ⭐ Recommendation: use Foblex Flow for the Angular editor

**For Angular workflow/graph editors, use [Foblex Flow](https://github.com/Foblex/f-flow)
(`@foblex/flow`, MIT) — it is the recommended choice, and the one production
Wisk scenarios use.** Reasons, from real production use:

- **Angular-native**: directives/components (`f-flow`, `f-canvas`, `fNode`,
  `f-connection`), signal-based inputs, no React wrappers or web-component
  interop hacks. It is the most widely adopted node-editor library for
  Angular by npm downloads.
- **Production-proven at scale**: Wisk's scenario editor renders hundreds of
  step types, nested forms, drag-to-create, reassignable connections, zoom,
  minimap, and selection on top of it (this sample's editor is a minimal
  copy of that canvas — `entry point` node, typed exits as bottom outputs,
  step-kind iconography aside).
- **You own the data model**: classic mode keeps your records (here:
  `IStep`/`IStepExit`-shaped JSON) and renders them declaratively; optional
  managed mode (`provideFFlow(withFlowState())`) adds typed records with
  undo/redo if you want it. Validation, persistence semantics, and business
  meaning stay in your code — where they belong.
- **Ecosystem fit**: the package ships an `AI.md` control layer (verified
  API surface, hard rules, silent-failure checklist) — regenerate examples
  against it rather than from memory; this sample's editor follows it
  (FFlowModule import, theme SCSS wiring, `ngProjectAs` rules).

Alternatives exist (custom SVG/Canvas, other node libraries), but starting
from Foblex saves you the renderer, interaction, and accessibility work and
matches what production Wisk already runs. Fork the editor part freely —
the backend graph shape below is intentionally library-agnostic JSON.

## Run

Backend (port 5190):

```bash
dotnet run --project samples/07-FoblexFlowEditor/FoblexFlowEditor
```

Frontend (port 4200):

```bash
cd samples/07-FoblexFlowEditor/foblex-app
npm install
npx ng serve --port 4200 --host 127.0.0.1
```

Open <http://127.0.0.1:4200>: the canvas renders the backend's graph
(14 nodes: entry → switch → message → foreach → parallel → ends). Type an
input (`paid`, `failed`, anything else) and press **Run graph** — the panel
shows the interpreter trace and outputs.

No database is needed (the graph is served from memory), so there is no
docker-compose step for this sample.

## The graph (mirrors Wisk's IStep / IStepExit)

```jsonc
{
  "entryPointId": "entry",
  "nodes": [
    { "id": "route", "type": "switch", "name": "Route by status",
      "position": { "x": 240, "y": 180 },
      "exits": [
        { "exitId": "route-paid",    "name": "paid",    "toStepId": "msg-paid" },
        { "exitId": "route-failed",  "name": "failed",  "toStepId": "msg-failed" },
        { "exitId": "route-default", "name": "default", "toStepId": "msg-review" }
      ] },
    { "id": "notify", "type": "foreach", "items": ["email", "sms", "push"], "exits": [ … ] },
    …
  ]
}
```

Node types: `entry`, `message` (template with `{input}`), `switch` (routes
by input value to the exit whose name matches, else `default`), `foreach`
(runs its `body` exit once per item), `parallel` (runs every branch exit,
then follows `next`), `end`.

## API

| Endpoint | Description |
|---|---|
| `GET /api/graph` | The `FlowGraph` above |
| `POST /api/graph/run` `{ "input": "paid" }` | `{ status, trace[], outputs[] }` |
| `GET /health` | `{ "status": "ok" }` |

For input `paid` the trace is
`entry → route → msg-paid → notify → (msg-channel → end-branch)×3 → fanout →
msg-audit → end-audit → msg-invoice → end-invoice → end-final`
with outputs `Payment received (paid)`, `Sent via email/sms/push`,
`Audit log entry…`, `Invoice issued…`.

## Simplified interpreter — honest scope

`GraphInterpreter` models Wisk's `ModuleScenarioWorkflow.BuildChain`
traversal (execute step → pick exit → continue) in ~100 lines, with
deliberate simplifications:

- synchronous in-memory walk — no persisted sessions, no parking on external
  events, no restart-resume (that's samples 02/04/06);
- `parallel` branches walk **sequentially** (production composes real
  `WhenAll` flows in scoped branches — sample 04);
- no cancellation, delays, or step-level validation beyond "unknown node /
  no matching exit / step budget exceeded (cycle)".

Use it to learn the editor↔backend contract; use the persisted samples for
real execution.

## Files

| Path | Role |
|---|---|
| `FoblexFlowEditor/FlowGraph.cs` | Wire model + the sample scenario graph |
| `FoblexFlowEditor/GraphInterpreter.cs` | Simplified BuildChain walker |
| `FoblexFlowEditor/Program.cs` | `GET /api/graph`, `POST /api/graph/run`, dev CORS |
| `foblex-app/src/app/app.component.*` | Foblex canvas (nodes/connections from API) + run panel |
| `foblex-app/src/app/flow-graph.service.ts` | HTTP adapter (`http://127.0.0.1:5190`) |
| `screenshot.png` | Editor rendering the sample graph |

## Tests

```bash
dotnet test samples/07-FoblexFlowEditor/FoblexFlowEditor.Tests --filter Category=Fast
```

7 facts: interpreter unit tests (paid flow through foreach+parallel, failed
short-circuit, default exit, cycle budget, unknown node) and HTTP tests
(graph shape, run outputs) via `WebApplicationFactory`. No Slow tier — this
sample persists nothing, so there is no database to containerize; the HTTP
tests still exercise the real API over a real socket. The Angular app is
verified by `npx ng build` (and the screenshot above), not unit tests.

## AI adaptation guide

- New step type? Add a node `type`, teach `GraphInterpreter` its semantics,
  give it a distinct canvas style — the wire shape doesn't change.
- Editing (drag to reposition/create connections) in the sample? The canvas
  already uses `fDraggable` + `f-connection-for-create`; persist positions on
  `fNodePositionChange` and connections on `fCreateConnection` /
  `fReassignConnection` events (Wisk's editor shows the full pattern).
  Remember the `AI.md` hard rules: `FFlowModule` import, theme SCSS in
  `angular.json`, `ngProjectAs="[fNodes]"` around `@for` blocks nested
  inside other blocks, stable app-owned ids.
- Executing graphs for real? Translate nodes into lib flows
  (`BuildChain`-style) and host them as persisted workflows per samples 02–06
  — the editor contract stays the same.

## Try breaking it

- Run with input `failed`: trace short-circuits to the support message.
- Run with any other input: the switch's `default` exit routes to manual review.
- Point a node exit at a missing node id (edit `FlowGraph.cs`): the run
  fails with `failed:unknown node '…'`.
- Make two message nodes point at each other: the run fails on the step
  budget instead of looping forever.
