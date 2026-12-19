import { Component, inject, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { ModalComponent } from '../../shared/modal.component';

@Component({
  selector: 'app-workflow-list',
  imports: [FormsModule, RouterLink, ModalComponent],
  template: `
  <main class="page">
    <div class="crumbs">FraudSys › Mozart › Workflow</div>
    <div class="head"><h1>Workflow</h1><button class="btn btn-primary" (click)="creating = true">Cadastrar</button></div>
    <section class="card">
      <div class="row" style="margin-bottom:12px">
        <label class="field" style="min-width:300px">Pesquisar<input [(ngModel)]="q" (ngModelChange)="load()" placeholder="Nome, descrição ou Client ID"></label>
        <span class="small muted" style="align-self:end">Jornadas. Para escolher a jornada por produto/valor, use <a routerLink="/redirecionamentos">Redirecionamento de Workflows</a>.</span>
      </div>
      <div class="table-wrap">
        <table class="t" style="min-width:900px">
          <thead><tr><th style="width:20%">Workflow</th><th>Descritivo</th><th style="width:18%">Client ID</th><th style="width:8%">Status</th><th style="width:16%">Versão</th><th style="width:10%">Síncrono</th><th style="width:6%">Editar</th></tr></thead>
          <tbody>
            @for (w of items; track w.id) {
              <tr>
                <td><a [routerLink]="['/workflows', w.id]" style="font-weight:600">{{ w.name }}</a></td>
                <td class="muted">{{ w.description }}</td>
                <td class="mono small">{{ w.clientIds.join(', ') || '—' }}</td>
                <td><span class="chip" [class]="w.enabled ? 'green' : 'gray'">{{ w.enabled ? 'Active' : 'Inactive' }}</span></td>
                <td><div class="row" style="gap:4px">
                  @if (w.currentVersionNumber) { <span class="chip green">v{{ w.currentVersionNumber }}</span> } @else { <span class="chip gray">nunca publicado</span> }
                  @if (w.inFlightVersionNumber) { <span class="chip" [class]="w.inFlightStatusLabel === 'Rascunho' ? 'gray' : 'orange'">v{{ w.inFlightVersionNumber }} {{ w.inFlightStatusLabel }}</span> }
                </div></td>
                <td>{{ sync(w.syncSupport) }}</td>
                <td><a [routerLink]="['/workflows', w.id]" aria-label="Editar">✎</a></td>
              </tr>
            } @empty { <tr><td colspan="7" class="empty">Nenhum workflow encontrado.</td></tr> }
          </tbody>
        </table>
      </div>
      <div class="pager"><span>{{ items.length }} itens</span><span>Síncrono: até onde o fluxo responde na mesma conexão HTTP.</span></div>
    </section>
  </main>
  @if (creating) {
    <app-modal title="Cadastrar workflow" (close)="creating = false">
      <label class="field">Nome do workflow<input [(ngModel)]="form.name"></label>
      <label class="field">Descrição<input [(ngModel)]="form.description"></label>
      <p class="small muted">Nasce com "Validação de entrada → Aprovado". Monte o resto no editor visual.</p>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="creating = false">Cancelar</button><button class="btn btn-primary" (click)="create()" [disabled]="!form.name">Cadastrar</button></div>
    </app-modal>
  }`
})
export class WorkflowListComponent implements OnInit {
  private api = inject(ApiService);
  private router = inject(Router);
  items: any[] = []; q = ''; creating = false; form: any = { name: '', description: '' };
  ngOnInit() { this.load(); }
  load() { this.api.get<any[]>('/workflows', { q: this.q, kind: 'FLOW' }).subscribe(r => this.items = r); }
  sync(s: string) { return s === 'FULL' ? 'Completo' : s === 'PARTIAL' ? 'Parcial' : s === 'NONE' ? 'Não' : '—'; }
  create() { this.api.post('/workflows', this.form).subscribe((r: any) => { this.api.lookups(true); this.router.navigate(['/workflows', r.id]); }); }
}
