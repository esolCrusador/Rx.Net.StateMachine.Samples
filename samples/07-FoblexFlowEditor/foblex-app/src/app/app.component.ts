import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { EFConnectableSide, EFConnectionBehavior, EFConnectionType, EFMarkerType, FFlowModule } from '@foblex/flow';
import { FlowGraphService } from './flow-graph.service';
import { ConnectionViewModel, FlowGraph, NodeViewModel, RunResult } from './models/flow-graph.model';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [FFlowModule],
  templateUrl: './app.component.html',
  styleUrl: './app.component.scss',
})
export class AppComponent implements OnInit {
  private readonly graphService = inject(FlowGraphService);

  // Foblex constants exposed to the template (mirrors Wisk's canvas editor).
  protected readonly connectableSideTop = EFConnectableSide.TOP;
  protected readonly connectableSideBottom = EFConnectableSide.BOTTOM;
  protected readonly connectionType = EFConnectionType.SEGMENT;
  protected readonly connectionBehavior = EFConnectionBehavior.FIXED;
  protected readonly markerEnd = EFMarkerType.END;
  protected readonly canvasPosition = { x: 0, y: 0 };

  protected readonly graph = signal<FlowGraph | null>(null);
  protected readonly runResult = signal<RunResult | null>(null);
  protected readonly loadError = signal<string | null>(null);
  protected inputValue = 'paid';

  // Precomputed view models: the template binds fields/signals only.
  protected readonly nodes = computed<NodeViewModel[]>(() =>
    (this.graph()?.nodes ?? []).map(node => ({
      id: node.id,
      type: node.type,
      name: node.name,
      subtitle: node.text ?? (node.items ? node.items.join(', ') : null),
      position: node.position,
      exits: node.exits,
    })));

  protected readonly connections = computed<ConnectionViewModel[]>(() => {
    const result: ConnectionViewModel[] = [];
    for (const node of this.graph()?.nodes ?? []) {
      for (const exit of node.exits) {
        if (exit.toStepId) {
          result.push({
            id: `${exit.exitId}->${exit.toStepId}`,
            from: exit.exitId,
            to: exit.toStepId,
            label: exit.name,
          });
        }
      }
    }
    return result;
  });

  protected readonly traceRows = computed(() => this.runResult()?.trace ?? []);
  protected readonly outputRows = computed(() => this.runResult()?.outputs ?? []);
  protected readonly runStatus = computed(() => this.runResult()?.status ?? null);

  public ngOnInit(): void {
    this.graphService.getGraph().subscribe({
      next: graph => this.graph.set(graph),
      error: () => this.loadError.set('Backend not reachable (expected http://127.0.0.1:5190). Start the FoblexFlowEditor API project first.'),
    });
  }

  protected onInput(event: Event): void {
    this.inputValue = (event.target as HTMLInputElement).value;
  }

  protected run(): void {
    this.graphService.run(this.inputValue).subscribe({
      next: result => this.runResult.set(result),
      error: () => this.loadError.set('Run request failed — is the backend up?'),
    });
  }
}
