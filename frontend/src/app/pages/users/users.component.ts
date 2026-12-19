import { Component, inject, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService, fmtDate } from '../../core/api.service';
import { ToastService } from '../../core/toast.service';
import { ModalComponent } from '../../shared/modal.component';

// Usuários e papéis. O login é do Cognito; aqui fica quem pode fazer o quê.
@Component({
  selector: 'app-users',
  imports: [FormsModule, ModalComponent],
  styles: [`
    .roles-pick { display: flex; flex-direction: column; gap: 10px; }
    .roles-pick label { border: 1px solid var(--line); border-radius: 8px; padding: 10px 12px; display: flex; gap: 10px; align-items: flex-start; cursor: pointer; }
    .roles-pick label.on { border-color: var(--blue-dark); background: var(--blue-bg); }
    .roles-pick input { margin-top: 3px; width: 18px !important; height: 18px; flex: 0 0 auto; padding: 0; border: 0; accent-color: var(--blue); }
    .roles-pick label > span { flex: 1; text-align: left; font-size: 14px; color: var(--text); }
    .audit { display: flex; flex-direction: column; gap: 8px; font-size: 13px; max-height: 260px; overflow: auto; }
  `],
  template: `
  <main class="page">
    <div class="crumbs">FraudSys › Mozart › Usuários</div>
    <div class="head"><h1>Usuários</h1>
      @if (canEdit) { <button class="btn btn-primary" (click)="edit(null)">Convidar usuário</button> }</div>
    @if (!canEdit) { <div class="banner info">Só o Administrador gerencia usuários. Você pode consultar.</div> }

    <div class="cols">
      <div class="main-col">
        <section class="card">
          <div class="row" style="margin-bottom:12px">
            <label class="field" style="min-width:280px">Pesquisar<input [(ngModel)]="q" placeholder="Nome ou e-mail"></label>
            <label class="field">Papel<select [(ngModel)]="role"><option [ngValue]="null">Todos</option>@for (r of roles; track r.roleId) { <option [ngValue]="r.roleId">{{ r.name }}</option> }</select></label>
            <label class="field">Situação<select [(ngModel)]="status"><option value="">Todas</option><option value="ACTIVE">Ativo</option><option value="INVITED">Convidado</option><option value="DISABLED">Desativado</option></select></label>
          </div>
          <div class="table-wrap">
            <table class="t" style="min-width:760px">
              <thead><tr><th>Nome</th><th style="width:26%">E-mail</th><th style="width:22%">Papéis</th><th style="width:12%">Situação</th><th style="width:16%">Última atividade</th><th style="width:8%"></th></tr></thead>
              <tbody>
                @for (u of filtered(); track u.id) {
                  <tr>
                    <td><b>{{ u.name }}</b>@if (u.id === meId) { <span class="small muted"> (você)</span> }</td>
                    <td class="small">{{ u.email }}</td>
                    <td><div class="row" style="gap:4px">@for (r of u.roles; track r) { <span class="chip blue">{{ r }}</span> } @empty { <span class="small muted">Nenhum</span> }</div></td>
                    <td><span class="chip" [class]="statusCls(u.status)">{{ u.statusLabel }}</span></td>
                    <td class="small muted">{{ u.lastActivity ? date(u.lastActivity) : '—' }}</td>
                    <td>@if (canEdit) { <button class="btn-link" (click)="edit(u)">Editar</button> } @else { <button class="btn-link" (click)="edit(u)">Ver</button> }</td>
                  </tr>
                } @empty { <tr><td colspan="6" class="empty">Nenhum usuário encontrado.</td></tr> }
              </tbody>
            </table>
          </div>
          <div class="pager"><span>{{ filtered().length }} usuários</span><span>Desativado perde o acesso na hora. Convidado ainda não entrou pela primeira vez.</span></div>
        </section>
      </div>

      <aside class="side-col">
        <section class="card tight stack">
          <h2>Papéis</h2>
          @for (r of roles; track r.roleId) {
            <div class="stack-sm" style="gap:2px">
              <div><b>{{ r.name }}</b> <span class="small muted">· {{ r.members }} pessoa(s)</span></div>
              <span class="small muted">{{ r.description || roleHelp(r.code) }}</span>
              @for (a of r.approves; track a.entity) {
                <span class="small">Aprova {{ a.entity.toLowerCase() }}: {{ a.minApprovals }} aprovação(ões) · rollback {{ a.rollbackMinApprovals ? a.rollbackMinApprovals + ' aprovação' : 'imediato' }}</span>
              }
            </div>
          }
          <p class="small muted">Regras fixas: quem envia um pedido não aprova o próprio pedido; ninguém altera os próprios papéis; sempre sobra um administrador ativo.</p>
        </section>
      </aside>
    </div>
  </main>

  @if (form) {
    <app-modal [title]="form.id ? form.name : 'Convidar usuário'" [wide]="!!form.id" (close)="form = null">
      <div class="cols" style="gap:20px">
        <div class="stack" style="flex:1 1 320px; min-width:0">
          <div class="grid-fields">
            <label class="field">Nome<input [(ngModel)]="form.name" [disabled]="!canEdit"></label>
            <label class="field">E-mail<input [(ngModel)]="form.email" [disabled]="!canEdit" placeholder="nome@empresa.com"></label>
          </div>
          @if (form.id) {
            <label class="field" style="max-width:240px">Situação<select [(ngModel)]="form.status" [disabled]="!canEdit || form.id === meId">
              <option value="ACTIVE">Ativo</option><option value="INVITED">Convidado</option><option value="DISABLED">Desativado</option></select></label>
          } @else { <p class="small muted">O convite vai por e-mail pelo Cognito. No primeiro acesso, a pessoa passa a Ativo.</p> }
          <div class="field">Papéis
            <div class="roles-pick">
              @for (r of roles; track r.roleId) {
                <label [class.on]="form.roleIds.includes(r.roleId)">
                  <input type="checkbox" [checked]="form.roleIds.includes(r.roleId)" (change)="toggleRole(r.roleId)" [disabled]="!canEdit || form.id === meId">
                  <span><b>{{ r.name }}</b><br><span class="small muted">{{ r.description || roleHelp(r.code) }}</span></span>
                </label>
              }
            </div>
            @if (form.id === meId) { <span class="small msg-warn">Você não pode alterar os próprios papéis nem se desativar.</span> }
          </div>
        </div>
        @if (form.id) {
          <div class="stack-sm" style="flex:1 1 260px; min-width:0">
            <h3>Atividade</h3>
            <div class="audit">
              @for (a of audit; track $index) { <div><b>{{ a.actor }}</b> {{ a.action }} <span class="muted">· {{ a.entityLabel }} #{{ a.entityId }}</span><br><span class="muted">{{ date(a.occurredAt) }}</span></div> }
              @empty { <span class="muted small">Nada registrado.</span> }
            </div>
          </div>
        }
      </div>
      <div class="footer-actions">
        <button class="btn btn-ghost" (click)="form = null">{{ canEdit ? 'Cancelar' : 'Fechar' }}</button>
        @if (canEdit) { <button class="btn btn-primary" (click)="save()" [disabled]="!form.name || !form.email">{{ form.id ? 'Salvar' : 'Convidar' }}</button> }
      </div>
    </app-modal>
  }`
})
export class UsersComponent implements OnInit {
  private api = inject(ApiService);
  private toast = inject(ToastService);
  users: any[] = []; roles: any[] = []; canEdit = false; meId = 0;
  q = ''; role: number | null = null; status = '';
  form: any = null; audit: any[] = [];
  date = fmtDate;

  ngOnInit() { this.load(); }
  load() { this.api.get('/admin/users').subscribe(r => { this.users = r.users; this.roles = r.roles; this.canEdit = r.canEdit; this.meId = r.meId; }); }
  filtered() {
    const q = this.q.trim().toLowerCase();
    return this.users.filter(u => (!this.status || u.status === this.status) && (this.role == null || u.roleIds.includes(this.role)) &&
      (!q || u.name.toLowerCase().includes(q) || u.email.toLowerCase().includes(q)));
  }
  statusCls(s: string) { return s === 'ACTIVE' ? 'green' : s === 'INVITED' ? 'orange' : 'gray'; }
  roleHelp(code: string) { return code === 'ADMIN' ? 'Gerencia usuários e parceiros; pode aprovar qualquer pedido.' : ''; }
  edit(u: any) {
    this.audit = [];
    this.form = u ? { id: u.id, name: u.name, email: u.email, status: u.status, roleIds: [...u.roleIds] } : { name: '', email: '', status: 'INVITED', roleIds: [] };
    if (u) this.api.get<any[]>(`/admin/users/${u.id}/audit`).subscribe(a => this.audit = a);
  }
  toggleRole(id: number) { this.form.roleIds = this.form.roleIds.includes(id) ? this.form.roleIds.filter((x: number) => x !== id) : [...this.form.roleIds, id]; }
  save() {
    const body = { name: this.form.name, email: this.form.email, status: this.form.status, roleIds: this.form.roleIds };
    const req = this.form.id ? this.api.put(`/admin/users/${this.form.id}`, body) : this.api.post('/admin/users', body);
    req.subscribe(() => { this.toast.ok(this.form.id ? 'Usuário salvo.' : 'Convite enviado.'); this.form = null; this.load(); });
  }
}
