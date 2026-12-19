import { Component, inject, OnInit } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { ApiService, fmtDate } from '../../core/api.service';
import { SessionService } from '../../core/session.service';

@Component({
  selector: 'app-approval-list',
  imports: [RouterLink],
  template: `
  <main class="page">
    <div class="crumbs">FraudSys › Mozart › Aprovações</div>
    <div class="head">
      <div class="head-title"><h1>Aprovações</h1></div>
      <div class="toggle" role="tablist">
        <button [class.on]="filter === 'open'" (click)="load('open')">Abertos</button>
        <button [class.on]="filter === 'closed'" (click)="load('closed')">Encerrados</button>
        <button [class.on]="filter === 'all'" (click)="load('all')">Todos</button>
      </div>
    </div>
    <p class="small muted">Toda mudança em política, workflow ou bureau passa por aqui. Quem envia não aprova. Política precisa de 2 aprovações; workflow e bureau, de 1. Rollback de bureau é imediato.</p>
    <section class="card" style="padding:0">
      <div class="table-wrap">
        <table class="t">
          <thead><tr><th style="width:6%">Pedido</th><th>O quê</th><th style="width:10%">Tipo</th><th style="width:10%">Natureza</th><th style="width:14%">Solicitante</th><th style="width:12%">Enviado</th><th style="width:10%">Aprovações</th><th style="width:16%">Situação</th></tr></thead>
          <tbody>
            @for (c of list; track c.id) {
              <tr class="clickable" (click)="open(c.id)">
                <td class="mono">#{{ c.id }}</td>
                <td><a [routerLink]="['/aprovacoes', c.id]" style="font-weight:600">{{ c.entityName }} @if (c.versionNumber) { v{{ c.versionNumber }} }</a><br><span class="small muted">{{ c.title }}</span></td>
                <td>{{ c.entityTypeLabel }}</td>
                <td>@if (c.kind === 'ROLLBACK') { <span class="chip orange">Rollback</span> } @else { <span class="chip gray">Mudança</span> }</td>
                <td>{{ c.requestedBy }}@if (c.requestedById === me()) { <span class="small muted"> (você)</span> }</td>
                <td class="small">{{ date(c.requestedAt) }}</td>
                <td>{{ c.approvals }} de {{ c.requiredApprovals }}</td>
                <td>
                  <span class="chip" [class]="statusCls(c.status)">{{ c.statusLabel }}</span>
                  @if (c.canReview) { <br><span class="small" style="color:var(--blue-dark); font-weight:600">sua revisão</span> }
                </td>
              </tr>
            } @empty { <tr><td colspan="8" class="empty">Nenhum pedido {{ filter === 'open' ? 'aberto' : '' }}.</td></tr> }
          </tbody>
        </table>
      </div>
    </section>
  </main>`
})
export class ApprovalListComponent implements OnInit {
  private api = inject(ApiService);
  private router = inject(Router);
  private session = inject(SessionService);
  list: any[] = [];
  filter = 'open';
  date = fmtDate;

  ngOnInit() { this.load('open'); }
  me() { return this.session.userId(); }
  load(f: string) { this.filter = f; this.api.get('/change-requests', { status: f }).subscribe(l => this.list = l); }
  open(id: number) { this.router.navigate(['/aprovacoes', id]); }
  statusCls(s: string) {
    return s === 'PUBLISHED' || s === 'APPROVED' ? 'green' : s === 'OPEN' ? 'orange' : s === 'CHANGES_REQUESTED' ? 'blue' : s === 'REJECTED' ? 'red' : 'gray';
  }
}
