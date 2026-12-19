import { Component, EventEmitter, inject, Input, OnInit, Output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { CodeCompletion, CodeEditorComponent } from '../../shared/code-editor.component';
import { fieldCompletions } from '../../shared/completions';
import { ConditionGroupComponent } from '../policies/condition-group.component';

// Rotas do Redirecionamento de Workflows: em ordem, a primeira verdadeira escolhe a jornada.
// Cada rota tem condição no construtor (mesmo das regras) ou em código (CodeMirror).
@Component({
  selector: 'app-route-list',
  imports: [FormsModule, CodeEditorComponent, ConditionGroupComponent],
  styles: [`
    .route { border: 1px solid var(--line); border-radius: 8px; padding: 12px 14px; display: flex; flex-direction: column; gap: 10px; background: #fff; }
    .route-head { display: grid; grid-template-columns: 34px 1fr 1fr 1fr auto; gap: 10px; align-items: end; }
    .ord { width: 28px; height: 28px; border-radius: 50%; background: #e8eefb; color: #1f4f9e; font-weight: 700; display: flex; align-items: center; justify-content: center; font-size: 13px; margin-bottom: 4px; }
    .moves { display: flex; gap: 2px; }
    .default { border: 1px dashed #9aa3af; border-radius: 8px; padding: 12px 14px; display: grid; grid-template-columns: 34px 1fr 1fr; gap: 10px; align-items: end; background: #fafbfc; }
    .expr { font: 400 12px/18px var(--mono); color: var(--muted); word-break: break-all; }
    @media (max-width: 900px) { .route-head { grid-template-columns: 34px 1fr; } }
  `],
  template: `
  <div class="stack-sm">
    @for (r of config.rules; track $index; let i = $index) {
      <div class="route">
        <div class="route-head">
          <span class="ord" [title]="'Ordem ' + (i + 1)">{{ i + 1 }}</span>
          <label class="field">Nome da rota<input [(ngModel)]="r.name" (ngModelChange)="changed.emit()" [disabled]="readonly" placeholder="PIX vai para FIDC"></label>
          <label class="field">Jornada<input [(ngModel)]="r.journey" (ngModelChange)="changed.emit()" [disabled]="readonly" placeholder="Antecipação PIX"></label>
          <label class="field">Workflow de destino
            <select [(ngModel)]="r.workflowId" (ngModelChange)="changed.emit()" [disabled]="readonly">
              <option [ngValue]="null">Escolha…</option>
              @for (w of workflows; track w.id) { <option [ngValue]="w.id">{{ w.name }}{{ w.kind === 'ROUTER' ? ' (redirecionamento)' : '' }}</option> }
            </select></label>
          <div class="moves">
            @if (!readonly) {
              <button class="btn-icon" (click)="move(i, -1)" [disabled]="i === 0" aria-label="Subir rota" title="Subir (avaliada antes)">↑</button>
              <button class="btn-icon" (click)="move(i, 1)" [disabled]="i === config.rules.length - 1" aria-label="Descer rota" title="Descer">↓</button>
              <button class="btn-icon" (click)="remove(i)" aria-label="Remover rota">✕</button>
            }
          </div>
        </div>
        <div class="row" style="justify-content:space-between">
          <span class="small muted">Quando</span>
          <div class="toggle" role="tablist">
            <button [class.on]="mode(r) === 'BUILDER'" (click)="toBuilder(r)" [disabled]="readonly">Construtor</button>
            <button [class.on]="mode(r) === 'CODE'" (click)="toCode(r)" [disabled]="readonly">Código</button>
          </div>
        </div>
        @if (mode(r) === 'BUILDER') {
          <app-condition-group [node]="r.conditionTree" [fields]="fields" [operators]="operators" [readonly]="readonly" (changed)="preview(r); changed.emit()" />
          @if (previews.get(r); as pv) { <span class="expr" [class.msg-err]="!pv.ok">{{ pv.text }}</span> }
        } @else {
          <app-code [(value)]="r.expression" (valueChange)="changed.emit()" [readonly]="readonly" language="rules" [singleLine]="true" [minHeight]="40"
            [completions]="completions" [check]="check" label="Condição da rota" placeholder='input.Product == "PIX"' />
        }
      </div>
    } @empty { <p class="small muted">Nenhuma rota: tudo vai para o workflow padrão.</p> }
    @if (!readonly) { <div><button class="btn btn-ghost btn-sm" (click)="add()">+ Rota</button></div> }
    <div class="default">
      <span class="ord" style="background:#eef0f3; color:#5b6472">∗</span>
      <div class="field">Nenhuma rota verdadeira<span class="small muted" style="padding:8px 0">segue para a jornada padrão</span></div>
      <label class="field">Workflow padrão
        <select [(ngModel)]="config.defaultWorkflowId" (ngModelChange)="changed.emit()" [disabled]="readonly">
          <option [ngValue]="null">Escolha…</option>
          @for (w of workflows; track w.id) { <option [ngValue]="w.id">{{ w.name }}</option> }
        </select></label>
    </div>
  </div>`
})
export class RouteListComponent implements OnInit {
  private api = inject(ApiService);
  @Input() config: any = { rules: [], defaultWorkflowId: null };
  @Input() workflows: any[] = [];
  @Input() readonly = false;
  @Output() changed = new EventEmitter<void>();
  fields: any[] = []; operators: any[] = []; completions: CodeCompletion[] = [];
  previews = new Map<any, { ok: boolean; text: string }>();

  // a rota roda antes de qualquer política: só os dados recebidos (input) valem aqui
  check = (code: string) => firstValueFrom(this.api.post<any>('/workflows/check-expression', { kind: 'ROUTE', expression: code }));

  ngOnInit() {
    this.config.rules = this.config.rules ?? [];
    for (const r of this.config.rules) {
      r.authoringMode = r.authoringMode ?? (r.conditionTree ? 'BUILDER' : 'CODE');
      if (r.authoringMode === 'BUILDER' && !r.conditionTree) r.conditionTree = { type: 'group', op: 'AND', children: [] };
    }
    this.api.lookups().subscribe(l => this.operators = l.operators ?? []);
    this.api.get<any[]>('/fields').subscribe(f => {
      this.fields = f.filter(x => x.source === 'INPUT');
      this.completions = fieldCompletions(this.fields);
      for (const r of this.config.rules) if (this.mode(r) === 'BUILDER') this.preview(r);
    });
  }

  mode(r: any) { return r.authoringMode ?? 'CODE'; }

  add() {
    this.config.rules.push({ name: `Rota ${this.config.rules.length + 1}`, journey: '', workflowId: null, authoringMode: 'BUILDER',
      conditionTree: { type: 'group', op: 'AND', children: [{ type: 'condition', field: 'input.Product', operator: 'eq', value: '' }] }, expression: null });
    this.changed.emit();
  }
  remove(i: number) { this.config.rules.splice(i, 1); this.changed.emit(); }
  move(i: number, d: number) {
    const a = this.config.rules; const j = i + d;
    if (j < 0 || j >= a.length) return;
    [a[i], a[j]] = [a[j], a[i]]; this.changed.emit();
  }

  // mostra a expressão que o construtor gera (é o que o Maestro avalia)
  preview(r: any) {
    this.api.post<any>('/rules/compile', { authoringMode: 'BUILDER', conditionTree: r.conditionTree, bureauIds: [] })
      .subscribe(c => this.previews.set(r, { ok: c.ok, text: c.ok ? c.expression : (c.errors ?? []).join('; ') }));
  }
  toCode(r: any) {
    if (this.mode(r) === 'CODE') return;
    const pv = this.previews.get(r);
    r.expression = pv?.ok ? pv.text : r.expression ?? '';
    r.authoringMode = 'CODE'; this.changed.emit();
  }
  toBuilder(r: any) {
    if (this.mode(r) === 'BUILDER') return;
    if (r.expression && !confirm('Voltar para o construtor descarta o código desta rota. Continuar?')) return;
    r.authoringMode = 'BUILDER';
    r.conditionTree = r.conditionTree ?? { type: 'group', op: 'AND', children: [] };
    this.changed.emit();
  }
}
