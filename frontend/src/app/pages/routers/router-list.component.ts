import { Component, inject, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { ModalComponent } from '../../shared/modal.component';

// Redirecionamento de Workflows: "workflow de workflows". Cada um escolhe, por regra,
// para qual jornada (workflow) a requisição vai. Versionado e aprovado como os workflows.
@Component({
  selector: 'app-router-list',
  imports: [FormsModule, RouterLink, ModalComponent],
  styles: [`
    .routes { display: flex; flex-direction: column; gap: 3px; font-size: 13px; }
    .routes .n { display: inline-block; width: 18px; color: var(--muted); font-family: var(--mono); font-size: 12px; }
  `],
  template: `
  <main class="page">
    <div class="crumbs">FraudSys › Mozart › Redirecionamento de Workflows</div>
    <div class="head"><h1>Redirecionamento de Workflows</h1><button class="btn btn-primary" (click)="creating = true">Cadastrar</button></div>
    <div class="banner info">Um redirecionamento é um <b>workflow de workflows</b>: recebe a requisição do parceiro e, pela primeira rota verdadeira, manda para a jornada certa.
      Cada jornada roda com as políticas e a condição de parada dela.</div>
    <section class="card">
      <div class="row" style="margin-bottom:12px">
        <label class="field" style="min-width:300px">Pesquisar<input [(ngModel)]="q" (ngModelChange)="load()" placeholder="Nome, descrição ou Client ID"></label>
      </div>
      <div class="table-wrap">
        <table class="t" style="min-width:900px">
          <thead><tr><th style="width:18%">Redirecionamento</th><th>Rotas (em ordem)</th><th style="width:16%">Client ID</th><th style="width:8%">Status</th><th style="width:14%">Versão</th><th style="width:6%">Editar</th></tr></thead>
          <tbody>
            @for (w of items; track w.id) {
              <tr>
                <td><a [routerLink]="['/redirecionamentos', w.id]" style="font-weight:600">{{ w.name }}</a><br><span class="small muted">{{ w.description }}</span></td>
                <td>
                  <div class="routes">
                    @for (r of w.routes?.rules ?? []; track $index) { <div><span class="n">{{ $index + 1 }}</span>{{ r.name }} → <b>{{ r.workflow }}</b></div> }
                    <div class="muted"><span class="n">∗</span>senão → <b>{{ w.routes?.default ?? '—' }}</b></div>
                  </div>
                </td>
                <td class="mono small">{{ w.clientIds.join(', ') || '—' }}</td>
                <td><span class="chip" [class]="w.enabled ? 'green' : 'gray'">{{ w.enabled ? 'Active' : 'Inactive' }}</span></td>
                <td><div class="row" style="gap:4px">
                  @if (w.currentVersionNumber) { <span class="chip green">v{{ w.currentVersionNumber }}</span> } @else { <span class="chip gray">nunca publicado</span> }
                  @if (w.inFlightVersionNumber) { <span class="chip" [class]="w.inFlightStatusLabel === 'Rascunho' ? 'gray' : 'orange'">v{{ w.inFlightVersionNumber }} {{ w.inFlightStatusLabel }}</span> }
                </div></td>
                <td><a [routerLink]="['/redirecionamentos', w.id]" aria-label="Editar">✎</a></td>
              </tr>
            } @empty { <tr><td colspan="6" class="empty">Nenhum redirecionamento cadastrado.</td></tr> }
          </tbody>
        </table>
      </div>
      <div class="pager"><span>{{ items.length }} itens</span><span>O parceiro é vinculado ao redirecionamento na tela de Parceiros, como a um workflow.</span></div>
    </section>
  </main>
  @if (creating) {
    <app-modal title="Cadastrar redirecionamento" (close)="creating = false">
      <label class="field">Nome<input [(ngModel)]="form.name" placeholder="Ex.: Roteador Varejo"></label>
      <label class="field">Descrição<input [(ngModel)]="form.description"></label>
      <p class="small muted">Nasce sem rotas. Cadastre as rotas e o workflow padrão no editor.</p>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="creating = false">Cancelar</button><button class="btn btn-primary" (click)="create()" [disabled]="!form.name">Cadastrar</button></div>
    </app-modal>
  }`
})
export class RouterListComponent implements OnInit {
  private api = inject(ApiService);
  private router = inject(Router);
  items: any[] = []; q = ''; creating = false; form: any = { name: '', description: '' };
  ngOnInit() { this.load(); }
  load() { this.api.get<any[]>('/workflows', { q: this.q, kind: 'ROUTER' }).subscribe(r => this.items = r); }
  create() {
    this.api.post('/workflows', { ...this.form, kind: 'ROUTER' }).subscribe((r: any) => { this.api.lookups(true); this.router.navigate(['/redirecionamentos', r.id]); });
  }
}
