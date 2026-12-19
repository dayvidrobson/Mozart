import { Component, inject, Input, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService, pretty, resultClass, statusClass, tryParse } from '../../core/api.service';
import { ToastService } from '../../core/toast.service';
import { CodeEditorComponent } from '../../shared/code-editor.component';
import { HistoryComponent } from '../../shared/history.component';
import { ModalComponent } from '../../shared/modal.component';
import { RouteListComponent } from './route-list.component';

const SAMPLE = {
  Customer: { Document: '12345678901', Name: 'Cliente Teste', Email: 'cliente@exemplo.com', State: 'SP', City: 'São Paulo', Income: 5000 },
  Company: { Cnpj: '12345678000199', MonthlyRevenue: 50000 },
  Product: 'CONTA_PF', Channel: 'APP', Amount: 1000,
};

// Editor do Redirecionamento de Workflows (workflow de workflows): rotas em ordem,
// jornada padrão, simulação, histórico e aprovação (1 aprovação, como workflow).
@Component({
  selector: 'app-router-edit',
  imports: [FormsModule, RouterLink, CodeEditorComponent, HistoryComponent, ModalComponent, RouteListComponent],
  styles: [`
    .map { display: flex; flex-direction: column; gap: 8px; }
    .map-row { display: grid; grid-template-columns: 22px 1fr; gap: 8px; align-items: start; font-size: 13px; }
    .map-row .n { font-family: var(--mono); color: var(--muted); font-size: 12px; padding-top: 2px; }
    .map-row .to { font-weight: 600; }
    .map-row.hit { background: #eaf6ee; border-radius: 6px; padding: 4px; }
    .trace-item { display: grid; grid-template-columns: 26px 1fr auto; gap: 10px; padding: 7px 0; border-bottom: 1px solid var(--line); font-size: 13px; }
    .trace-item .n { color: var(--muted); font-family: var(--mono); font-size: 12px; }
    .trace-item.note { color: var(--muted); font-style: italic; }
    .trace-item.stop { background: #fff4f2; border-left: 3px solid #c2410c; padding-left: 8px; }
    .result-box { display: flex; flex-wrap: wrap; gap: 16px; align-items: center; padding: 12px 16px; border-radius: 8px; background: #f3f5f8; }
    .kv { display: flex; flex-direction: column; font-size: 12px; color: var(--muted); }
    .kv b { font-size: 15px; color: var(--text); font-weight: 600; }
  `],
  template: `
  @if (data && d) {
  <main class="page">
    <div class="crumbs"><a routerLink="/redirecionamentos">FraudSys › Mozart › Redirecionamento de Workflows</a> › {{ data.name }}</div>
    <div class="head">
      <div class="head-title">
        <h1>{{ d.name }}</h1>
        <span class="chip blue lg">Workflow de workflows</span>
        @if (data.currentVersionNumber) { <span class="chip green lg">v{{ data.currentVersionNumber }} · Publicada</span> }
        @if (data.inFlight) { <span class="chip lg" [class]="cls(data.inFlight.status)">v{{ data.inFlight.versionNumber }} · {{ data.inFlight.statusLabel }}</span> }
        @if (dirty) { <span class="chip blue lg">alterações não salvas</span> }
      </div>
      <label class="check"><input type="checkbox" [checked]="data.enabled" (change)="toggleEnabled($event)"> Estado: <b>{{ data.enabled ? 'Ativo' : 'Inativo' }}</b></label>
    </div>

    @if (readonly) {
      <div class="banner warn">A v{{ data.inFlight.versionNumber }} está em aprovação. Para editar, aguarde a decisão.
        @if (data.changeRequest) { <a [routerLink]="['/aprovacoes', data.changeRequest.id]">Ver pedido</a> }</div>
    } @else if (!data.inFlight && data.currentVersionNumber) {
      <div class="banner info">Você está vendo a v{{ data.currentVersionNumber }} publicada. Ao salvar, nasce o rascunho v{{ nextVersion() }}.</div>
    }

    <div class="grid-fields">
      <label class="field">Nome<input [(ngModel)]="d.name" (ngModelChange)="touch()" [disabled]="readonly"></label>
      <label class="field">Descritivo<input [(ngModel)]="d.description" (ngModelChange)="touch()" [disabled]="readonly"></label>
      <div class="field">Client IDs (vinculados pelo parceiro)
        <div class="row" style="gap:6px; padding:6px 0; min-height:37px; border-bottom:1px solid var(--field)">
          @for (c of data.clientIds; track c) { <span class="chip gray mono">{{ c }}</span> } @empty { <span class="small muted">Nenhum</span> }
        </div>
      </div>
    </div>

    @if (problems.length || warnings.length) {
      <section class="card tight stack-sm">
        @for (p of problems; track $index) { <span class="msg-err">✗ {{ p }}</span> }
        @for (p of warnings; track $index) { <span class="msg-warn">⚠ {{ p }}</span> }
      </section>
    }

    <div class="cols">
      <div class="main-col">
        <section class="card stack">
          <div class="card-head"><div><h2>1. Rotas</h2>
            <p>Avaliadas de cima para baixo: a <b>primeira verdadeira</b> escolhe a jornada. Nenhuma verdadeira = workflow padrão. As rotas leem os dados recebidos (<code>input.</code>).</p></div></div>
          <app-route-list [config]="cfg" [workflows]="targets()" [readonly]="readonly" (changed)="touch()" />
        </section>

        <section class="card stack">
          <div class="card-head"><div><h2>2. Simular</h2><p>Mostra qual rota bate e roda a jornada escolhida inteira (com as políticas e a condição de parada dela). Bureaus usam a resposta de exemplo.</p></div>
            <label class="field" style="min-width:220px">Versão
              <select [(ngModel)]="simVersion">
                @if (data.currentVersionId) { <option [ngValue]="null">Publicada (v{{ data.currentVersionNumber }})</option> }
                @if (data.inFlight) { <option [ngValue]="data.inFlight.id">v{{ data.inFlight.versionNumber }} · {{ data.inFlight.statusLabel }} (salva)</option> }
              </select></label>
          </div>
          <app-code [(value)]="simInput" [minHeight]="190" label="Dados da requisição" />
          <div class="row" style="gap:6px">
            <span class="small muted">Exemplos:</span>
            @for (p of products; track p) { <button class="chip gray" style="border:0; cursor:pointer" (click)="setProduct(p)">Product = {{ p }}</button> }
            <button class="chip gray" style="border:0; cursor:pointer" (click)="setAmount(250000)">Amount = 250.000</button>
          </div>
          <div class="footer-actions" style="margin-top:0">
            @if (dirty) { <span class="small msg-warn" style="align-self:center">A simulação usa a versão salva.</span> }
            <button class="btn btn-primary" (click)="simulate()" [disabled]="simulating">Simular</button>
          </div>
          @if (sim) {
            <div class="result-box">
              <div class="kv">Rota<b>{{ chosen() }}</b></div>
              <div class="kv">Jornada<b>{{ chosenWorkflow() }}</b></div>
              <div class="kv">Resultado<span class="chip lg" [class]="rc(sim.result)" style="margin-top:4px">{{ sim.resultLabel }}</span></div>
              <div class="kv">Custo estimado<b>{{ money(sim.estimatedCost) }}</b></div>
            </div>
            <div>
              @for (t of sim.trace; track $index) {
                <div class="trace-item" [class.note]="t.type === 'NOTE'" [class.stop]="t.type === 'STOP'">
                  <span class="n">{{ $index + 1 }}</span>
                  <div>@if (t.type !== 'NOTE') { <b>{{ t.name }}</b><br> }<span class="small">{{ t.detail }}</span></div>
                  @if (t.outcome && t.outcome !== '*') { <span class="chip" [class]="rc(t.outcome)">{{ t.outcomeLabel }}</span> }
                </div>
              }
            </div>
          }
        </section>
      </div>

      <aside class="side-col">
        <section class="card tight stack-sm">
          <h2>Mapa das jornadas</h2>
          <div class="map">
            @for (r of cfg.rules; track $index) {
              <div class="map-row" [class.hit]="sim && chosenIndex() === $index"><span class="n">{{ $index + 1 }}</span>
                <span>{{ r.name }}@if (r.journey) { <span class="muted"> · {{ r.journey }}</span> }<br>→ @if (r.workflowId) { <a class="to" [routerLink]="['/workflows', r.workflowId]">{{ wfName(r.workflowId) }}</a> } @else { <span class="msg-err">sem destino</span> }</span></div>
            }
            <div class="map-row" [class.hit]="sim && chosenIndex() === -1"><span class="n">∗</span>
              <span class="muted">Padrão<br>→ @if (cfg.defaultWorkflowId) { <a class="to" [routerLink]="['/workflows', cfg.defaultWorkflowId]">{{ wfName(cfg.defaultWorkflowId) }}</a> } @else { <span class="msg-err">escolha</span> }</span></div>
          </div>
        </section>
        @if (data.bindings?.length) {
          <section class="card tight stack-sm">
            <h2>Quem usa</h2>
            @for (b of data.bindings; track $index) { <span class="small">{{ b.partner }}@if (b.product) { · {{ b.product }} } ({{ b.executionMode === 'SYNC' ? 'síncrono' : b.executionMode === 'BOTH' ? 'síncrono e assíncrono' : 'assíncrono' }})</span> }
          </section>
        }
        <app-history [versions]="data.versions" (rollback)="rollback($event)" note="Voltar cria uma versão nova com as rotas da escolhida e passa por 1 aprovação." />
      </aside>
    </div>

    <div class="footer-actions">
      @if (data.inFlight?.status === 'DRAFT' && data.currentVersionNumber) { <button class="btn btn-danger" (click)="discard()">Excluir rascunho</button> }
      <button class="btn btn-outline" (click)="save()" [disabled]="readonly || saving">Salvar</button>
      <button class="btn btn-primary" (click)="submitting = true" [disabled]="readonly || saving">Enviar para aprovação</button>
    </div>
  </main>
  }
  @if (submitting) {
    <app-modal title="Enviar para aprovação" (close)="submitting = false">
      <p class="small muted">Salva o rascunho, valida as rotas (compilam? destinos publicados?) e abre o pedido. Precisa de 1 aprovação.</p>
      <label class="field">Justificativa<input [(ngModel)]="d.changeNote" placeholder="O que muda e por quê"></label>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="submitting = false">Cancelar</button><button class="btn btn-primary" (click)="submit()">Enviar</button></div>
    </app-modal>
  }`
})
export class RouterEditComponent implements OnInit {
  @Input() id!: string;
  private api = inject(ApiService);
  private toast = inject(ToastService);
  private router = inject(Router);
  data: any; d: any; cfg: any = { rules: [], defaultWorkflowId: null }; lookups: any;
  dirty = false; saving = false; submitting = false; simulating = false;
  problems: string[] = []; warnings: string[] = [];
  simInput = pretty(SAMPLE); simVersion: number | null = null; sim: any;
  products = ['PIX', 'CONTA_PF', 'CONSORCIO', 'CARTAO'];
  rc = resultClass; cls = statusClass;

  get readonly() { return !!this.data?.inFlight && this.data.inFlight.status !== 'DRAFT'; }

  ngOnInit() { this.api.lookups(true).subscribe(l => { this.lookups = l; this.load(); }); }

  load() {
    this.api.get(`/workflows/${this.id}`).subscribe(r => {
      if (r.kind !== 'ROUTER') { this.router.navigate(['/workflows', r.id], { replaceUrl: true }); return; }
      this.data = r;
      const e = r.editing;
      this.d = { name: e.name, description: e.description, tags: e.tags, changeNote: '' };
      const step = e.steps.find((s: any) => s.type === 'REDIRECT');
      this.cfg = JSON.parse(JSON.stringify(step?.config ?? { rules: [], defaultWorkflowId: null }));
      this.cfg.rules = this.cfg.rules ?? [];
      this.dirty = false;
      this.simVersion = r.currentVersionId ? null : r.inFlight?.id ?? null;
      this.problems = []; this.warnings = [];
      if (e.status === 'DRAFT') this.api.post(`/workflows/${this.id}/validate/${e.id}`).subscribe(v => { this.problems = v.errors; this.warnings = v.warnings; });
    });
  }

  touch() { this.dirty = true; }
  nextVersion() { return Math.max(...this.data.versions.map((v: any) => v.versionNumber)) + 1; }
  targets() { return (this.lookups?.workflows ?? []).filter((w: any) => w.id !== +this.id); }
  wfName(id: number) { return this.lookups?.workflows.find((w: any) => w.id === id)?.name ?? `#${id}`; }
  money(v: number) { return (v ?? 0).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' }); }

  private body() {
    const rules = this.cfg.rules.map((r: any) => ({
      name: r.name, journey: r.journey || null, workflowId: r.workflowId, authoringMode: r.authoringMode ?? 'CODE',
      conditionTree: r.authoringMode === 'BUILDER' ? r.conditionTree : null, expression: r.authoringMode === 'BUILDER' ? null : r.expression,
    }));
    return {
      name: this.d.name, description: this.d.description, tags: this.d.tags, enabledReversion: false, changeNote: this.d.changeNote || null,
      steps: [{ key: 'redirecionar', name: 'Redirecionamento', type: 'REDIRECT', isStart: true, config: { rules, defaultWorkflowId: this.cfg.defaultWorkflowId }, x: 280, y: 40 }],
      transitions: [],
    };
  }

  save(after?: () => void) {
    this.saving = true;
    this.api.put(`/workflows/${this.id}/draft`, this.body()).subscribe({
      next: (r: any) => {
        this.saving = false; this.load();
        setTimeout(() => { this.problems = r.problems ?? []; this.warnings = r.warnings ?? []; }, 300);
        if (r.problems?.length) this.toast.show(`Rascunho v${r.versionNumber} salvo, mas há ${r.problems.length} problema(s).`, 'error');
        else if (!after) this.toast.ok(`Rascunho v${r.versionNumber} salvo.`);
        if (after) after();
      },
      error: () => this.saving = false,
    });
  }

  submit() {
    this.save(() => this.api.post(`/workflows/${this.id}/submit`, { justification: this.d.changeNote }).subscribe({
      next: (r: any) => { this.submitting = false; this.toast.ok('Pedido de aprovação aberto.'); this.router.navigate(['/aprovacoes', r.id]); },
    }));
  }

  discard() {
    if (!confirm('Excluir o rascunho e voltar para a versão publicada?')) return;
    this.api.delete(`/workflows/${this.id}/draft`).subscribe(() => { this.toast.ok('Rascunho excluído.'); this.load(); });
  }

  rollback(v: any) {
    const why = prompt(`Voltar ${this.data.name} para a v${v.versionNumber}? Motivo:`, `Voltar para a v${v.versionNumber}`);
    if (why === null) return;
    this.api.post(`/workflows/${this.id}/rollback/${v.id}`, { justification: why }).subscribe((r: any) => { this.toast.ok('Pedido de rollback aberto.'); this.router.navigate(['/aprovacoes', r.id]); });
  }

  toggleEnabled(e: Event) {
    const on = (e.target as HTMLInputElement).checked;
    if (!confirm(on ? 'Ligar agora? Vale na hora, sem aprovação.' : 'Desligar agora? As requisições deixam de ser processadas.')) { (e.target as HTMLInputElement).checked = !on; return; }
    this.api.post(`/workflows/${this.id}/enabled`, { enabled: on }).subscribe(() => { this.data.enabled = on; this.toast.ok(on ? 'Ligado.' : 'Desligado.'); });
  }

  // ------------------------------------------------ simulação
  setProduct(p: string) { const v = tryParse(this.simInput); if (v.ok) { v.value.Product = p; this.simInput = pretty(v.value); } }
  setAmount(a: number) { const v = tryParse(this.simInput); if (v.ok) { v.value.Amount = a; this.simInput = pretty(v.value); } }
  simulate() {
    const input = tryParse(this.simInput);
    if (!input.ok) { this.toast.error('Dados da requisição: JSON inválido.'); return; }
    this.simulating = true;
    this.api.post(`/workflows/${this.id}/simulate`, { input: input.value, bureaus: {}, versionId: this.simVersion }).subscribe({
      next: r => { this.simulating = false; this.sim = r; },
      error: () => this.simulating = false,
    });
  }
  private redirectNote(): string { return this.sim?.trace.find((t: any) => t.type === 'NOTE' && /Redirecionado|padrão/.test(t.detail))?.detail ?? ''; }
  chosenIndex(): number {
    const m = /pela regra (.+)$/.exec(this.redirectNote());
    return m ? this.cfg.rules.findIndex((r: any) => r.name === m[1]) : -1;
  }
  chosen() { const i = this.chosenIndex(); return i >= 0 ? `${i + 1}. ${this.cfg.rules[i].name}` : 'Padrão (nenhuma rota bateu)'; }
  chosenWorkflow() { const m = /(?:Redirecionado para|no padrão) (.+?)(?: pela regra|$)/.exec(this.redirectNote()); return m?.[1] ?? '—'; }
}
