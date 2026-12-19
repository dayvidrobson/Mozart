import { Component, inject, Input, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService, pretty, resultClass, RESULT_LABEL, statusClass, tryParse } from '../../core/api.service';
import { ToastService } from '../../core/toast.service';
import { HistoryComponent } from '../../shared/history.component';
import { ModalComponent } from '../../shared/modal.component';
import { CodeEditorComponent } from '../../shared/code-editor.component';
import { PolicyStore } from './policy.store';

@Component({
  selector: 'app-policy-edit',
  imports: [FormsModule, RouterLink, HistoryComponent, ModalComponent, CodeEditorComponent],
  template: `
  @if (d) {
  <main class="page">
    <div class="crumbs"><a routerLink="/politicas">FraudSys › Mozart › Políticas de regras</a> › {{ data.name }}</div>
    <div class="head">
      <div class="head-title">
        <h1>{{ d.name }}</h1>
        @if (data.currentVersionNumber) { <span class="chip green lg">v{{ data.currentVersionNumber }} · Publicada</span> }
        @if (data.inFlight) { <span class="chip lg" [class]="cls(data.inFlight.status)">v{{ data.inFlight.versionNumber }} · {{ data.inFlight.statusLabel }}</span> }
        @if (store.dirty) { <span class="chip blue lg">alterações não salvas</span> }
      </div>
    </div>
    @if (store.readonly) {
      <div class="banner warn">A v{{ data.inFlight.versionNumber }} está em aprovação. Para editar, aguarde a decisão ou cancele o pedido.
        @if (data.changeRequest) { <a [routerLink]="['/aprovacoes', data.changeRequest.id]">Ver pedido</a> }</div>
    } @else if (!data.inFlight && data.currentVersionNumber) {
      <div class="banner info">Você está vendo a v{{ data.currentVersionNumber }} publicada. Ao salvar, nasce o rascunho v{{ nextVersion() }}.</div>
    }

    <div class="grid-fields">
      <label class="field">Nome da política<input [(ngModel)]="d.name" (ngModelChange)="touch()" [disabled]="store.readonly"></label>
      <label class="field">Descrição<input [(ngModel)]="d.description" (ngModelChange)="touch()" [disabled]="store.readonly"></label>
      <div class="field">Vincular bureaus à política
        <div class="row" style="gap:6px; padding:6px 0; border-bottom:1px solid var(--field); min-height:37px">
          @for (id of d.bureauIds; track id) { <span class="chip blue">{{ bureauName(id) }} @if (!store.readonly) { <button (click)="removeBureau(id)" aria-label="Tirar bureau">✕</button> }</span> }
          @if (!store.readonly) {
            <select class="inline-input" style="width:auto; border:0" [ngModel]="null" (ngModelChange)="addBureau($event)" aria-label="Incluir bureau">
              <option [ngValue]="null">+ bureau</option>
              @for (b of availableBureaus(); track b.id) { <option [ngValue]="b.id">{{ b.name }}</option> }
            </select>
          }
        </div>
      </div>
    </div>

    <div class="cols">
      <div class="main-col">
        <section class="card">
          <div class="card-head">
            <div><h2>1. Incluir as regras na ordem em que devem ser executadas</h2>
              <p>A primeira regra atingida define o resultado. Arraste pela alça para mudar a ordem.</p></div>
            <div class="row"><button class="btn btn-ghost btn-sm" (click)="openTests()">Testar política</button>
            <button class="btn btn-primary btn-sm" [routerLink]="['/politicas', data.id, 'regras', 'nova']" [disabled]="store.readonly">+ Regra</button></div>
          </div>
          <div class="table-wrap">
            <table class="t" style="min-width:780px">
              <thead><tr><th style="width:4%"></th><th style="width:26%">Regras</th><th>Descrição</th><th style="width:11%">Escrita em</th><th style="width:11%">Resultado</th><th style="width:10%">Nesta versão</th><th style="width:4%"></th></tr></thead>
              <tbody>
                @for (r of d.rules; track r.ruleKey || $index; let i = $index) {
                  <tr [attr.draggable]="!store.readonly" (dragstart)="dragFrom = i" (dragover)="$event.preventDefault(); dragOver = i" (dragleave)="dragOver = -1"
                      (drop)="drop(i)" [class.drag-over]="dragOver === i">
                    <td class="handle" title="Arrastar">═</td>
                    <td><a [routerLink]="['/politicas', data.id, 'regras', r.ruleKey || 'idx' + i]" style="font-weight:500">{{ r.ruleName }}</a></td>
                    <td class="muted">{{ r.description }}</td>
                    <td>{{ r.authoringMode === 'CODE' ? 'Código' : 'Construtor' }}</td>
                    <td><span class="chip" [class]="rc(r.successEvent)">{{ label[r.successEvent] ?? '—' }}</span></td>
                    <td>@if (r.change === 'nova') { <span class="chip green">nova</span> } @else if (r.change === 'alterada') { <span class="chip blue">alterada</span> }</td>
                    <td>@if (!store.readonly) { <button class="btn-icon" (click)="removeRule(i)" aria-label="Remover regra">✕</button> }</td>
                  </tr>
                } @empty { <tr><td colspan="7" class="empty">Nenhuma regra. Clique em "+ Regra".</td></tr> }
              </tbody>
            </table>
          </div>
          @if (data.editing?.removedRules?.length) { <p class="msg-warn" style="margin-top:8px">Removidas nesta versão: {{ data.editing.removedRules.join(', ') }}</p> }
        </section>

        <section class="card">
          <h2>2. Caso o resultado das regras não seja atingido, o resultado será:</h2>
          <div class="row" style="margin-top:12px">
            <label class="field" style="min-width:240px">Resultado padrão<select [(ngModel)]="d.defaultResult" (ngModelChange)="touch()" [disabled]="store.readonly">
              @for (r of lookups?.results; track r.code) { <option [value]="r.code">{{ r.label }}</option> }</select></label>
          </div>
        </section>

        <section class="card">
          <h2>3. Atribuir tags</h2>
          <div class="row" style="margin-top:12px; gap:6px">
            @for (t of tags(); track t) { <span class="chip blue">{{ t }} @if (!store.readonly) { <button (click)="removeTag(t)" aria-label="Tirar tag">✕</button> }</span> }
            @if (!store.readonly) { <input class="inline-input" style="width:200px" placeholder="nova tag + Enter" (keydown.enter)="addTag($any($event.target))"> }
          </div>
        </section>

      </div>

      <aside class="side-col">
        <section class="card tight stack">
          <h2>Onde esta política roda</h2>
          <p class="small muted">Ao publicar, a nova versão vale para os workflows que seguem a versão publicada. Os fixados só mudam editando o workflow.</p>
          @for (u of data.usedIn; track $index) {
            <div class="stack-sm" style="gap:0">
              <a [routerLink]="['/workflows', u.workflowId]" style="font-weight:600">{{ u.workflowName }}</a>
              <span class="small" [class.msg-warn]="u.mode === 'PINNED'" [class.muted]="u.mode !== 'PINNED'">{{ u.label }}</span>
            </div>
          } @empty { <span class="small muted">Nenhum workflow publicado usa esta política.</span> }
        </section>
        <app-history [versions]="data.versions" (rollback)="rollback($event)"
          note="Voltar cria uma versão nova com o conteúdo da escolhida e vale nos mesmos workflows de uma vez (passa por 1 aprovação)." />
      </aside>
    </div>

    <div class="footer-actions">
      @if (data.inFlight?.status === 'DRAFT' && data.currentVersionNumber) { <button class="btn btn-danger" (click)="discard()">Excluir rascunho</button> }
      <button class="btn btn-ghost" (click)="openTests()">Testar política</button>
      <button class="btn btn-outline" (click)="save()" [disabled]="store.readonly || saving">Salvar</button>
      <button class="btn btn-primary" (click)="submitting = true" [disabled]="store.readonly || saving">Enviar para aprovação</button>
    </div>
  </main>
  }

  @if (submitting) {
    <app-modal title="Enviar para aprovação" (close)="submitting = false">
      <p class="small muted">Salva o rascunho, roda os testes e abre o pedido. Precisa de 2 aprovações; quem envia não aprova.</p>
      <label class="field">Justificativa<input [(ngModel)]="d.changeNote" placeholder="O que muda e por quê"></label>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="submitting = false">Cancelar</button><button class="btn btn-primary" (click)="submit()">Enviar</button></div>
    </app-modal>
  }
  @if (testsOpen) {
    <app-modal title="Testar a política" [wide]="true" (close)="testsOpen = false">
      <div class="toggle" role="tablist">
        <button [class.on]="testTab === 'saved'" (click)="testTab = 'saved'">Testes salvos ({{ data.testCases.length }})</button>
        <button [class.on]="testTab === 'now'" (click)="testTab = 'now'">Testar agora</button>
      </div>
      @if (testTab === 'saved') {
        <p class="small muted">Rodam sozinhos no envio para aprovação: se algum falhar, o pedido não abre. Aqui rodam com as regras da tela, mesmo sem salvar. Clique no nome para abrir o teste em "Testar agora".</p>
          <div class="table-wrap">
            <table class="t">
              <thead><tr><th>Teste</th><th style="width:16%">Esperado</th><th style="width:16%">Obtido</th><th style="width:26%">Decidido por</th><th style="width:4%"></th></tr></thead>
              <tbody>
                @for (t of data.testCases; track t.id) {
                  <tr>
                    <td><button class="btn-link" (click)="useTest(t); testTab = 'now'" title="Abrir em 'Testar agora'">{{ t.name }}</button></td>
                    <td><span class="chip" [class]="rc(t.expectedResult)">{{ t.expectedResultLabel }}</span></td>
                    <td>@if (testResults[t.id]; as tr) { <span class="chip" [class]="tr.result === t.expectedResult ? 'green' : 'red'">{{ tr.resultLabel }} {{ tr.result === t.expectedResult ? '✓' : '✗' }}</span> }</td>
                    <td class="small">{{ testResults[t.id]?.decidedBy ?? (testResults[t.id] ? 'resultado padrão' : '') }}</td>
                    <td><button class="btn-icon" (click)="deleteTest(t)" aria-label="Excluir teste">✕</button></td>
                  </tr>
                } @empty { <tr><td colspan="5" class="empty">Nenhum teste cadastrado.</td></tr> }
              </tbody>
            </table>
          </div>
        <div class="footer-actions"><button class="btn btn-ghost" (click)="openNewTest()">+ Teste</button><button class="btn btn-primary" (click)="runTests()">Rodar testes</button></div>
      } @else {
        <p class="small muted">Dados de entrada e resposta de cada bureau (vem com a resposta de exemplo). Roda as regras desta tela.</p>
          <div class="cols" style="gap:16px">
            <div class="stack-sm" style="flex:1 1 280px; min-width:0"><span class="small muted">Entrada (input)</span><app-code [(value)]="tryInput" [minHeight]="150" label="Entrada" /></div>
            @for (id of d.bureauIds; track id) {
              <div class="stack-sm" style="flex:1 1 280px; min-width:0"><span class="small muted">Resposta {{ bureauName(id) }}</span><app-code [(value)]="tryBureaus[id]" [minHeight]="150" [label]="'Resposta ' + bureauName(id)" /></div>
            }
            @if (usesContext()) {
              <div class="stack-sm" style="flex:1 1 280px; min-width:0"><span class="small muted">Resultado de outras políticas (context)</span><app-code [(value)]="tryContext" [minHeight]="150" label="Resultado de outras políticas" />
                <span class="small muted">No workflow, o Maestro preenche com o que já rodou. Política que não aparece aqui vale "NOT_RUN".</span></div>
            }
          </div>
          @if (tryResult) {
            <div class="stack" style="margin-top:14px">
              <div class="banner" [class]="tryResult.result === 'APPROVED' ? 'ok' : tryResult.result === 'REJECTED' ? 'error' : 'warn'">
                <b>{{ tryResult.resultLabel }}</b> {{ tryResult.decidedBy ? 'pela regra ' + tryResult.decidedBy : '(nenhuma regra atingida: resultado padrão)' }}</div>
              <table class="t"><thead><tr><th>Regra</th><th>Atingida?</th><th>Resultado da regra</th><th>Erro</th></tr></thead><tbody>
                @for (r of tryResult.rules; track $index) { <tr><td>{{ r.ruleName }}</td><td>{{ r.hit ? 'Sim' : 'Não' }}</td><td>{{ r.successEventLabel }}</td><td class="msg-err">{{ r.error }}</td></tr> }
              </tbody></table>
            </div>
          }
        <div class="footer-actions"><button class="btn btn-ghost" (click)="openNewTest()">Salvar como teste</button><button class="btn btn-primary" (click)="tryNow()">Testar</button></div>
      }
    </app-modal>
  }
  @if (newTest) {
    <app-modal title="Novo teste" [wide]="true" (close)="newTest = null">
      <div class="grid-fields">
        <label class="field">Nome do teste<input [(ngModel)]="newTest.name"></label>
        <label class="field">Resultado esperado<select [(ngModel)]="newTest.expected">@for (r of lookups?.results; track r.code) { <option [value]="r.code">{{ r.label }}</option> }</select></label>
      </div>
      <span class="small muted">Dados do teste: <code>input</code> e a resposta de cada bureau pelo id (<code>bureaus</code>)</span>
      <app-code [(value)]="newTest.json" [minHeight]="220" label="Dados do teste" />
      <div class="footer-actions"><button class="btn btn-ghost" (click)="newTest = null">Cancelar</button><button class="btn btn-primary" (click)="saveTest()" [disabled]="!newTest.name">Salvar teste</button></div>
    </app-modal>
  }
  `
})
export class PolicyEditComponent implements OnInit {
  @Input() id!: string;
  store = inject(PolicyStore);
  private api = inject(ApiService);
  private toast = inject(ToastService);
  private router = inject(Router);
  lookups: any;
  saving = false; submitting = false;
  dragFrom = -1; dragOver = -1;
  tryInput = '{\n  "Customer": { "City": "São Paulo", "State": "SP", "Income": 5000 },\n  "Amount": 1000\n}';
  tryBureaus: Record<number, string> = {};
  tryResult: any;
  testResults: Record<number, any> = {};
  newTest: any = null;
  testsOpen = false; testTab: 'saved' | 'now' = 'saved';
  label: Record<string, string | undefined> = RESULT_LABEL; rc = resultClass; cls = statusClass;

  get d() { return this.store.draft; }
  get data() { return this.store.data; }

  ngOnInit() {
    this.api.lookups().subscribe(l => { this.lookups = l; this.fillSamples(); });
    this.store.load(+this.id).subscribe(() => this.fillSamples());
  }

  private fillSamples() {
    if (!this.lookups || !this.d) return;
    for (const id of this.d.bureauIds) if (!this.tryBureaus[id]) this.tryBureaus[id] = pretty(this.lookups.bureaus.find((b: any) => b.id === id)?.sampleResponse ?? {});
  }

  nextVersion() { return Math.max(...this.data.versions.map((v: any) => v.versionNumber)) + 1; }
  touch() { this.store.dirty = true; }
  bureauName(id: number) { return this.lookups?.bureaus.find((b: any) => b.id === id)?.name ?? `#${id}`; }
  availableBureaus() { return (this.lookups?.bureaus ?? []).filter((b: any) => !this.d.bureauIds.includes(b.id)); }
  addBureau(id: number | null) { if (id) { this.d.bureauIds.push(id); this.touch(); this.fillSamples(); } }
  removeBureau(id: number) { this.d.bureauIds = this.d.bureauIds.filter((x: number) => x !== id); this.touch(); }
  tags(): string[] { return (this.d.tags ?? '').split(',').map((t: string) => t.trim()).filter((t: string) => t); }
  addTag(el: HTMLInputElement) { const v = el.value.trim(); if (v) { this.d.tags = [...this.tags(), v].join(', '); el.value = ''; this.touch(); } }
  removeTag(t: string) { this.d.tags = this.tags().filter(x => x !== t).join(', '); this.touch(); }
  removeRule(i: number) { if (confirm(`Remover a regra ${this.d.rules[i].ruleName}?`)) { this.d.rules.splice(i, 1); this.touch(); } }

  drop(i: number) {
    if (this.dragFrom < 0 || this.dragFrom === i) { this.dragOver = -1; return; }
    const [r] = this.d.rules.splice(this.dragFrom, 1);
    this.d.rules.splice(i, 0, r);
    this.dragFrom = -1; this.dragOver = -1; this.touch();
  }

  save(after?: () => void) {
    this.saving = true;
    this.store.save().subscribe({
      next: (r: any) => {
        const bad = (r.validation ?? []).filter((v: any) => !v.ok);
        this.store.load(+this.id, true).subscribe(() => {
          this.saving = false;
          if (bad.length) this.toast.show(`Rascunho v${r.versionNumber} salvo, mas ${bad.length} regra(s) não compilam: ${bad.map((b: any) => b.ruleName).join(', ')}`, 'error');
          else if (!after) this.toast.ok(`Rascunho v${r.versionNumber} salvo.`);
          if (after) after();
        });
      },
      error: () => this.saving = false,
    });
  }

  submit() {
    this.save(() => this.api.post(`/policies/${this.id}/submit`, { justification: this.d.changeNote }).subscribe({
      next: (r: any) => { this.submitting = false; this.toast.ok('Pedido de aprovação aberto.'); this.store.reset(); this.router.navigate(['/aprovacoes', r.id]); },
      error: () => this.store.load(+this.id, true).subscribe(),
    }));
  }

  discard() {
    if (!confirm('Excluir o rascunho e voltar para a versão publicada?')) return;
    this.api.delete(`/policies/${this.id}/draft`).subscribe(() => { this.toast.ok('Rascunho excluído.'); this.store.load(+this.id, true).subscribe(); });
  }

  rollback(v: any) {
    const why = prompt(`Voltar ${this.data.name} para a v${v.versionNumber}? Vale em todos os workflows que seguem a versão publicada. Motivo:`, `Voltar para a v${v.versionNumber}`);
    if (why === null) return;
    this.api.post(`/policies/${this.id}/rollback/${v.id}`, { justification: why }).subscribe((r: any) => {
      this.toast.ok('Pedido de rollback aberto.');
      this.store.reset();
      this.router.navigate(['/aprovacoes', r.id]);
    });
  }

  // ------------------------------------------------ testes
  private testBody(input: any, bureaus: any, context: any = null) {
    return { rules: this.store.toInput().rules, defaultResult: this.d.defaultResult, bureauIds: this.d.bureauIds, input, bureaus, context };
  }

  // a política lê o resultado de outra? (context.Policies.X)
  usesContext() { return JSON.stringify(this.d?.rules ?? []).includes('context.'); }
  tryContext = '{\n  "Policies": {\n    "EmailAgePolicy": { "Result": "PENDING", "DecidedBy": "EmailAge_EmailInexistente" },\n    "BlacklistPolicy": { "Result": "APPROVED" }\n  }\n}';

  tryNow() {
    const input = tryParse(this.tryInput);
    if (!input.ok) { this.toast.error('Entrada: JSON inválido.'); return; }
    const bureaus: any = {};
    for (const id of this.d.bureauIds) {
      const p = tryParse(this.tryBureaus[id] ?? '');
      if (!p.ok) { this.toast.error(`Resposta ${this.bureauName(id)}: JSON inválido.`); return; }
      bureaus[id] = p.value;
    }
    const ctx = this.usesContext() ? tryParse(this.tryContext) : { ok: true, value: null } as any;
    if (!ctx.ok) { this.toast.error('Resultado de outras políticas: JSON inválido.'); return; }
    this.api.post('/policies/test', this.testBody(input.value, bureaus, ctx.value)).subscribe(r => this.tryResult = r);
  }

  runTests() {
    for (const t of this.data.testCases) {
      this.api.post('/policies/test', this.testBody(t.input?.input ?? {}, t.input?.bureaus ?? {}, t.input?.context ?? null)).subscribe(r => this.testResults[t.id] = r);
    }
  }

  openTests() { this.testsOpen = true; this.testTab = 'saved'; this.runTests(); }

  useTest(t: any) {
    this.tryInput = pretty(t.input?.input ?? {});
    for (const [k, v] of Object.entries(t.input?.bureaus ?? {})) this.tryBureaus[+k] = pretty(v);
    if (t.input?.context) this.tryContext = pretty(t.input.context);
    this.tryNow();
  }

  openNewTest() {
    const bureaus: any = {};
    for (const id of this.d.bureauIds) bureaus[id] = tryParse(this.tryBureaus[id] ?? '').value ?? {};
    this.newTest = { name: '', expected: 'APPROVED', json: pretty({ input: tryParse(this.tryInput).value ?? {}, bureaus, ...(this.usesContext() ? { context: tryParse(this.tryContext).value ?? {} } : {}) }) };
  }

  saveTest() {
    const p = tryParse(this.newTest.json);
    if (!p.ok) { this.toast.error('JSON inválido.'); return; }
    this.api.post(`/policies/${this.id}/tests`, { name: this.newTest.name, input: p.value, expectedResult: this.newTest.expected }).subscribe(() => {
      this.newTest = null;
      this.api.get<any[]>(`/policies/${this.id}/tests`).subscribe(l => this.data.testCases = l);
      this.toast.ok('Teste salvo.');
    });
  }

  deleteTest(t: any) {
    if (!confirm(`Excluir o teste "${t.name}"?`)) return;
    this.api.delete(`/policies/${this.id}/tests/${t.id}`).subscribe(() => this.data.testCases = this.data.testCases.filter((x: any) => x.id !== t.id));
  }
}
