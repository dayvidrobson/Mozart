import { Injectable, inject } from '@angular/core';
import { Observable, map, of, tap } from 'rxjs';
import { ApiService } from '../../core/api.service';

// Cópia de trabalho da política: a tela da política e a tela da regra editam a mesma
// cópia, e "Salvar" grava tudo como rascunho (PUT /policies/{id}/draft).
@Injectable({ providedIn: 'root' })
export class PolicyStore {
  private api = inject(ApiService);
  id?: number;
  data: any;
  draft: any;
  dirty = false;

  load(id: number, force = false): Observable<void> {
    if (!force && this.id === id && this.draft) return of(void 0);
    return this.api.get(`/policies/${id}`).pipe(tap((d: any) => {
      this.id = id;
      this.data = d;
      const e = d.editing ?? {};
      this.draft = {
        name: e.name ?? d.name, description: e.description ?? d.description, defaultResult: e.defaultResult ?? 'APPROVED',
        tags: e.tags ?? '', bureauIds: [...(e.bureauIds ?? [])], changeNote: e.status === 'DRAFT' ? (e.changeNote ?? '') : '',
        rules: (e.rules ?? []).map((r: any) => ({ ...r, conditionTree: r.conditionTree ?? { type: 'group', op: 'AND', children: [] } })),
      };
      this.dirty = false;
    }), map(() => void 0));
  }

  get readonly(): boolean { return !!this.data?.inFlight && this.data.inFlight.status !== 'DRAFT'; }

  toInput() {
    const d = this.draft;
    return {
      name: d.name, description: d.description, defaultResult: d.defaultResult, tags: d.tags, bureauIds: d.bureauIds, changeNote: d.changeNote || null,
      rules: d.rules.map((r: any) => ({
        ruleKey: r.ruleKey || null, ruleName: r.ruleName, description: r.description, successEvent: r.successEvent, authoringMode: r.authoringMode,
        expression: r.authoringMode === 'CODE' ? r.expression : null, conditionTree: r.authoringMode === 'BUILDER' ? r.conditionTree : null,
        enabled: r.enabled, tags: r.tags,
      })),
    };
  }

  save(): Observable<any> {
    return this.api.put(`/policies/${this.id}/draft`, this.toInput()).pipe(tap(() => this.dirty = false));
  }

  reset() { this.id = undefined; this.draft = undefined; this.data = undefined; this.dirty = false; }
}
