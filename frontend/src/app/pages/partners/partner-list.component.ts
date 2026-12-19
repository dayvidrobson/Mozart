import { Component, inject, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { ModalComponent } from '../../shared/modal.component';

@Component({
  selector: 'app-partner-list',
  imports: [FormsModule, RouterLink, ModalComponent],
  template: `
  <main class="page">
    <div class="crumbs">FraudSys › Mozart › Parceiros</div>
    <div class="head"><h1>Parceiros</h1>
      @if (canEdit) { <button class="btn btn-primary" (click)="openNew()">Cadastrar</button> }</div>
    @if (!canEdit) { <div class="banner info">Só o Administrador altera parceiros. Você pode consultar.</div> }
    <section class="card">
      <div class="row" style="margin-bottom:12px">
        <label class="field" style="min-width:300px">Pesquisar<input [(ngModel)]="q" placeholder="Nome, código, CNPJ ou Client ID"></label>
        <label class="field">Situação<select [(ngModel)]="status"><option value="">Todas</option><option value="ACTIVE">Ativo</option><option value="SUSPENDED">Suspenso</option><option value="INACTIVE">Inativo</option></select></label>
      </div>
      <div class="table-wrap">
        <table class="t" style="min-width:960px">
          <thead><tr><th style="width:20%">Parceiro</th><th style="width:13%">CNPJ</th><th style="width:20%">Client ID</th><th>Workflows</th><th style="width:9%">Prioridade</th><th style="width:8%">Webhook</th><th style="width:9%">Situação</th></tr></thead>
          <tbody>
            @for (p of filtered(); track p.id) {
              <tr class="clickable" (click)="open(p.id)">
                <td><a [routerLink]="['/parceiros', p.id]" style="font-weight:600">{{ p.name }}</a><br><span class="small muted mono">{{ p.code }}</span></td>
                <td class="small mono">{{ cnpj(p.document) }}</td>
                <td class="small mono">{{ p.clientIds.join(', ') || '—' }}</td>
                <td class="small">{{ p.workflows.join(', ') || '—' }}@if (p.sync) { <span class="chip blue" style="margin-left:4px">síncrono</span> }</td>
                <td>{{ p.priorityTier }}</td>
                <td>{{ p.webhooks ? 'Sim' : '—' }}</td>
                <td><span class="chip" [class]="statusCls(p.status)">{{ p.statusLabel }}</span></td>
              </tr>
            } @empty { <tr><td colspan="7" class="empty">Nenhum parceiro encontrado.</td></tr> }
          </tbody>
        </table>
      </div>
      <div class="pager"><span>{{ filtered().length }} parceiros</span><span>Cada parceiro integra com um ou mais Client IDs do Cognito e é ligado a um workflow.</span></div>
    </section>
  </main>
  @if (form) {
    <app-modal title="Cadastrar parceiro" (close)="form = null">
      <div class="grid-fields">
        <label class="field">Nome<input [(ngModel)]="form.name" placeholder="Parceiro Marketplace"></label>
        <label class="field">Código<input [(ngModel)]="form.code" (ngModelChange)="form.code = $event.toUpperCase()" placeholder="MARKET" class="mono"></label>
        <label class="field">CNPJ<input [(ngModel)]="form.document" placeholder="00.000.000/0000-00"></label>
        <label class="field">Prioridade padrão<select [(ngModel)]="form.defaultPriorityTierId">
          @for (t of tiers; track t.priorityTierId) { <option [ngValue]="t.priorityTierId">{{ t.name }}</option> }</select></label>
      </div>
      <p class="small muted">Depois de cadastrar, crie o Client ID e ligue o parceiro a um workflow.</p>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="form = null">Cancelar</button><button class="btn btn-primary" (click)="create()" [disabled]="!form.name || !form.code">Cadastrar</button></div>
    </app-modal>
  }`
})
export class PartnerListComponent implements OnInit {
  private api = inject(ApiService);
  private router = inject(Router);
  items: any[] = []; canEdit = false; tiers: any[] = [];
  q = ''; status = ''; form: any = null;

  ngOnInit() {
    this.api.get('/partners').subscribe(r => { this.items = r.items; this.canEdit = r.canEdit; });
    this.api.lookups().subscribe(l => this.tiers = l.priorityTiers);
  }
  filtered() {
    const q = this.q.trim().toLowerCase();
    return this.items.filter(p => (!this.status || p.status === this.status) && (!q || [p.name, p.code, p.document ?? '', ...p.clientIds].some((x: string) => x.toLowerCase().includes(q))));
  }
  cnpj(d?: string) { return d && d.length === 14 ? `${d.slice(0, 2)}.${d.slice(2, 5)}.${d.slice(5, 8)}/${d.slice(8, 12)}-${d.slice(12)}` : (d || '—'); }
  statusCls(s: string) { return s === 'ACTIVE' ? 'green' : s === 'SUSPENDED' ? 'orange' : 'gray'; }
  open(id: number) { this.router.navigate(['/parceiros', id]); }
  openNew() { this.form = { name: '', code: '', document: '', status: 'ACTIVE', defaultPriorityTierId: this.tiers.find(t => t.code === 'NORMAL')?.priorityTierId ?? 3 }; }
  create() { this.api.post('/partners', this.form).subscribe((r: any) => this.router.navigate(['/parceiros', r.id])); }
}
