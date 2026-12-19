import { Component, inject, Input, OnInit } from '@angular/core';
import { DecimalPipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService, fmtDate, pretty, statusClass, tryParse } from '../../core/api.service';
import { ToastService } from '../../core/toast.service';
import { HistoryComponent } from '../../shared/history.component';
import { ModalComponent } from '../../shared/modal.component';
import { CodeEditorComponent } from '../../shared/code-editor.component';

@Component({
  selector: 'app-bureau-edit',
  imports: [FormsModule, RouterLink, HistoryComponent, ModalComponent, CodeEditorComponent, DecimalPipe],
  template: `
  @if (b) {
  <main class="page">
    <div class="crumbs"><a routerLink="/bureaus">FraudSys › Mozart › Bureau</a> › {{ b.name }}</div>
    <div class="head">
      <div class="head-title">
        <h1>{{ b.name }}</h1>
        @if (b.currentVersionNumber) { <span class="chip green lg">v{{ b.currentVersionNumber }} · Publicada</span> }
        @if (b.inFlight) { <span class="chip lg" [class]="cls(b.inFlight.status)">v{{ b.inFlight.versionNumber }} · {{ b.inFlight.statusLabel }}</span> }
        @if (!b.enabled) { <span class="chip red lg">Desligado agora</span> }
      </div>
      <div class="row">
        @if (b.enabled) { <button class="btn btn-danger" (click)="disabling = true">Desligar agora</button> }
        @else { <button class="btn btn-outline" (click)="setEnabled(true)">Religar</button> }
      </div>
    </div>

    @if (!b.enabled) { <div class="banner error"><b>Desligado:</b> {{ b.disabledReason }}. Os workflows recebem "Indisponível" deste bureau e seguem o caminho de falha.</div> }
    @if (readonly) {
      <div class="banner warn">A v{{ b.inFlight.versionNumber }} está em aprovação: a edição volta quando o pedido for decidido.
        @if (b.changeRequest) { <a [routerLink]="['/aprovacoes', b.changeRequest.id]">Ver pedido</a> }</div>
    }

    <div class="grid-fields">
      <label class="field">Nome<input [(ngModel)]="identity.name"></label>
      <label class="field">Status
        <select [(ngModel)]="identity.status">@for (s of lookups?.bureauStatuses; track s) { <option [value]="s">{{ s }}</option> }</select></label>
      <label class="field">Categoria do validador
        <select [(ngModel)]="identity.categoryId">@for (c of lookups?.categories; track c.id) { <option [ngValue]="c.id">{{ c.name }}</option> }</select></label>
      <label class="field">Descrição<input [(ngModel)]="identity.description"></label>
    </div>

    <div class="cols">
      <div class="main-col">
        <section class="card">
          <div class="card-head">
            <div><h2>1. Campos para criação de regras</h2>
              <p>O que as regras podem ler da resposta deste bureau. Nas regras: <code>{{ v.parameterName || 'bureau' }}.Caminho</code></p></div>
            <div class="row">
              <button class="btn btn-ghost btn-sm" (click)="pasting = true" [disabled]="readonly">Colar resposta de exemplo</button>
              <button class="btn btn-primary btn-sm" (click)="addField()" [disabled]="readonly">+ Campo</button>
            </div>
          </div>
          <div class="table-wrap">
            <table class="t" style="min-width:760px">
              <thead><tr><th style="width:18%">Campo</th><th style="width:12%">Tipo</th><th style="width:20%">Caminho na resposta</th><th>Descrição</th><th style="width:16%">Usado em</th><th style="width:4%"></th></tr></thead>
              <tbody>
                @for (f of v.fields; track $index) {
                  <tr>
                    <td><input class="inline-input" [(ngModel)]="f.name" [disabled]="readonly" aria-label="Nome do campo"></td>
                    <td><select class="inline-input" [(ngModel)]="f.type" [disabled]="readonly" aria-label="Tipo">
                      @for (t of lookups?.fieldTypes; track t.code) { <option [ngValue]="t.code">{{ t.label }}</option> }</select></td>
                    <td><input class="inline-input mono" [(ngModel)]="f.path" [disabled]="readonly" aria-label="Caminho"></td>
                    <td><input class="inline-input" [(ngModel)]="f.description" [disabled]="readonly" aria-label="Descrição"></td>
                    <td>@if (f.isNew) { <span class="chip blue">novo</span> }
                        @for (u of f.usedIn; track u) { <span class="chip gray" style="margin:2px">{{ u }}</span> }
                        @if (!f.isNew && !f.usedIn?.length) { <span class="muted small">—</span> }</td>
                    <td><button class="btn-icon" (click)="removeField($index)" [disabled]="readonly || f.usedIn?.length" [title]="f.usedIn?.length ? 'Usado em política publicada' : 'Remover'" aria-label="Remover campo">✕</button></td>
                  </tr>
                } @empty { <tr><td colspan="6" class="empty">Nenhum campo. Cole uma resposta de exemplo para sugerir os campos.</td></tr> }
              </tbody>
            </table>
          </div>
        </section>

        <section class="card">
          <div class="card-head"><div><h2>2. Integração</h2><p>O protocolo fica no conector (código). Endpoint, timeout e resposta ficam aqui, versionados.</p></div></div>
          <div class="grid-fields">
            <label class="field">Conector<select [(ngModel)]="v.connector" [disabled]="readonly">
              <option value="REST_JSON">REST JSON</option><option value="SOAP_XML">SOAP XML</option><option value="CUSTOM">Específico (código)</option></select></label>
            <label class="field">Modo<select [(ngModel)]="v.callMode" [disabled]="readonly">
              <option value="SYNC">Síncrono</option><option value="ASYNC">Assíncrono (callback)</option></select></label>
            <label class="field">Timeout padrão (ms)<input type="number" [(ngModel)]="v.timeoutMs" [disabled]="readonly"></label>
            <label class="field">Cache padrão (segundos)<input type="number" [(ngModel)]="v.cacheSeconds" [disabled]="readonly"></label>
            <label class="field">Endpoint<input [(ngModel)]="v.endpoint" [disabled]="readonly"></label>
            <label class="field">Credencial (Secrets Manager)<input [(ngModel)]="v.credentialRef" [disabled]="readonly"></label>
            <label class="field">Nome nas regras<input class="mono" [(ngModel)]="v.parameterName" [disabled]="readonly"></label>
            <label class="field">Tentativas<input type="number" [(ngModel)]="v.retries" [disabled]="readonly"></label>
          </div>
          <div class="stack-sm" style="margin-top:16px">
            <span class="muted small">Resposta de exemplo (base do simulador e dos testes)</span>
            <app-code [(value)]="sample" [readonly]="readonly" [minHeight]="120" label="Resposta de exemplo" />
            @if (sampleError) { <span class="msg-err">JSON inválido: {{ sampleError }}</span> }
          </div>
        </section>

        <section class="card">
          <div class="card-head"><div><h2>3. Partners e custo</h2><p>Quem usa este bureau e quanto custa (preço com vigência).</p></div></div>
          <div class="table-wrap">
            <table class="t">
              <thead><tr><th>Partner</th><th>Contrato</th><th>Limite mensal</th><th>Orçamento</th><th>Ao atingir</th></tr></thead>
              <tbody>
                @for (p of b.partners; track $index) {
                  <tr><td style="font-weight:500">{{ p.name }}</td><td>{{ p.contractMode === 'PLATFORM' ? 'Contrato da plataforma' : 'Credencial do partner' }}</td>
                    <td>{{ p.monthlyCallLimit ? (p.monthlyCallLimit | number) + ' chamadas' : '—' }}</td>
                    <td>{{ p.monthlyBudget ? 'R$ ' + (p.monthlyBudget | number:'1.2-2') : '—' }}</td>
                    <td>{{ p.onLimit === 'BLOCK' ? 'Bloqueia' : 'Avisa' }}</td></tr>
                } @empty { <tr><td colspan="5" class="empty">Nenhum partner usa este bureau.</td></tr> }
              </tbody>
            </table>
          </div>
          <div class="stack-sm" style="margin-top:14px">
            @for (c of b.costs; track $index) {
              <div class="small"><b>{{ c.partner }}</b> · desde {{ c.validFrom }} ·
                @for (t of c.tiers; track t.fromCall) { <span>{{ t.fromCall | number }}{{ t.toCall ? '–' + (t.toCall | number) : '+' }}: R$ {{ t.unitCost | number:'1.2-4' }} </span> }
                @if (c.monthlyFee) { <span class="muted">· mensalidade R$ {{ c.monthlyFee | number:'1.2-2' }}</span> }
              </div>
            }
          </div>
        </section>
      </div>

      <aside class="side-col">
        <section class="card tight stack">
          <h2>Onde é usado</h2>
          @for (p of b.policies; track p.policyId) { <a [routerLink]="['/politicas', p.policyId]">{{ p.policyName }}</a> }
          @empty { <span class="muted small">Nenhuma política publicada usa este bureau.</span> }
        </section>
        <app-history [versions]="b.versions" (rollback)="rollback($event)"
          note="Voltar uma versão de bureau vale na hora para todos os workflows (rollback sem aprovação, só auditado)." />
        <section class="card tight stack">
          <h2>Desligar agora</h2>
          <p class="small muted">Chave de emergência: vale na hora, sem aprovação, e fica na auditoria. Com o bureau desligado, os passos recebem "Indisponível".</p>
          @for (a of b.audit; track $index) { <span class="small">{{ date(a.occurredAt) }} · {{ a.action === 'DISABLED' ? 'desligado' : 'religado' }}</span> }
        </section>
      </aside>
    </div>

    <div class="footer-actions">
      @if (b.inFlight?.status === 'DRAFT' && b.currentVersionNumber) { <button class="btn btn-danger" (click)="discard()">Excluir rascunho</button> }
      <button class="btn btn-outline" (click)="save()" [disabled]="saving">Salvar</button>
      <button class="btn btn-primary" (click)="submitting = true" [disabled]="readonly || saving">Enviar para aprovação</button>
    </div>
  </main>
  }

  @if (pasting) {
    <app-modal title="Colar resposta de exemplo" [wide]="true" (close)="pasting = false">
      <p class="muted small">Cole um JSON de resposta do bureau. Os campos encontrados entram na tabela (os que já existem são mantidos).</p>
      <app-code [(value)]="pasteText" [minHeight]="220" label="JSON de resposta" />
      <div class="footer-actions"><button class="btn btn-ghost" (click)="pasting = false">Cancelar</button><button class="btn btn-primary" (click)="applyPaste()">Usar campos</button></div>
    </app-modal>
  }
  @if (disabling) {
    <app-modal title="Desligar {{ b.name }} agora" (close)="disabling = false">
      <p class="small">Os workflows deixam de chamar o bureau na hora. Não passa por aprovação, mas fica auditado.</p>
      <label class="field">Motivo<input [(ngModel)]="disableReason" placeholder="Ex.: fornecedor fora do ar desde 14h"></label>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="disabling = false">Cancelar</button><button class="btn btn-primary" (click)="setEnabled(false)" [disabled]="!disableReason">Desligar</button></div>
    </app-modal>
  }
  @if (submitting) {
    <app-modal title="Enviar para aprovação" (close)="submitting = false">
      <p class="small muted">Salva o rascunho e abre um pedido. Quem envia não pode aprovar.</p>
      <label class="field">Justificativa<input [(ngModel)]="justification" placeholder="O que muda e por quê"></label>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="submitting = false">Cancelar</button><button class="btn btn-primary" (click)="submit()">Enviar</button></div>
    </app-modal>
  }
  `
})
export class BureauEditComponent implements OnInit {
  @Input() id!: string;
  private api = inject(ApiService);
  private toast = inject(ToastService);
  private router = inject(Router);
  b: any; v: any = {}; identity: any = {}; lookups: any;
  sample = ''; sampleError = '';
  pasting = false; pasteText = ''; disabling = false; disableReason = ''; submitting = false; justification = ''; saving = false;
  cls = statusClass; date = fmtDate;

  get readonly() { return this.b?.inFlight && this.b.inFlight.status !== 'DRAFT'; }

  ngOnInit() { this.api.lookups().subscribe(l => this.lookups = l); this.load(); }

  load() {
    this.api.get(`/bureaus/${this.id}`).subscribe((b: any) => {
      this.b = b;
      this.v = JSON.parse(JSON.stringify(b.editing ?? {}));
      this.v.fields = this.v.fields ?? [];
      this.sample = pretty(this.v.sampleResponse);
      this.identity = { name: b.name, status: b.status, categoryId: b.categoryId, description: b.description };
      this.justification = this.v.status === 'DRAFT' ? (this.v.changeNote ?? '') : '';
    });
  }

  addField() { this.v.fields.push({ name: '', type: 1, path: '', description: '', isNew: true, usedIn: [] }); }
  removeField(i: number) { this.v.fields.splice(i, 1); }

  applyPaste() {
    const p = tryParse(this.pasteText);
    if (!p.ok) { this.toast.error('JSON inválido: ' + p.error); return; }
    this.api.post<any[]>('/bureaus/suggest-fields', p.value).subscribe(list => {
      let added = 0;
      for (const f of list) if (!this.v.fields.some((x: any) => x.path === f.path)) { this.v.fields.push({ ...f, description: '', isNew: true, usedIn: [] }); added++; }
      this.sample = pretty(p.value);
      this.pasting = false;
      this.toast.ok(`${added} campo(s) incluído(s).`);
    });
  }

  private body() {
    const p = tryParse(this.sample);
    this.sampleError = p.ok ? '' : p.error!;
    if (!p.ok) return null;
    return {
      callMode: this.v.callMode, timeoutMs: this.v.timeoutMs, cacheSeconds: this.v.cacheSeconds, connector: this.v.connector, endpoint: this.v.endpoint,
      credentialRef: this.v.credentialRef, parameterName: this.v.parameterName, retries: this.v.retries, sampleResponse: p.value,
      fields: this.v.fields.map((f: any) => ({ path: f.path, name: f.name || f.path, type: f.type, description: f.description })), changeNote: this.justification || null,
    };
  }

  save(after?: () => void) {
    const body = this.body();
    if (!body) return;
    this.saving = true;
    this.api.put(`/bureaus/${this.id}`, this.identity).subscribe({
      next: () => {
        if (this.readonly) { this.saving = false; this.toast.ok('Dados do bureau salvos.'); this.load(); return; }
        this.api.put(`/bureaus/${this.id}/draft`, body).subscribe({
          next: (r: any) => { this.saving = false; this.api.lookups(true); if (after) after(); else { this.toast.ok(`Rascunho v${r.versionNumber} salvo.`); this.load(); } },
          error: () => this.saving = false,
        });
      }, error: () => this.saving = false,
    });
  }

  submit() {
    this.save(() => this.api.post(`/bureaus/${this.id}/submit`, { justification: this.justification }).subscribe({
      next: (r: any) => { this.submitting = false; this.toast.ok('Pedido de aprovação aberto.'); this.router.navigate(['/aprovacoes', r.id]); },
      error: () => this.load(),
    }));
  }

  discard() {
    if (!confirm('Excluir o rascunho e voltar para a versão publicada?')) return;
    this.api.delete(`/bureaus/${this.id}/draft`).subscribe(() => { this.toast.ok('Rascunho excluído.'); this.load(); });
  }

  setEnabled(enabled: boolean) {
    this.api.post(`/bureaus/${this.id}/enabled`, { enabled, reason: this.disableReason }).subscribe(() => {
      this.disabling = false; this.disableReason = '';
      this.toast.ok(enabled ? 'Bureau religado.' : 'Bureau desligado agora.');
      this.load();
    });
  }

  rollback(v: any) {
    const why = prompt(`Voltar ${this.b.name} para a v${v.versionNumber}? Motivo:`, `Voltar para a v${v.versionNumber}`);
    if (why === null) return;
    this.api.post(`/bureaus/${this.id}/rollback/${v.id}`, { justification: why }).subscribe((r: any) => {
      this.toast.ok('Rollback registrado.');
      this.router.navigate(['/aprovacoes', r.id]);
    });
  }
}
