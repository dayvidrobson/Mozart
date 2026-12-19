import { Injectable, signal } from '@angular/core';

export interface Toast { id: number; text: string; kind: 'ok' | 'error' | 'info'; }

@Injectable({ providedIn: 'root' })
export class ToastService {
  readonly toasts = signal<Toast[]>([]);
  private seq = 0;

  show(text: string, kind: Toast['kind'] = 'ok', ms = 4500) {
    const t = { id: ++this.seq, text, kind };
    this.toasts.update(l => [...l, t]);
    setTimeout(() => this.dismiss(t.id), kind === 'error' ? ms * 2 : ms);
  }
  ok(text: string) { this.show(text, 'ok'); }
  error(text: string) { this.show(text, 'error'); }
  dismiss(id: number) { this.toasts.update(l => l.filter(t => t.id !== id)); }
}
