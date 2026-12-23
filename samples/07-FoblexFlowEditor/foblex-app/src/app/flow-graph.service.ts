import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { FlowGraph, RunResult } from './models/flow-graph.model';

/** Thin HTTP adapter over the sample backend (default http://127.0.0.1:5190). */
@Injectable({ providedIn: 'root' })
export class FlowGraphService {
  private readonly http = inject(HttpClient);
  private readonly apiUrl = 'http://127.0.0.1:5190/api/graph';

  public getGraph(): Observable<FlowGraph> {
    return this.http.get<FlowGraph>(this.apiUrl);
  }

  public run(input: string): Observable<RunResult> {
    return this.http.post<RunResult>(`${this.apiUrl}/run`, { input });
  }
}
