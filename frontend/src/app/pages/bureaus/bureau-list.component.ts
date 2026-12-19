import { Component, inject, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { ModalComponent } from '../../shared/modal.component';

@Component({
  selector: 'app-bureau-list',
  imports: [FormsModule, RouterLink, ModalComponent],
  template: `
  <main class="page">
    <div class="crumbs">FraudSys › Mozart › Bureau</div>
    <div class="head"><h1>Bureau</h1><button class="btn btn-primary" (click)="creating = true">Cadastrar</button></div>
    <section class="card">
      <div class="row" style="margin-bottom:12px">
        <label class="field" style="min-width:280px">Pesquisar validador
          <input [(ngModel)]="q" (ngModelChange)="load()" placeholder="Nome do bureau"></label>
      </div>
      <div class="table-wrap">
        <table class="t">
          <thead><tr><th style="width:22%">Validadores</th><th style="width:10%">Status</th><th style="width:14%">Categoria</th><th>Descrição</th><th style="width:14%">Versão</th><th style="width:10%">Políticas</th><th style="width:8%">Editar</th></tr></thead>
          <tbody>
            @for (b of items; track b.id) {
              <tr>
                <td><a [routerLink]="['/bureaus', b.id]" style="font-weight:600">{{ b.name }}</a>
                  @if (!b.enabled) { <span class="chip red" style="margin-left:6px">desligado</span> }</td>
                <td><span class="chip" [class]="b.status === 'Ativo' ? 'green' : b.status === 'Em teste' ? 'orange' : 'gray'">{{ b.status }}</span></td>
                <td>{{ b.category }}</td>
                <td class="muted">{{ b.description }}</td>
                <td><div class="row" style="gap:4px">
                  @if (b.currentVersionNumber) { <span class="chip green">v{{ b.currentVersionNumber }}</span> }
                  @if (b.inFlightVersionNumber) { <span class="chip" [class]="b.inFlightStatusLabel === 'Rascunho' ? 'gray' : 'orange'">v{{ b.inFlightVersionNumber }} {{ b.inFlightStatusLabel }}</span> }
                </div></td>
                <td>{{ b.policiesCount }}</td>
                <td><a [routerLink]="['/bureaus', b.id]" aria-label="Editar">✎</a></td>
              </tr>
            } @empty { <tr><td colspan="7" class="empty">Nenhum bureau encontrado.</td></tr> }
          </tbody>
        </table>
      </div>
      <div class="pager"><span>{{ items.length }} itens</span><span>Status do bureau: Ativo, Em teste ou Inativo. "Desligado" é a chave de emergência.</span></div>
    </section>
  </main>
  @if (creating) {
    <app-modal title="Cadastrar bureau" (close)="creating = false">
      <div class="grid-fields">
        <label class="field">Nome<input [(ngModel)]="form.name"></label>
        <label class="field">Categoria do validador
          <select [(ngModel)]="form.categoryId">@for (c of lookups?.categories; track c.id) { <option [ngValue]="c.id">{{ c.name }}</option> }</select></label>
      </div>
      <label class="field">Descrição<input [(ngModel)]="form.description"></label>
      <p class="muted small">O bureau nasce em "Em teste" com um rascunho v1. Cadastre os campos da resposta e a integração e envie para aprovação.</p>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="creating = false">Cancelar</button><button class="btn btn-primary" (click)="create()" [disabled]="!form.name">Cadastrar</button></div>
    </app-modal>
  }
  `
})
export class BureauListComponent implements OnInit {
  private api = inject(ApiService);
  private router = inject(Router);
  items: any[] = [];
  q = '';
  creating = false;
  lookups: any;
  form: any = { name: '', categoryId: null, description: '' };

  ngOnInit() { this.load(); this.api.lookups().subscribe(l => this.lookups = l); }
  load() { this.api.get<any[]>('/bureaus', { q: this.q }).subscribe(r => this.items = r); }
  create() {
    this.api.post('/bureaus', { ...this.form, status: 'Em teste' }).subscribe((r: any) => { this.api.lookups(true); this.router.navigate(['/bureaus', r.id]); });
  }
}
