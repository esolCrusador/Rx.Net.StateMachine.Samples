/** Wire shape served by the backend (mirrors <c>FlowGraph</c> in the API project). */
export interface FlowGraph {
  entryPointId: string;
  nodes: FlowNode[];
}

export interface FlowNode {
  id: string;
  type: string;
  name: string;
  position: { x: number; y: number };
  text: string | null;
  items: string[] | null;
  exits: StepExit[];
}

export interface StepExit {
  exitId: string;
  name: string | null;
  toStepId: string | null;
}

export interface RunResult {
  status: string;
  trace: TraceRecord[];
  outputs: string[];
}

export interface TraceRecord {
  nodeId: string;
  type: string;
  output: string | null;
}

/** Node flattened for the template (precomputed view model — no method calls in bindings). */
export interface NodeViewModel {
  id: string;
  type: string;
  name: string;
  subtitle: string | null;
  position: { x: number; y: number };
  exits: StepExit[];
}

export interface ConnectionViewModel {
  id: string;
  from: string;
  to: string;
  label: string | null;
}
