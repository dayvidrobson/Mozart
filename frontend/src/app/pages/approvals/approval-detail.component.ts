import { Component, inject, Input, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiService, fmtDate, statusClass } from '../../core/api.service';
import { ToastService } from '../../core/toast.service';

@Component({
  selector: 'app-approval-detail',
  imports: [FormsModule, RouterLink],
  styles: [`
    .diff td { vertical-align: top; overflow-wrap: anywhere; }
    .diff .before { background: #fdf3f3; white-space: pre-wrap; font-family: var(--mono); font-size: 12px; }
    .diff .after { background: #f1f9f3; white-space: pre-wrap; font-family: var(--mono); font-size: 12px; }
    .tl { display: flex; flex-direction: column; gap: 10px; border-left: 2px solid var(--line); padding-left: 14px; }
    .tl div { font-size: 13px; position: relative; }
    .tl div::before { content: ''; position: absolute; left: -20px; top: 5px; width: 10px; height: 10px; border-radius: 50%; background: var(--blue-dark); }
    .review { border-bottom: 1px solid var(--line); padding: 8px 0; font-size: 14px; }
    .review:last-child { border-bottom: 0; }
    .decisions { display: flex; flex-wrap: wrap; gap: 8px; }
    .decisions label { border: 1px solid var(--btn-line); border-radius: 6px; padding: 8px 12px; cursor: pointer; font-size: 14px; display: flex; gap: 6px; align-items: center; }
    .decisions label.on { border-color: var(--blue-dark); background: var(--blue-bg); }
    textarea.box-input { min-height: 80px; resize: vertical; width: 100%; box-sizing: border-box; }
  `],
  template: `
  @if (c) {
  <main class="page">
    <div class="crumbs"><a routerLink="/aprovacoes">FraudSys › Mozart › Aprovações</a> › Pedido #{{ c.id }}</div>
    <div class="head">
      <div class="head-title">
        <h1>{{ c.title }}</h1>
        <span class="chip lg" [class]="crCls(c.status)">{{ c.statusLabel }}</span>
        @if (c.kind === 'ROLLBACK') { <span class="chip orange lg">Rollback</span> }
      </div>
      @if (c.canCancel) { <button class="btn btn-danger" (click)="cancel()">Cancelar pedido</button> }
    </div>

    <div class="cols">
      <div class="main-col">
        <section class="card stack-sm">
          <div class="row small muted">
            <span>Enviado por <b style="color:var(--text)">{{ c.requestedBy }}</b> em {{ date(c.requestedAt) }}</span>
            <span>· {{ c.approvals }} de {{ c.requiredApprovals }} aprovações @if (c.approverRole) { ({{ c.approverRole }}) }</span>
            @if (c.publishedAt) { <span>· publicado em {{ date(c.publishedAt) }}</span> }
          </div>
          <h3 style="margin-top:6px">Justificativa</h3>
          <p>{{ c.justification || '—' }}</p>
          @if (c.status === 'CHANGES_REQUESTED') {
            <div class="banner info">Ajustes pedidos: o autor edita o rascunho e envia de novo; este pedido reabre.</div>
          }
        </section>

        @for (i of c.items; track $index) {
          <section class="card stack">
            <div class="card-head">
              <div>
                <h2>{{ i.entityTypeLabel }}: <a [routerLink]="link(i)">{{ i.entityName }}</a></h2>
                <p>@if (i.baseVersionNumber) { v{{ i.baseVersionNumber }} → } v{{ i.versionNumber }}
                  @if (i.versionStatus) { · <span class="chip" [class]="cls(i.versionStatus)">{{ statusLabel(i.versionStatus) }}</span> }
                  @if (i.changeNote) { · {{ i.changeNote }} }</p>
              </div>
            </div>
            <div class="table-wrap">
              <table class="t diff">
                <thead><tr><th style="width:22%">Item</th><th style="width:10%">Mudança</th><th>Antes</th><th>Depois</th></tr></thead>
                <tbody>
                  @for (d of i.diff; track $index) {
                    <tr>
                      <td><b>{{ d.label }}</b></td>
                      <td><span class="chip" [class]="changeCls(d.change)">{{ d.change }}</span></td>
                      <td [class.before]="d.before">{{ d.before ?? '—' }}</td>
                      <td [class.after]="d.after">{{ d.after ?? '—' }}</td>
                    </tr>
                  } @empty { <tr><td colspan="4" class="empty">Sem diferenças em relação à versão publicada.</td></tr> }
                </tbody>
              </table>
            </div>
          </section>
        }

        @if (c.testReport?.total) {
          <section class="card stack">
            <div class="card-head"><div><h2>Testes da política</h2><p>Rodados automaticamente ao enviar.</p></div>
              <span class="chip lg" [class]="c.testReport.failed ? 'red' : 'green'">{{ c.testReport.passed }} de {{ c.testReport.total }} passaram</span></div>
            <table class="t">
              <thead><tr><th>Teste</th><th>Esperado</th><th>Obtido</th><th>Decidido por</th><th></th></tr></thead>
              <tbody>
                @for (t of c.testReport.cases; track $index) {
                  <tr><td>{{ t.name }}</td><td>{{ t.expected }}</td><td>{{ t.actual }}</td><td class="small muted">{{ t.decidedBy ?? 'resultado padrão' }}</td>
                    <td><span class="chip" [class]="t.ok ? 'green' : 'red'">{{ t.ok ? 'ok' : 'falhou' }}</span></td></tr>
                }
              </tbody>
            </table>
          </section>
        }

        <section class="card stack-sm">
          <h2>Impacto ao publicar</h2>
          @for (m of c.impact; track $index) {
            <div class="small"><a [routerLink]="['/workflows', m.workflowId]" style="font-weight:600">{{ m.workflowName }}</a>
              <span class="muted"> · {{ m.mode }} · </span><span [class.msg-warn]="m.effect.includes('não')">{{ m.effect }}</span></div>
          } @empty { <span class="small muted">Nenhum workflow publicado é afetado.</span> }
        </section>
      </div>

      <aside class="side-col">
        <section class="card tight stack">
          <h2>Sua decisão</h2>
          @if (c.canReview) {
            <div class="decisions" role="radiogroup">
              <label [class.on]="decision === 'APPROVE'"><input type="radio" name="dec" value="APPROVE" [(ngModel)]="decision"> Aprovar</label>
              <label [class.on]="decision === 'REQUEST_CHANGES'"><input type="radio" name="dec" value="REQUEST_CHANGES" [(ngModel)]="decision"> Pedir ajustes</label>
              <label [class.on]="decision === 'REJECT'"><input type="radio" name="dec" value="REJECT" [(ngModel)]="decision"> Rejeitar</label>
            </div>
            <label class="field">Comentário @if (decision !== 'APPROVE') { (obrigatório) }
              <textarea class="box-input" [(ngModel)]="comment" placeholder="O que você conferiu ou o que precisa mudar"></textarea></label>
            <button class="btn btn-primary" (click)="review()" [disabled]="sending || (decision !== 'APPROVE' && !comment.trim())">Registrar decisão</button>
          } @else {
            <p class="small muted">{{ c.cannotReviewReason }}</p>
          }
        </section>

        <section class="card tight stack-sm">
          <h2>Revisões</h2>
          @for (r of c.reviews; track $index) {
            <div class="review">
              <b>{{ r.reviewer }}</b> <span class="chip" [class]="decCls(r.decision)">{{ decLabel(r.decision) }}</span>
              <div class="small muted">{{ date(r.decidedAt) }}</div>
              @if (r.comment) { <div class="small">{{ r.comment }}</div> }
            </div>
          } @empty { <span class="small muted">Ninguém revisou ainda.</span> }
        </section>

        <section class="card tight stack-sm">
          <h2>Linha do tempo</h2>
          <div class="tl">
            @for (t of c.timeline; track $index) { <div><b>{{ t.actor }}</b> {{ t.action }}<br><span class="muted">{{ date(t.occurredAt) }}</span></div> }
          </div>
        </section>
      </aside>
    </div>
  </main>
  }`
})
export class ApprovalDetailComponent implements OnInit {
  @Input() id!: string;
  private api = inject(ApiService);
  private toast = inject(ToastService);
  c: any;
  decision = 'APPROVE';
  comment = '';
  sending = false;
  date = fmtDate; cls = statusClass;

  ngOnInit() { this.load(); }
  load() { this.api.get(`/change-requests/${this.id}`).subscribe(r => this.c = r); }

  link(i: any) {
    return i.entityType === 'POLICY' ? ['/politicas', i.entityId] : i.entityType === 'WORKFLOW' ? ['/workflows', i.entityId] : ['/bureaus', i.entityId];
  }
  statusLabel(s: string) {
    return ({ DRAFT: 'Rascunho', PENDING_APPROVAL: 'Em aprovação', APPROVED: 'Aprovada', PUBLISHED: 'Publicada', REJECTED: 'Rejeitada', RETIRED: 'Aposentada' } as any)[s] ?? s;
  }
  crCls(s: string) { return s === 'PUBLISHED' || s === 'APPROVED' ? 'green' : s === 'OPEN' ? 'orange' : s === 'CHANGES_REQUESTED' ? 'blue' : s === 'REJECTED' ? 'red' : 'gray'; }
  changeCls(c: string) { return c === 'nova' ? 'green' : c === 'removida' ? 'red' : 'blue'; }
  decLabel(d: string) { return d === 'APPROVE' ? 'aprovou' : d === 'REJECT' ? 'rejeitou' : 'pediu ajustes'; }
  decCls(d: string) { return d === 'APPROVE' ? 'green' : d === 'REJECT' ? 'red' : 'blue'; }

  review() {
    this.sending = true;
    this.api.post(`/change-requests/${this.id}/review`, { decision: this.decision, comment: this.comment || null }).subscribe({
      next: (r: any) => {
        this.sending = false; this.comment = '';
        this.toast.ok(r.status === 'PUBLISHED' ? 'Aprovado e publicado.' : r.status === 'OPEN' ? 'Aprovação registrada. Falta outra aprovação.' :
          r.status === 'CHANGES_REQUESTED' ? 'Ajustes pedidos ao autor.' : 'Pedido rejeitado.');
        this.api.lookups(true).subscribe();
        this.load();
      },
      error: () => this.sending = false,
    });
  }

  cancel() {
    if (!confirm('Cancelar este pedido? A versão volta a ser rascunho.')) return;
    this.api.post(`/change-requests/${this.id}/cancel`).subscribe(() => { this.toast.ok('Pedido cancelado.'); this.load(); });
  }
}
