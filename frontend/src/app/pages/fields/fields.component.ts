import { Component, inject, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../core/api.service';
import { ToastService } from '../../core/toast.service';
import { ModalComponent } from '../../shared/modal.component';

// Campos que as regras podem ler: os de entrada/contexto são cadastrados aqui;
// os de bureau nascem da publicação do bureau (esquema de saída).
@Component({
  selector: 'app-fields',
  imports: [FormsModule, ModalComponent],
  template: `
  <main class="page">
    <div class="crumbs">FraudSys › Mozart › Campos de entrada</div>
    <div class="head">
      <div class="head-title"><h1>Campos de entrada</h1></div>
      <button class="btn btn-primary" (click)="openNew()">+ Campo</button>
    </div>
    <p class="small muted">Os campos aparecem no construtor de regras. Os de bureau vêm da versão publicada de cada bureau e não são editados aqui.</p>
    <div class="row">
      <label class="field" style="min-width:260px">Buscar<input [(ngModel)]="q" placeholder="Nome ou caminho"></label>
      <label class="field">Origem
        <select [(ngModel)]="source">
          <option value="">Todas</option><option value="INPUT">Entrada</option><option value="CONTEXT">Contexto</option><option value="POLICY_RESULT">Resultado de política</option><option value="BUREAU">Bureau</option>
        </select></label>
    </div>
    <section class="card" style="padding:0">
      <div class="table-wrap">
        <table class="t">
          <thead><tr><th>Nome</th><th>Na regra</th><th style="width:10%">Tipo</th><th style="width:16%">Origem</th><th>Descrição</th></tr></thead>
          <tbody>
            @for (f of filtered(); track f.fieldKey) {
              <tr>
                <td><b>{{ f.name }}</b></td>
                <td class="mono small">{{ ruleRef(f) }}</td>
                <td>{{ f.typeLabel }}</td>
                <td><span class="chip" [class]="f.source === 'BUREAU' ? 'blue' : f.source === 'INPUT' ? 'green' : f.source === 'POLICY_RESULT' ? 'orange' : 'gray'">{{ srcLabel(f) }}</span></td>
                <td class="small muted">{{ f.description }}</td>
              </tr>
            } @empty { <tr><td colspan="5" class="empty">Nenhum campo.</td></tr> }
          </tbody>
        </table>
      </div>
    </section>
  </main>

  @if (nf) {
    <app-modal title="Novo campo" (close)="nf = null">
      <div class="grid-fields">
        <label class="field">Origem<select [(ngModel)]="nf.source"><option value="INPUT">Entrada (vem na requisição)</option><option value="CONTEXT">Contexto (calculado)</option></select></label>
        <label class="field">Tipo<select [(ngModel)]="nf.type">@for (t of types; track t.code) { <option [ngValue]="t.code">{{ t.label }}</option> }</select></label>
        <label class="field">Caminho no JSON<input [(ngModel)]="nf.path" placeholder="Customer.BirthDate" class="mono"></label>
        <label class="field">Nome<input [(ngModel)]="nf.name" placeholder="Data de nascimento"></label>
      </div>
      <label class="field">Descrição<input [(ngModel)]="nf.description"></label>
      <p class="small muted">Na regra: <code>{{ (nf.source === 'INPUT' ? 'input.' : 'context.') + (nf.path || '…') }}</code></p>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="nf = null">Cancelar</button>
        <button class="btn btn-primary" (click)="create()" [disabled]="!nf.path || !nf.name">Cadastrar</button></div>
    </app-modal>
  }`
})
export class FieldsComponent implements OnInit {
  private api = inject(ApiService);
  private toast = inject(ToastService);
  list: any[] = [];
  types: any[] = [];
  q = ''; source = '';
  nf: any = null;

  ngOnInit() {
    this.api.lookups().subscribe(l => this.types = l.fieldTypes);
    this.load();
  }
  load() { this.api.get('/fields', { all: true }).subscribe(l => this.list = l); }
  filtered() {
    const q = this.q.trim().toLowerCase();
    return this.list.filter(f => (!this.source || f.source === this.source) &&
      (!q || f.name.toLowerCase().includes(q) || f.fieldKey.toLowerCase().includes(q) || (f.bureauName ?? '').toLowerCase().includes(q)));
  }
  ruleRef(f: any) { return f.fieldKey.startsWith('bureau.') ? f.fieldKey.substring(7) : f.fieldKey; }
  srcLabel(f: any) { return f.source === 'BUREAU' ? 'Bureau · ' + f.bureauName : f.source === 'INPUT' ? 'Entrada' : f.source === 'POLICY_RESULT' ? 'Resultado de política' : 'Contexto'; }
  openNew() { this.nf = { source: 'INPUT', type: 1, path: '', name: '', description: '' }; }
  create() {
    this.api.post('/fields', { fieldKey: '', name: this.nf.name, type: this.nf.type, path: this.nf.path, description: this.nf.description, source: this.nf.source })
      .subscribe(() => { this.toast.ok('Campo cadastrado.'); this.nf = null; this.load(); });
  }
}
