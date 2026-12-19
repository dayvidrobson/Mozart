import { Component, inject, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { ModalComponent } from '../../shared/modal.component';
import { PolicyStore } from './policy.store';

@Component({
  selector: 'app-policy-list',
  imports: [FormsModule, RouterLink, ModalComponent],
  template: `
  <main class="page">
    <div class="crumbs">FraudSys › Mozart › Políticas de regras</div>
    <div class="head"><h1>Políticas de regras</h1><button class="btn btn-primary" (click)="creating = true">Cadastrar</button></div>
    <section class="card">
      <div class="row" style="margin-bottom:12px; gap:24px">
        <label class="field" style="min-width:260px">Pesquisar<input [(ngModel)]="q" (ngModelChange)="load()" placeholder="Nome ou descrição"></label>
        <label class="field" style="min-width:200px">Bureaus<select [(ngModel)]="bureauId" (ngModelChange)="load()">
          <option [ngValue]="null">Todos</option>@for (b of lookups?.bureaus; track b.id) { <option [ngValue]="b.id">{{ b.name }}</option> }</select></label>
        <label class="field" style="min-width:200px">Situação<select [(ngModel)]="situation" (ngModelChange)="load()">
          <option value="">Todas</option><option value="published">Publicadas</option><option value="draft">Com rascunho</option><option value="pending">Em aprovação</option></select></label>
      </div>
      <div class="table-wrap">
        <table class="t" style="min-width:900px">
          <thead><tr><th style="width:20%">Políticas</th><th>Descritivo</th><th style="width:7%">Regras</th><th style="width:14%">Bureaus</th><th style="width:18%">Versão</th><th style="width:10%">Usada em</th><th style="width:6%">Editar</th></tr></thead>
          <tbody>
            @for (p of items; track p.id) {
              <tr>
                <td><a [routerLink]="['/politicas', p.id]" style="font-weight:600">{{ p.name }}</a></td>
                <td class="muted">{{ p.description }}</td>
                <td>{{ p.rulesCount }}</td>
                <td>{{ p.bureaus.join(', ') || '—' }}</td>
                <td><div class="row" style="gap:4px">
                  @if (p.currentVersionNumber) { <span class="chip green">v{{ p.currentVersionNumber }}</span> } @else { <span class="chip gray">nunca publicada</span> }
                  @if (p.inFlightVersionNumber && p.inFlightVersionNumber !== p.currentVersionNumber) {
                    <span class="chip" [class]="p.inFlightStatus === 'DRAFT' ? 'gray' : 'orange'">v{{ p.inFlightVersionNumber }} {{ p.inFlightStatusLabel }}</span> }
                </div></td>
                <td>{{ p.usedInCount === 1 ? '1 workflow' : p.usedInCount + ' workflows' }}</td>
                <td><a [routerLink]="['/politicas', p.id]" aria-label="Editar">✎</a></td>
              </tr>
            } @empty { <tr><td colspan="7" class="empty">Nenhuma política encontrada.</td></tr> }
          </tbody>
        </table>
      </div>
      <div class="pager"><span>{{ items.length }} itens</span><span>"Usada em": workflows publicados que rodam a política. Publicar uma versão vale para todos os que seguem a versão publicada.</span></div>
    </section>
  </main>
  @if (creating) {
    <app-modal title="Cadastrar política" (close)="creating = false">
      <label class="field">Nome da política<input [(ngModel)]="form.name" placeholder="Ex.: RendaPolicy"></label>
      <label class="field">Descrição<input [(ngModel)]="form.description"></label>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="creating = false">Cancelar</button><button class="btn btn-primary" (click)="create()" [disabled]="!form.name">Cadastrar</button></div>
    </app-modal>
  }`
})
export class PolicyListComponent implements OnInit {
  private api = inject(ApiService);
  private router = inject(Router);
  private store = inject(PolicyStore);
  items: any[] = []; lookups: any;
  q = ''; bureauId: number | null = null; situation = '';
  creating = false; form: any = { name: '', description: '' };

  ngOnInit() { this.store.reset(); this.api.lookups().subscribe(l => this.lookups = l); this.load(); }
  load() { this.api.get<any[]>('/policies', { q: this.q, bureauId: this.bureauId, situation: this.situation }).subscribe(r => this.items = r); }
  create() { this.api.post('/policies', this.form).subscribe((r: any) => { this.api.lookups(true); this.router.navigate(['/politicas', r.id]); }); }
}
