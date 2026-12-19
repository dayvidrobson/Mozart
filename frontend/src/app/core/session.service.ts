import { Injectable, signal } from '@angular/core';

// Usuário de teste (cabeçalho X-User-Id). Em produção vem do login do Cognito.
@Injectable({ providedIn: 'root' })
export class SessionService {
  readonly userId = signal<number>(Number(localStorage.getItem('mozart.user') ?? 1));
  readonly version = signal(0); // muda quando troca de usuário: telas recarregam

  setUser(id: number) {
    localStorage.setItem('mozart.user', String(id));
    this.userId.set(id);
    this.version.update(v => v + 1);
  }
}
