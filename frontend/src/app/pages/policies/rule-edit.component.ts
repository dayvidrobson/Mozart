import { Component, inject, Input, OnDestroy, OnInit, ViewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Subject, debounceTime, switchMap } from 'rxjs';
import { ApiService, pretty, RESULT_LABEL, tryParse } from '../../core/api.service';
import { ToastService } from '../../core/toast.service';
import { ModalComponent } from '../../shared/modal.component';
import { firstValueFrom } from 'rxjs';
import { CodeEditorComponent } from '../../shared/code-editor.component';
import { fieldCompletions, fieldGroupName } from '../../shared/completions';
import { ConditionGroupComponent } from './condition-group.component';
import { PolicyStore } from './policy.store';

const CODE_OPS = [
  { t: '==', d: 'igual' }, { t: '!=', d: 'diferente' }, { t: '>', d: 'maior' }, { t: '>=', d: 'maior ou igual' }, { t: '<', d: 'menor' }, { t: '<=', d: 'menor ou igual' },
  { t: '&&', d: 'e' }, { t: '||', d: 'ou' }, { t: '!', d: 'não' }, { t: '.Contains("")', d: 'contém' }, { t: '.StartsWith("")', d: 'começa com' }, { t: '.Length', d: 'tamanho do texto' }, { t: '.Count', d: 'tamanho da lista' },
];
const FUNCS = [
  { t: 'Utils.IsCpf(input.Customer.Document)', d: 'documento tem 11 dígitos' },
  { t: 'Utils.IsCnpj(input.Company.Cnpj)', d: 'documento tem 14 dígitos' },
  { t: 'Utils.InList(input.Customer.State, "SP,RJ")', d: 'valor está na lista' },
  { t: 'Utils.AgeInDays("2024-01-01")', d: 'dias desde uma data' },
];

@Component({
  selector: 'app-rule-edit',
  imports: [FormsModule, RouterLink, CodeEditorComponent, ConditionGroupComponent, ModalComponent],
  template: `
  @if (r) {
  <main class="page">
    <div class="crumbs"><a routerLink="/politicas">FraudSys › Mozart › Políticas de regras</a> › <a [routerLink]="['/politicas', store.id]">{{ store.draft.name }}</a> › {{ isNew ? 'Nova regra' : r.ruleName }}</div>
    <div class="head">
      <div class="head-title"><h1>{{ r.ruleName || 'Nova regra' }}</h1>
        <span class="chip gray lg">{{ store.draft.name }}</span>
        @if (store.readonly) { <span class="chip orange lg">em aprovação: só leitura</span> }</div>
    </div>
    <div class="grid-fields">
      <label class="field">Nome da regra<input [(ngModel)]="r.ruleName" [disabled]="ro" placeholder="Ex.: Reprova_EA_Mozambique"></label>
      <label class="field">Descrição<input [(ngModel)]="r.description" [disabled]="ro"></label>
    </div>

    <div class="cols">
      <div class="main-col">
        <section class="card">
          <div class="card-head">
            <div><h2>1. Condição da regra</h2><p>Monte no construtor ou escreva em código. A regra é "atingida" quando a condição é verdadeira.</p></div>
            <div class="toggle" role="group" aria-label="Forma de edição">
              <button [class.on]="r.authoringMode === 'BUILDER'" [attr.aria-pressed]="r.authoringMode === 'BUILDER'" (click)="toBuilder()" [disabled]="ro">Construtor</button>
              <button [class.on]="r.authoringMode === 'CODE'" [attr.aria-pressed]="r.authoringMode === 'CODE'" (click)="toCode()" [disabled]="ro">Código</button>
            </div>
          </div>
          @if (r.authoringMode === 'BUILDER') {
            <div style="border:1px solid var(--line-2); border-radius:8px; padding:16px; background:#fafbfc">
              <app-condition-group [node]="r.conditionTree" [fields]="fields" [operators]="lookups?.operators ?? []" [readonly]="ro" (changed)="check()" />
            </div>
            @if (check$.value?.expression) { <p class="small muted" style="margin-top:10px">Expressão gerada: <code>{{ check$.value.expression }}</code></p> }
          } @else {
            <app-code #code [(value)]="r.expression" (valueChange)="check()" [readonly]="ro" [minHeight]="180" label="Expressão da regra"
              language="rules" [completions]="completions" [check]="compile" placeholder='input.Amount > 1000 && emailage.Score >= 900' />
            <p class="small muted" style="margin-top:8px">Sintaxe do RulesEngine (LINQ dinâmico). <b>Ctrl+Espaço</b> lista os campos; o que não compila fica sublinhado (mesmo compilador do Core).
              Use <code>input.</code> para os dados recebidos, o nome do bureau (ex.: <code>emailage.</code>) para a resposta e <code>context.Policies.&lt;Política&gt;.Result</code> para o resultado de outra política.</p>
          }
          <div class="stack-sm" style="margin-top:12px" aria-live="polite">
            @if (check$.value; as c) {
              @if (c.ok) { <span class="msg-ok">✓ Compila · {{ c.fieldsUsed.length }} campo(s) lido(s): {{ c.fieldsUsed.join(', ') || '—' }}</span> }
              @for (e of c.errors; track $index) { <span class="msg-err">✗ {{ e }}</span> }
              @for (w of c.warnings; track $index) { <span class="msg-warn">⚠ {{ w }}</span> }
            }
          </div>
        </section>

        <section class="card">
          <h2>2. Caso a regra seja atingida, o resultado será:</h2>
          <div class="row" style="margin-top:12px">
            <label class="field" style="min-width:240px">Resultado<select [(ngModel)]="r.successEvent" [disabled]="ro">
              @for (x of lookups?.results; track x.code) { <option [value]="x.code">{{ x.label }}</option> }</select></label>
          </div>
        </section>

        <section class="card">
          <h2>3. Atribuir tags</h2>
          <label class="field" style="margin-top:12px">Tags (separadas por vírgula)<input [(ngModel)]="r.tags" [disabled]="ro"></label>
        </section>

      </div>

      <aside class="side-col">
        <section class="card tight stack">
          <h2>Atalhos</h2>
          <input class="box-input" [(ngModel)]="search" placeholder="Buscar conteúdo" aria-label="Buscar atalho">
          <p class="small muted">{{ r.authoringMode === 'CODE' ? 'Clique para inserir no código.' : 'Clique num campo para criar uma condição.' }}</p>
          @for (g of fieldGroups(); track g.name) {
            <details open><summary class="small" style="font-weight:600; cursor:pointer">{{ g.name }}</summary>
              <div class="stack-sm" style="margin:6px 0 4px 8px">
                @for (f of g.fields; track f.fieldKey) {
                  <button class="btn-link" style="text-align:left; font-weight:500" (click)="useField(f)" [title]="f.description ?? ''" [disabled]="ro">
                    <code>{{ f.path }}</code> <span class="muted small">{{ f.typeLabel }}</span></button>
                }
              </div>
            </details>
          }
          @if (r.authoringMode === 'CODE') {
            <details><summary class="small" style="font-weight:600; cursor:pointer">Operadores</summary>
              <div class="row" style="gap:6px; margin-top:6px">@for (o of ops; track o.t) { <button class="chip gray" style="border:0; cursor:pointer" (click)="insert(' ' + o.t + ' ')" [title]="o.d">{{ o.t }}</button> }</div>
            </details>
            <details><summary class="small" style="font-weight:600; cursor:pointer">Operadores personalizados</summary>
              <div class="stack-sm" style="margin-top:6px">@for (f of funcs; track f.t) { <button class="btn-link" style="text-align:left" (click)="insert(f.t)"><code>{{ f.t }}</code> <span class="muted small">{{ f.d }}</span></button> }</div>
            </details>
          }
          <p class="small muted">Falta um campo? Bureaus: cadastre na tela do bureau. Dados recebidos: <a routerLink="/campos">Campos de entrada</a>.</p>
        </section>
      </aside>
    </div>

    <div class="footer-actions">
      <button class="btn btn-ghost" [routerLink]="['/politicas', store.id]">Voltar</button>
      <button class="btn btn-outline" (click)="testing = true; tryResult = null">Testar regra</button>
      @if (!isNew && !ro) { <button class="btn btn-danger" (click)="remove()">Excluir regra</button> }
      <button class="btn btn-primary" (click)="apply()" [disabled]="ro || !r.ruleName || !r.successEvent">Salvar regra</button>
    </div>
  </main>
  }
  @if (testing) {
    <app-modal title="Testar a regra" [wide]="true" (close)="testing = false">
      <p class="small muted">Roda só esta regra, do jeito que está na tela (mesmo sem salvar). Os bureaus vêm com a resposta de exemplo: altere à vontade.</p>
      <div class="cols" style="gap:16px">
        <div class="stack-sm" style="flex:1 1 260px; min-width:0"><span class="small muted">Entrada (input)</span><app-code [(value)]="tryInput" [minHeight]="180" label="Entrada" /></div>
        @for (id of store.draft.bureauIds; track id) {
          <div class="stack-sm" style="flex:1 1 260px; min-width:0"><span class="small muted">Resposta {{ bureauName(id) }}</span><app-code [(value)]="tryBureaus[id]" [minHeight]="180" [label]="'Resposta ' + bureauName(id)" /></div>
        }
        @if (usesContext()) {
          <div class="stack-sm" style="flex:1 1 260px; min-width:0"><span class="small muted">Resultado de outras políticas</span><app-code [(value)]="tryContext" [minHeight]="180" label="Resultado de outras políticas" /></div>
        }
      </div>
      @if (tryResult) {
        <div class="banner" [class]="tryResult.rules[0]?.error ? 'error' : tryResult.rules[0]?.hit ? 'warn' : 'ok'">
          @if (tryResult.rules[0]?.error) { Erro: {{ tryResult.rules[0].error }} }
          @else if (tryResult.rules[0]?.hit) { Regra atingida → {{ label[r.successEvent] }} }
          @else { Regra não atingida (a política segue para a próxima regra) }
        </div>
      }
      <div class="footer-actions"><button class="btn btn-ghost" (click)="testing = false">Fechar</button><button class="btn btn-primary" (click)="test()">Testar</button></div>
    </app-modal>
  }`
})
export class RuleEditComponent implements OnInit, OnDestroy {
  @Input() id!: string;
  @Input() key!: string;
  @ViewChild('code') code?: CodeEditorComponent;
  store = inject(PolicyStore);
  private api = inject(ApiService);
  private toast = inject(ToastService);
  private router = inject(Router);
  r: any; isNew = false; index = -1;
  lookups: any; fields: any[] = []; search = '';
  check$ = { value: null as any };
  private checks = new Subject<void>();
  tryInput = '{\n  "Customer": {\n    "City": "São Paulo",\n    "State": "SP",\n    "Income": 5000\n  },\n  "Amount": 1000\n}';
  tryBureaus: Record<number, string> = {};
  tryResult: any;
  testing = false;
  ops = CODE_OPS; funcs = FUNCS; label = RESULT_LABEL;

  get ro() { return this.store.readonly; }
  completions: any[] = [];
  tryContext = '{\n  "Policies": {\n    "EmailAgePolicy": { "Result": "PENDING" },\n    "BlacklistPolicy": { "Result": "APPROVED" }\n  }\n}';
  usesContext() { return JSON.stringify([this.r?.expression, this.r?.conditionTree]).includes('context.'); }
  // validação ao vivo do CodeMirror: o mesmo /rules/compile do botão salvar
  compile = (code: string) => firstValueFrom(this.api.post<any>('/rules/compile', { authoringMode: 'CODE', expression: code, bureauIds: this.store.draft.bureauIds }));

  ngOnInit() {
    this.checks.pipe(debounceTime(350), switchMap(() => this.api.post('/rules/compile', {
      authoringMode: this.r.authoringMode, expression: this.r.expression, conditionTree: this.r.conditionTree, bureauIds: this.store.draft.bureauIds,
    }))).subscribe(c => this.check$.value = c);
    this.api.lookups().subscribe(l => {
      this.lookups = l;
      this.store.load(+this.id).subscribe(() => this.init());
    });
  }
  ngOnDestroy() { this.checks.complete(); }

  private init() {
    const rules = this.store.draft.rules;
    if (this.key === 'nova') {
      this.isNew = true;
      this.r = { ruleKey: null, ruleName: '', description: '', successEvent: 'REJECTED', authoringMode: 'BUILDER', expression: '', enabled: true, tags: '',
        conditionTree: { type: 'group', op: 'AND', children: [{ type: 'condition', field: null, operator: 'eq', value: '' }] } };
    } else {
      this.index = this.key.startsWith('idx') ? +this.key.slice(3) : rules.findIndex((x: any) => x.ruleKey === this.key);
      if (this.index < 0 || !rules[this.index]) { this.toast.error('Regra não encontrada.'); this.router.navigate(['/politicas', this.id]); return; }
      this.r = JSON.parse(JSON.stringify(rules[this.index]));
      this.r.conditionTree = this.r.conditionTree ?? { type: 'group', op: 'AND', children: [] };
    }
    this.api.get<any[]>('/fields', { bureauIds: this.store.draft.bureauIds.join(',') }).subscribe(f => { this.fields = f; this.completions = fieldCompletions(f); });
    for (const id of this.store.draft.bureauIds) this.tryBureaus[id] = pretty(this.lookups.bureaus.find((b: any) => b.id === id)?.sampleResponse ?? {});
    this.check();
  }

  check() { this.checks.next(); }
  bureauName(id: number) { return this.lookups?.bureaus.find((b: any) => b.id === id)?.name ?? `#${id}`; }

  fieldGroups() {
    const s = this.search.toLowerCase();
    const map = new Map<string, any[]>();
    for (const f of this.fields) {
      if (s && !(f.path + ' ' + f.name + ' ' + (f.description ?? '')).toLowerCase().includes(s)) continue;
      const g = fieldGroupName(f);
      if (!map.has(g)) map.set(g, []);
      map.get(g)!.push(f);
    }
    return [...map.entries()].map(([name, fields]) => ({ name, fields }));
  }

  useField(f: any) {
    if (this.r.authoringMode === 'CODE') { this.insert(f.path); return; }
    const op = f.type === 3 ? 'isTrue' : f.type === 4 ? 'contains' : 'eq';
    this.r.conditionTree.children.push({ type: 'condition', field: f.fieldKey, operator: op, value: '' });
    this.check();
  }

  insert(t: string) { this.code?.insert(t); }

  toCode() {
    if (this.r.authoringMode === 'CODE') return;
    this.r.expression = this.check$.value?.expression ?? this.r.expression ?? '';
    this.r.authoringMode = 'CODE';
    this.check();
  }

  toBuilder() {
    if (this.r.authoringMode === 'BUILDER') return;
    if (!confirm('Voltar para o construtor descarta o código escrito e usa as condições do construtor. Continuar?')) return;
    this.r.authoringMode = 'BUILDER';
    this.check();
  }

  test() {
    const input = tryParse(this.tryInput);
    if (!input.ok) { this.toast.error('Entrada: JSON inválido.'); return; }
    const bureaus: any = {};
    for (const id of this.store.draft.bureauIds) {
      const p = tryParse(this.tryBureaus[id] ?? '');
      if (!p.ok) { this.toast.error(`Resposta ${this.bureauName(id)}: JSON inválido.`); return; }
      bureaus[id] = p.value;
    }
    const rule = { ...this.r, ruleKey: this.r.ruleKey || 'TESTE', enabled: true, expression: this.r.authoringMode === 'CODE' ? this.r.expression : null,
      conditionTree: this.r.authoringMode === 'BUILDER' ? this.r.conditionTree : null };
    const ctx = this.usesContext() ? tryParse(this.tryContext) : { ok: true, value: null } as any;
    if (!ctx.ok) { this.toast.error('Resultado de outras políticas: JSON inválido.'); return; }
    this.api.post('/policies/test', { rules: [rule], defaultResult: 'APPROVED', bureauIds: this.store.draft.bureauIds, input: input.value, bureaus, context: ctx.value })
      .subscribe(res => this.tryResult = res);
  }

  apply() {
    const rules = this.store.draft.rules;
    if (this.isNew) rules.push(this.r); else rules[this.index] = this.r;
    this.store.dirty = true;
    this.store.save().subscribe((res: any) => {
      const v = (res.validation ?? []).find((x: any) => x.ruleName === this.r.ruleName);
      if (v && !v.ok) this.toast.show(`Regra salva no rascunho v${res.versionNumber}, mas não compila: ${v.errors.join('; ')}`, 'error');
      else this.toast.ok(`Regra salva no rascunho v${res.versionNumber}.`);
      this.store.load(+this.id, true).subscribe(() => this.router.navigate(['/politicas', this.id]));
    });
  }

  remove() {
    if (!confirm(`Excluir a regra ${this.r.ruleName}? Ela some do rascunho.`)) return;
    this.store.draft.rules.splice(this.index, 1);
    this.store.dirty = true;
    this.store.save().subscribe(() => { this.toast.ok('Regra excluída do rascunho.'); this.store.load(+this.id, true).subscribe(() => this.router.navigate(['/politicas', this.id])); });
  }
}
