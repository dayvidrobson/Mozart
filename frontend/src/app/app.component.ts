import { Component, effect, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { filter } from 'rxjs';
import { ApiService } from './core/api.service';
import { SessionService } from './core/session.service';
import { ToastService } from './core/toast.service';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, FormsModule],
  template: `
  <div class="shell">
    <nav class="side" aria-label="Menu principal">
      <div class="brand">FraudSys</div>
      <div class="group">
        <div class="group-title">Mozart</div>
        <a routerLink="/bureaus" routerLinkActive="on">Bureau</a>
        <a routerLink="/politicas" routerLinkActive="on">Políticas de regras</a>
        <a routerLink="/workflows" routerLinkActive="on">Workflow</a>
        <a routerLink="/aprovacoes" routerLinkActive="on">Aprovações
          @if (pending() > 0) { <span class="badge">{{ pending() }}</span> }
        </a>
        <a routerLink="/campos" routerLinkActive="on">Campos de entrada</a>
        <a routerLink="/parceiros" routerLinkActive="on">Parceiros</a>
        <span class="off" title="Fora do escopo deste protótipo">Case Manager</span>
        <span class="off" title="Fora do escopo deste protótipo">Reversão</span>
        <span class="off" title="Fora do escopo deste protótipo">Consultar bureaus</span>
        <a routerLink="/workflows" class="sub" title="Agora é o passo Redirecionar dentro do workflow">Redirecionamento de Workflows ↗</a>
      </div>
      <div class="group muted-group">
        <span class="off">Customer Pricing</span>
        <span class="off">Monitoramento de Pix</span>
        <a routerLink="/usuarios" routerLinkActive="on">Usuários</a>
      </div>
    </nav>
    <div class="content">
      <header class="top">
        <span class="langs"><b>Português</b><span>English</span><span>Español</span></span>
        <label class="user">Usuário (teste)
          <select [ngModel]="session.userId()" (ngModelChange)="switchUser($event)" aria-label="Trocar usuário de teste">
            @for (u of users(); track u.id) { <option [ngValue]="u.id">{{ u.name }} · {{ u.roles.join(', ') }}</option> }
          </select>
        </label>
      </header>
      @if (!loadingUser()) { <router-outlet /> }
    </div>
  </div>
  <div class="toasts" aria-live="polite">
    @for (t of toast.toasts(); track t.id) {
      <div class="toast" [class]="t.kind" (click)="toast.dismiss(t.id)">{{ t.text }}</div>
    }
  </div>
  `,
  styles: [`
    .shell { display: flex; min-height: 100vh; }
    .side { width: 236px; flex: 0 0 236px; background: #1b5bc4; color: #fff; padding: 18px 12px; display: flex; flex-direction: column; gap: 18px;
      position: sticky; top: 0; height: 100vh; overflow-y: auto; }
    .brand { font-size: 20px; font-weight: 700; letter-spacing: .02em; padding: 0 10px 8px; border-bottom: 1px solid rgba(255,255,255,.25); }
    .group { display: flex; flex-direction: column; gap: 2px; }
    .group-title { font-size: 12px; text-transform: uppercase; letter-spacing: .06em; opacity: .85; padding: 6px 10px; }
    .group a, .group .off { color: #fff; padding: 8px 12px; border-radius: 18px; font-size: 14px; display: flex; align-items: center; justify-content: space-between; text-decoration: none; }
    .group a:hover { background: rgba(255,255,255,.12); }
    .group a.on { background: #fff; color: #1b5bc4; font-weight: 600; }
    .group .off { opacity: .6; cursor: default; }
    .group a.sub { font-size: 13px; opacity: .85; }
    .badge { background: #fff; color: #1b5bc4; border-radius: 10px; padding: 0 7px; font-size: 12px; font-weight: 700; min-width: 20px; text-align: center; }
    .group a.on .badge { background: #1b5bc4; color: #fff; }
    .content { flex: 1; min-width: 0; }
    .top { display: flex; justify-content: flex-end; align-items: center; gap: 24px; padding: 10px 32px; background: #fff; border-bottom: 1px solid #e3e7ec; font-size: 13px; color: #5b6472; }
    .langs { display: flex; gap: 12px; } .langs b { color: #1b5bc4; }
    .user { display: flex; align-items: center; gap: 8px; }
    .user select { font: 500 13px 'DM Sans', sans-serif; border: 1px solid #c3cad4; border-radius: 6px; padding: 6px 8px; color: #2b313b; background: #fff; }
    .toasts { position: fixed; right: 20px; bottom: 20px; display: flex; flex-direction: column; gap: 8px; z-index: 100; max-width: 460px; }
    .toast { padding: 12px 16px; border-radius: 8px; font-size: 14px; box-shadow: 0 6px 20px rgba(0,0,0,.15); cursor: pointer; background: #1e6b34; color: #fff; }
    .toast.error { background: #a52121; } .toast.info { background: #1f4f9e; }
  `]
})
export class AppComponent {
  session = inject(SessionService);
  toast = inject(ToastService);
  private api = inject(ApiService);
  private router = inject(Router);
  users = signal<any[]>([]);
  pending = signal(0);
  loadingUser = signal(false);

  constructor() {
    this.api.get<any[]>('/users').subscribe(u => this.users.set(u));
    this.refreshCount();
    this.router.events.pipe(filter(e => e instanceof NavigationEnd)).subscribe(() => this.refreshCount());
    effect(() => { this.session.version(); this.refreshCount(); });
  }

  refreshCount() { this.api.get('/change-requests/count').subscribe((r: any) => this.pending.set(r.open)); }

  switchUser(id: number) {
    this.session.setUser(id);
    const u = this.users().find(x => x.id === id);
    this.toast.show(`Agora você é ${u?.name}.`, 'info');
    // recria a tela atual para recarregar com o novo usuário
    const url = this.router.url;
    this.router.navigateByUrl('/carregando', { skipLocationChange: true }).then(() => this.router.navigateByUrl(url));
  }
}
