import { Component, EventEmitter, Input, Output } from '@angular/core';
import { FormsModule } from '@angular/forms';

const OPS_BY_TYPE: Record<number, string[]> = {
  1: ['eq', 'neq', 'contains', 'notContains', 'startsWith', 'in', 'notIn', 'isEmpty', 'isNotEmpty'],
  2: ['eq', 'neq', 'gt', 'gte', 'lt', 'lte', 'in', 'notIn'],
  3: ['isTrue', 'isFalse'],
  4: ['contains', 'notContains', 'isEmpty', 'isNotEmpty'],
  5: ['eq', 'neq', 'gt', 'gte', 'lt', 'lte'],
};
const NO_VALUE = ['isTrue', 'isFalse', 'isEmpty', 'isNotEmpty'];

// Construtor de regras: grupo E/OU com condições e subgrupos (recursivo)
@Component({
  selector: 'app-condition-group',
  imports: [FormsModule],
  template: `
  <div class="group" [class.nested]="depth > 0">
    <div class="ghead">
      <span>{{ depth === 0 ? 'Quando' : 'Grupo:' }}</span>
      <div class="toggle small-toggle" role="group" aria-label="Combinação">
        <button [class.on]="node.op !== 'OR'" (click)="setOp('AND')" [disabled]="readonly">todas (E)</button>
        <button [class.on]="node.op === 'OR'" (click)="setOp('OR')" [disabled]="readonly">qualquer uma (OU)</button>
      </div>
      <span class="spacer"></span>
      @if (depth > 0 && !readonly) { <button class="btn-link danger" (click)="remove.emit()">Remover grupo</button> }
    </div>
    @for (c of node.children; track $index) {
      @if (c.type === 'group') {
        <app-condition-group [node]="c" [fields]="fields" [operators]="operators" [depth]="depth + 1" [readonly]="readonly"
          (changed)="changed.emit()" (remove)="removeAt($index)" />
      } @else {
        <div class="cond">
          <select class="inline-input" [(ngModel)]="c.field" (ngModelChange)="fieldChanged(c)" [disabled]="readonly" aria-label="Campo">
            <option [ngValue]="null" disabled>Escolha o campo</option>
            @for (g of groups(); track g.name) {
              <optgroup [label]="g.name">@for (f of g.fields; track f.fieldKey) { <option [ngValue]="f.fieldKey">{{ f.name }} · {{ f.path }}</option> }</optgroup>
            }
          </select>
          <select class="inline-input op" [(ngModel)]="c.operator" (ngModelChange)="changed.emit()" [disabled]="readonly" aria-label="Operador">
            @for (o of opsFor(c); track o) { <option [value]="o">{{ opLabel(o) }}</option> }
          </select>
          @if (needsValue(c)) {
            <input class="inline-input val" [(ngModel)]="c.value" (ngModelChange)="changed.emit()" [disabled]="readonly"
              [placeholder]="c.operator === 'in' || c.operator === 'notIn' ? 'valores separados por vírgula' : 'valor'" aria-label="Valor">
          } @else { <span class="val"></span> }
          @if (!readonly) { <button class="btn-icon" (click)="removeAt($index)" aria-label="Remover condição">✕</button> }
        </div>
      }
    } @empty { <div class="muted small" style="padding:6px 0">Nenhuma condição ainda.</div> }
    @if (!readonly) {
      <div class="row" style="gap:16px; margin-top:4px">
        <button class="btn-link" (click)="addCondition()">+ Condição</button>
        <button class="btn-link" (click)="addGroup()">+ Grupo</button>
      </div>
    }
  </div>`,
  styles: [`
    .group { display: flex; flex-direction: column; gap: 10px; }
    .group.nested { border-left: 3px solid #c9d7f0; padding: 8px 0 8px 14px; background: #fff; border-radius: 0 6px 6px 0; }
    .ghead { display: flex; align-items: center; gap: 10px; font-size: 14px; font-weight: 600; flex-wrap: wrap; }
    .small-toggle button { min-height: 28px; padding: 0 10px; font-size: 12px; }
    .cond { display: grid; grid-template-columns: minmax(200px, 2fr) minmax(130px, 1fr) minmax(140px, 1.4fr) 32px; gap: 12px; align-items: center; }
  `]
})
export class ConditionGroupComponent {
  @Input() node: any;
  @Input() fields: any[] = [];
  @Input() operators: any[] = [];
  @Input() depth = 0;
  @Input() readonly = false;
  @Output() changed = new EventEmitter<void>();
  @Output() remove = new EventEmitter<void>();

  groups() {
    const map = new Map<string, any[]>();
    for (const f of this.fields) {
      const g = f.source === 'BUREAU' ? `Bureau ${f.bureauName}` : f.source === 'INPUT' ? 'Entrada (dados do partner)' : f.source === 'POLICY_RESULT' ? 'Resultado de outras políticas' : 'Contexto';
      if (!map.has(g)) map.set(g, []);
      map.get(g)!.push(f);
    }
    return [...map.entries()].map(([name, fields]) => ({ name, fields }));
  }

  field(c: any) { return this.fields.find(f => f.fieldKey === c.field); }
  opsFor(c: any) { const f = this.field(c); return f ? OPS_BY_TYPE[f.type] ?? OPS_BY_TYPE[1] : OPS_BY_TYPE[1]; }
  opLabel(o: string) { return this.operators.find(x => x.code === o)?.label ?? o; }
  needsValue(c: any) { return !NO_VALUE.includes(c.operator); }

  fieldChanged(c: any) {
    const ops = this.opsFor(c);
    if (!ops.includes(c.operator)) c.operator = ops[0];
    this.changed.emit();
  }
  setOp(op: string) { this.node.op = op; this.changed.emit(); }
  addCondition() { this.node.children = this.node.children ?? []; this.node.children.push({ type: 'condition', field: null, operator: 'eq', value: '' }); this.changed.emit(); }
  addGroup() { this.node.children = this.node.children ?? []; this.node.children.push({ type: 'group', op: 'OR', children: [{ type: 'condition', field: null, operator: 'eq', value: '' }] }); this.changed.emit(); }
  removeAt(i: number) { this.node.children.splice(i, 1); this.changed.emit(); }
}
