import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, shareReplay } from 'rxjs';

// Chamadas à Crud API. Os tipos ficam soltos (any) de propósito: é um protótipo para evoluir.
@Injectable({ providedIn: 'root' })
export class ApiService {
  private http = inject(HttpClient);
  private lookups$?: Observable<any>;

  get<T = any>(url: string, params?: Record<string, any>): Observable<T> {
    const clean: Record<string, string> = {};
    Object.entries(params ?? {}).forEach(([k, v]) => { if (v !== null && v !== undefined && v !== '') clean[k] = String(v); });
    return this.http.get<T>('/api' + url, { params: clean });
  }
  post<T = any>(url: string, body: any = {}): Observable<T> { return this.http.post<T>('/api' + url, body); }
  put<T = any>(url: string, body: any): Observable<T> { return this.http.put<T>('/api' + url, body); }
  delete<T = any>(url: string): Observable<T> { return this.http.delete<T>('/api' + url); }

  lookups(refresh = false): Observable<any> {
    if (!this.lookups$ || refresh) this.lookups$ = this.get('/lookups').pipe(shareReplay(1));
    return this.lookups$;
  }
}

export const RESULT_LABEL: Record<string, string> = {
  APPROVED: 'Aprovado', REJECTED: 'Reprovado', PENDING: 'Análise', ERROR: 'Erro', TIMEOUT: 'Timeout', UNAVAILABLE: 'Indisponível',
  NOT_FOUND: 'Não encontrado', SUCCESS: 'Respondeu', VALID: 'Válida', INVALID: 'Inválida', '*': 'Qualquer outro',
  CONSOLIDATED: 'Consolidado', NOT_RUN: 'Não rodou'
};

export function resultClass(r?: string | null): string {
  switch (r) {
    case 'APPROVED': case 'SUCCESS': case 'VALID': return 'green';
    case 'REJECTED': case 'INVALID': return 'red';
    case 'PENDING': case 'TIMEOUT': case 'NOT_FOUND': return 'orange';
    case 'ERROR': case 'UNAVAILABLE': return 'red';
    default: return 'gray';
  }
}

export function statusClass(s?: string | null): string {
  switch (s) {
    case 'PUBLISHED': return 'green';
    case 'DRAFT': return 'gray';
    case 'PENDING_APPROVAL': case 'APPROVED': return 'orange';
    case 'REJECTED': return 'red';
    default: return 'gray';
  }
}

export function fmtDate(d?: string | null): string {
  if (!d) return '';
  const x = new Date(d);
  return x.toLocaleDateString('pt-BR', { day: '2-digit', month: '2-digit', year: '2-digit' }) + ' ' + x.toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' });
}

export function fmtDay(d?: string | null): string {
  if (!d) return '';
  return new Date(d).toLocaleDateString('pt-BR', { day: '2-digit', month: '2-digit' });
}

export function pretty(o: any): string { return o == null ? '' : JSON.stringify(o, null, 2); }

export function tryParse(s: string): { ok: boolean; value?: any; error?: string } {
  if (!s || !s.trim()) return { ok: true, value: null };
  try { return { ok: true, value: JSON.parse(s) }; } catch (e: any) { return { ok: false, error: e.message }; }
}
