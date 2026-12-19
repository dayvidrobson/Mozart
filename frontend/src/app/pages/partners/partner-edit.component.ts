import { Component, inject, Input, OnInit } from '@angular/core';
import { DecimalPipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiService, fmtDate } from '../../core/api.service';
import { ToastService } from '../../core/toast.service';
import { ModalComponent } from '../../shared/modal.component';

const EVENTS: Record<string, string> = { DECISION: 'Decisão final', MANUAL_ANALYSIS: 'Foi para análise manual', REVERSAL: 'Reversão', ERROR: 'Erro no processamento' };
const AUTH: Record<string, string> = { NONE: 'Sem autenticação', HMAC: 'Assinatura HMAC', API_KEY: 'API key', OAUTH2: 'OAuth2 (client credentials)' };

@Component({
  selector: 'app-partner-edit',
  imports: [FormsModule, RouterLink, ModalComponent, DecimalPipe],
  styles: [`
    .events { display: flex; flex-wrap: wrap; gap: 10px; }
    .audit { display: flex; flex-direction: column; gap: 8px; font-size: 13px; }
  `],
  template: `
  @if (p) {
  <main class="page">
    <div class="crumbs"><a routerLink="/parceiros">FraudSys › Mozart › Parceiros</a> › {{ p.name }}</div>
    <div class="head">
      <div class="head-title"><h1>{{ p.name }}</h1><span class="chip lg" [class]="statusCls(p.status)">{{ p.statusLabel }}</span><span class="chip gray lg mono">{{ p.code }}</span></div>
    </div>
    @if (!p.canEdit) { <div class="banner info">Só o Administrador altera parceiros. Você pode consultar.</div> }
    @if (p.status !== 'ACTIVE') { <div class="banner warn">Parceiro {{ p.statusLabel.toLowerCase() }}: o Receiver recusa as requisições dele.</div> }

    <div class="cols">
      <div class="main-col">
        <section class="card stack">
          <div class="card-head"><div><h2>1. Dados do parceiro</h2><p>Muda na hora (sem aprovação) e fica na auditoria.</p></div></div>
          <div class="grid-fields">
            <label class="field">Nome<input [(ngModel)]="d.name" [disabled]="!p.canEdit"></label>
            <label class="field">Código<input [(ngModel)]="d.code" (ngModelChange)="d.code = $event.toUpperCase()" [disabled]="!p.canEdit" class="mono"></label>
            <label class="field">CNPJ<input [(ngModel)]="d.document" [disabled]="!p.canEdit"></label>
            <label class="field">Prioridade padrão na fila<select [(ngModel)]="d.defaultPriorityTierId" [disabled]="!p.canEdit">
              @for (t of tiers; track t.priorityTierId) { <option [ngValue]="t.priorityTierId">{{ t.name }}</option> }</select></label>
            <label class="field">Situação<select [(ngModel)]="d.status" [disabled]="!p.canEdit">
              <option value="ACTIVE">Ativo</option><option value="SUSPENDED">Suspenso (bloqueio temporário)</option><option value="INACTIVE">Inativo</option></select></label>
          </div>
          @if (p.canEdit) { <div class="footer-actions" style="margin-top:0"><button class="btn btn-primary" (click)="saveData()">Salvar dados</button></div> }
        </section>

        <section class="card stack">
          <div class="card-head">
            <div><h2>2. Client IDs (Cognito)</h2><p>Credenciais máquina a máquina que o parceiro usa para chamar o Receiver. Para trocar a credencial, crie uma nova e revogue a antiga.</p></div>
            @if (p.canEdit) { <button class="btn btn-outline btn-sm" (click)="newClient = { cognitoClientId: '', description: '' }">+ Client ID</button> }
          </div>
          <div class="table-wrap">
            <table class="t">
              <thead><tr><th>Client ID</th><th>Descrição</th><th style="width:20%">Criado</th><th style="width:12%">Situação</th><th style="width:10%"></th></tr></thead>
              <tbody>
                @for (c of p.apiClients; track c.id) {
                  <tr>
                    <td class="mono small">{{ c.cognitoClientId }}</td><td>{{ c.description }}</td>
                    <td class="small muted">{{ date(c.createdAt) }} · {{ c.createdBy }}</td>
                    <td>@if (c.active) { <span class="chip green">Ativo</span> } @else { <span class="chip gray">Revogado</span><br><span class="small muted">{{ date(c.revokedAt) }}</span> }</td>
                    <td>@if (c.active && p.canEdit) { <button class="btn-link danger" (click)="revoke(c)">Revogar</button> }</td>
                  </tr>
                } @empty { <tr><td colspan="5" class="empty">Nenhum Client ID: o parceiro ainda não consegue integrar.</td></tr> }
              </tbody>
            </table>
          </div>
        </section>

        <section class="card stack">
          <div class="card-head">
            <div><h2>3. Workflows do parceiro</h2><p>Qual workflow roda para cada produto e canal. O vínculo mais específico vence; empate, a menor precedência.</p></div>
            @if (p.canEdit) { <button class="btn btn-outline btn-sm" (click)="editBinding(null)">+ Vínculo</button> }
          </div>
          <div class="table-wrap">
            <table class="t" style="min-width:760px">
              <thead><tr><th style="width:12%">Produto</th><th style="width:10%">Canal</th><th>Workflow</th><th style="width:16%">Execução</th><th style="width:16%">Se passar do tempo</th><th style="width:10%">Precedência</th><th style="width:10%"></th></tr></thead>
              <tbody>
                @for (b of p.bindings; track b.id) {
                  <tr>
                    <td>{{ b.product || 'Todos' }}</td><td>{{ b.channel || 'Todos' }}</td>
                    <td><a [routerLink]="['/workflows', b.workflowId]" style="font-weight:600">{{ b.workflowName }}</a></td>
                    <td>{{ modeLabel(b.executionMode) }}@if (b.syncTimeoutMs) { <br><span class="small muted">espera até {{ b.syncTimeoutMs }} ms</span> }</td>
                    <td class="small">{{ b.executionMode === 'ASYNC' ? '—' : (b.onSyncTimeout === 'FAIL' ? 'Devolve erro' : 'Devolve "em análise" e segue no webhook') }}</td>
                    <td>{{ b.precedence }}</td>
                    <td>@if (p.canEdit) { <button class="btn-link" (click)="editBinding(b)">Editar</button> <button class="btn-icon" (click)="removeBinding(b)" aria-label="Remover vínculo">✕</button> }</td>
                  </tr>
                } @empty { <tr><td colspan="7" class="empty">Nenhum workflow ligado: as requisições do parceiro são recusadas.</td></tr> }
              </tbody>
            </table>
          </div>
        </section>

        <section class="card stack">
          <div class="card-head">
            <div><h2>4. Webhooks de resposta</h2><p>Para onde o serviço de Webhook devolve o resultado. O segredo fica no Secrets Manager: aqui só vai a referência (ARN).</p></div>
            @if (p.canEdit) { <button class="btn btn-outline btn-sm" (click)="editHook(null)">+ Webhook</button> }
          </div>
          <div class="table-wrap">
            <table class="t">
              <thead><tr><th>URL</th><th style="width:22%">Eventos</th><th style="width:16%">Autenticação</th><th style="width:14%">Entrega</th><th style="width:9%">Ativo</th><th style="width:10%"></th></tr></thead>
              <tbody>
                @for (h of p.webhooks; track h.id) {
                  <tr>
                    <td class="mono small" style="overflow-wrap:anywhere">{{ h.url }}</td>
                    <td class="small">{{ eventsLabel(h.eventTypes) }}</td>
                    <td class="small">{{ auth[h.authType] }}</td>
                    <td class="small">{{ h.timeoutMs }} ms · {{ h.maxRetries }} tentativas</td>
                    <td><span class="chip" [class]="h.enabled ? 'green' : 'gray'">{{ h.enabled ? 'Sim' : 'Não' }}</span></td>
                    <td>@if (p.canEdit) { <button class="btn-link" (click)="editHook(h)">Editar</button> <button class="btn-icon" (click)="removeHook(h)" aria-label="Remover webhook">✕</button> }</td>
                  </tr>
                } @empty { <tr><td colspan="6" class="empty">Sem webhook: o parceiro só recebe resposta pelo HTTP síncrono.</td></tr> }
              </tbody>
            </table>
          </div>
        </section>

        <section class="card stack">
          <div class="card-head"><div><h2>5. Bureaus contratados</h2>
            <p>@if (p.bureauContract.versionNumber) { Versão v{{ p.bureauContract.versionNumber }} do contrato, publicada em {{ date(p.bureauContract.publishedAt) }}. } Limites de uso e credencial própria por bureau.</p></div></div>
          <div class="table-wrap">
            <table class="t">
              <thead><tr><th>Bureau</th><th>Contrato</th><th>Limite mensal</th><th>Orçamento</th><th>Ao atingir</th><th>Ativo</th></tr></thead>
              <tbody>
                @for (c of p.bureauContract.items; track c.bureauId) {
                  <tr>
                    <td><a [routerLink]="['/bureaus', c.bureauId]">{{ c.bureau }}</a></td>
                    <td class="small">{{ c.contractModeLabel }}@if (c.credentialRef) { <br><span class="mono muted">{{ c.credentialRef }}</span> }</td>
                    <td>{{ c.monthlyCallLimit ? (c.monthlyCallLimit | number) + ' chamadas' : '—' }}</td>
                    <td>{{ c.monthlyBudget ? money(c.monthlyBudget) : '—' }}</td>
                    <td class="small">{{ c.onLimit === 'BLOCK' ? 'Bloqueia' : 'Só alerta' }}</td>
                    <td><span class="chip" [class]="c.enabled ? 'green' : 'gray'">{{ c.enabled ? 'Sim' : 'Não' }}</span></td>
                  </tr>
                } @empty { <tr><td colspan="6" class="empty">Usa os bureaus no contrato da plataforma, sem limites próprios.</td></tr> }
              </tbody>
            </table>
          </div>
        </section>
      </div>

      <aside class="side-col">
        <section class="card tight stack-sm">
          <h2>Resumo</h2>
          <div class="small">Cadastrado em {{ date(p.createdAt) }} por {{ p.createdBy }}</div>
          <div class="small">{{ activeClients() }} Client ID(s) ativo(s) · {{ p.bindings.length }} vínculo(s) · {{ p.webhooks.length }} webhook(s)</div>
        </section>
        <section class="card tight stack-sm">
          <h2>Auditoria</h2>
          <div class="audit">
            @for (a of p.audit; track $index) { <div><b>{{ a.actor }}</b> {{ a.action }}<br><span class="muted">{{ date(a.occurredAt) }}</span></div> }
            @empty { <span class="muted">Nenhuma alteração registrada.</span> }
          </div>
        </section>
      </aside>
    </div>
  </main>
  }

  @if (newClient) {
    <app-modal title="Novo Client ID" (close)="newClient = null">
      <p class="small muted">Em produção, o app client é criado no Cognito e o id vem de lá. Deixe em branco para gerar um id de teste.</p>
      <label class="field">Client ID (opcional)<input [(ngModel)]="newClient.cognitoClientId" class="mono"></label>
      <label class="field">Descrição<input [(ngModel)]="newClient.description" placeholder="Ex.: Integração produção"></label>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="newClient = null">Cancelar</button><button class="btn btn-primary" (click)="addClient()">Criar</button></div>
    </app-modal>
  }

  @if (bind) {
    <app-modal [title]="bind.id ? 'Editar vínculo' : 'Ligar workflow'" (close)="bind = null">
      <div class="grid-fields">
        <label class="field">Produto (vazio = todos)<input [(ngModel)]="bind.product" placeholder="PIX, CONTA_PJ..."></label>
        <label class="field">Canal (vazio = todos)<input [(ngModel)]="bind.channel" placeholder="APP, WEB..."></label>
        <label class="field">Workflow<select [(ngModel)]="bind.workflowId">
          @for (w of workflows; track w.id) { <option [ngValue]="w.id">{{ w.name }}{{ w.kind === 'ROUTER' ? ' (redirecionamento)' : '' }}</option> }</select></label>
        <label class="field">Precedência (menor vence)<input type="number" [(ngModel)]="bind.precedence"></label>
        <label class="field">Execução<select [(ngModel)]="bind.executionMode">
          <option value="ASYNC">Assíncrono (resposta no webhook)</option><option value="SYNC">Síncrono (resposta no HTTP)</option><option value="BOTH">O parceiro escolhe em cada chamada</option></select></label>
        @if (bind.executionMode !== 'ASYNC') {
          <label class="field">Espera máxima (ms)<input type="number" [(ngModel)]="bind.syncTimeoutMs"></label>
          <label class="field">Se passar do tempo<select [(ngModel)]="bind.onSyncTimeout">
            <option value="RETURN_PENDING">Devolve "em análise" e termina no webhook</option><option value="FAIL">Devolve erro</option></select></label>
          <label class="check" style="align-self:end"><input type="checkbox" [(ngModel)]="bind.notifyWebhookOnSync"> Mandar no webhook também</label>
        }
      </div>
      @if (bind.executionMode !== 'ASYNC' && syncOf(bind.workflowId) !== 'FULL') {
        <p class="small msg-warn">{{ syncOf(bind.workflowId) === 'NONE' ? 'Este workflow não roda síncrono.' : 'Este workflow tem caminhos com análise manual: nesses casos o síncrono devolve "em análise".' }}</p>
      }
      <div class="footer-actions"><button class="btn btn-ghost" (click)="bind = null">Cancelar</button><button class="btn btn-primary" (click)="saveBinding()">Salvar</button></div>
    </app-modal>
  }

  @if (hook) {
    <app-modal [title]="hook.id ? 'Editar webhook' : 'Novo webhook'" (close)="hook = null">
      <label class="field">URL<input [(ngModel)]="hook.url" placeholder="https://parceiro.com/retorno" class="mono"></label>
      <div class="field">Eventos
        <div class="events">@for (e of eventKeys; track e) { <label class="check"><input type="checkbox" [checked]="hook.eventTypes.includes(e)" (change)="toggleEvent(e)"> {{ events[e] }}</label> }</div>
      </div>
      <div class="grid-fields">
        <label class="field">Autenticação<select [(ngModel)]="hook.authType">@for (a of authKeys; track a) { <option [value]="a">{{ auth[a] }}</option> }</select></label>
        @if (hook.authType !== 'NONE') { <label class="field">Referência do segredo (ARN)<input [(ngModel)]="hook.secretRef" class="mono" placeholder="arn:aws:secretsmanager:..."></label> }
        <label class="field">Timeout (ms)<input type="number" [(ngModel)]="hook.timeoutMs"></label>
        <label class="field">Tentativas<input type="number" [(ngModel)]="hook.maxRetries"></label>
      </div>
      <label class="check"><input type="checkbox" [(ngModel)]="hook.enabled"> Ativo</label>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="hook = null">Cancelar</button><button class="btn btn-primary" (click)="saveHook()">Salvar</button></div>
    </app-modal>
  }`
})
export class PartnerEditComponent implements OnInit {
  @Input() id!: string;
  private api = inject(ApiService);
  private toast = inject(ToastService);
  p: any; d: any; tiers: any[] = []; workflows: any[] = []; wfSync: Record<number, string> = {};
  newClient: any = null; bind: any = null; hook: any = null;
  events = EVENTS; eventKeys = Object.keys(EVENTS); auth = AUTH; authKeys = Object.keys(AUTH);
  date = fmtDate;

  ngOnInit() {
    this.api.lookups().subscribe(l => { this.tiers = l.priorityTiers; this.workflows = l.workflows; });
    this.api.get<any[]>('/workflows').subscribe(ws => ws.forEach(w => this.wfSync[w.id] = w.syncSupport));
    this.load();
  }
  load() {
    this.api.get(`/partners/${this.id}`).subscribe(r => {
      this.p = r;
      this.d = { code: r.code, name: r.name, document: this.cnpj(r.document), status: r.status, defaultPriorityTierId: r.defaultPriorityTierId };
    });
  }
  statusCls(s: string) { return s === 'ACTIVE' ? 'green' : s === 'SUSPENDED' ? 'orange' : 'gray'; }
  cnpj(d?: string) { return d && d.length === 14 ? `${d.slice(0, 2)}.${d.slice(2, 5)}.${d.slice(5, 8)}/${d.slice(8, 12)}-${d.slice(12)}` : (d ?? ''); }
  modeLabel(m: string) { return m === 'SYNC' ? 'Síncrono' : m === 'BOTH' ? 'Síncrono ou assíncrono' : 'Assíncrono'; }
  eventsLabel(e: string[]) { return e.map(x => EVENTS[x] ?? x).join(', '); }
  money(v: number) { return v.toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' }); }
  activeClients() { return this.p.apiClients.filter((c: any) => c.active).length; }
  syncOf(id: number) { return this.wfSync[id] ?? 'FULL'; }

  saveData() {
    if (this.d.status !== this.p.status && this.d.status !== 'ACTIVE' && !confirm('Suspender ou inativar faz o Receiver recusar as requisições deste parceiro na hora. Continuar?')) return;
    this.api.put(`/partners/${this.id}`, this.d).subscribe(() => { this.toast.ok('Dados salvos.'); this.load(); });
  }
  addClient() {
    this.api.post(`/partners/${this.id}/clients`, this.newClient).subscribe((r: any) => { this.toast.ok(`Client ID ${r.cognitoClientId} criado.`); this.newClient = null; this.load(); });
  }
  revoke(c: any) {
    if (!confirm(`Revogar ${c.cognitoClientId}? As chamadas com essa credencial passam a ser recusadas na hora.`)) return;
    this.api.post(`/partners/${this.id}/clients/${c.id}/revoke`).subscribe(() => { this.toast.ok('Client ID revogado.'); this.load(); });
  }
  editBinding(b: any) {
    this.bind = b ? { ...b } : { product: '', channel: '', workflowId: this.workflows[0]?.id, precedence: 100, executionMode: 'ASYNC', syncTimeoutMs: 5000, onSyncTimeout: 'RETURN_PENDING', notifyWebhookOnSync: false };
    if (!this.bind.syncTimeoutMs) this.bind.syncTimeoutMs = 5000;
  }
  saveBinding() {
    const body = { ...this.bind, syncTimeoutMs: this.bind.executionMode === 'ASYNC' ? null : this.bind.syncTimeoutMs };
    const req = this.bind.id ? this.api.put(`/partners/${this.id}/bindings/${this.bind.id}`, body) : this.api.post(`/partners/${this.id}/bindings`, body);
    req.subscribe(() => { this.toast.ok('Vínculo salvo.'); this.bind = null; this.load(); });
  }
  removeBinding(b: any) {
    if (!confirm(`Remover o vínculo com ${b.workflowName}?`)) return;
    this.api.delete(`/partners/${this.id}/bindings/${b.id}`).subscribe(() => { this.toast.ok('Vínculo removido.'); this.load(); });
  }
  editHook(h: any) {
    this.hook = h ? { ...h, eventTypes: [...h.eventTypes] } : { url: 'https://', eventTypes: ['DECISION'], authType: 'HMAC', secretRef: '', timeoutMs: 5000, maxRetries: 5, enabled: true };
  }
  toggleEvent(e: string) { this.hook.eventTypes = this.hook.eventTypes.includes(e) ? this.hook.eventTypes.filter((x: string) => x !== e) : [...this.hook.eventTypes, e]; }
  saveHook() {
    const body = { ...this.hook, secretRef: this.hook.authType === 'NONE' ? null : this.hook.secretRef };
    const req = this.hook.id ? this.api.put(`/partners/${this.id}/webhooks/${this.hook.id}`, body) : this.api.post(`/partners/${this.id}/webhooks`, body);
    req.subscribe(() => { this.toast.ok('Webhook salvo.'); this.hook = null; this.load(); });
  }
  removeHook(h: any) {
    if (!confirm(`Remover o webhook ${h.url}?`)) return;
    this.api.delete(`/partners/${this.id}/webhooks/${h.id}`).subscribe(() => { this.toast.ok('Webhook removido.'); this.load(); });
  }
}
