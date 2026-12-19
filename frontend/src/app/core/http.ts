import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, throwError } from 'rxjs';
import { SessionService } from './session.service';
import { ToastService } from './toast.service';

export const apiInterceptor: HttpInterceptorFn = (req, next) => {
  const session = inject(SessionService);
  const toast = inject(ToastService);
  const r = req.url.startsWith('/api') ? req.clone({ setHeaders: { 'X-User-Id': String(session.userId()) } }) : req;
  return next(r).pipe(catchError((e: HttpErrorResponse) => {
    const msg = e.error?.message ?? (e.status === 0 ? 'Sem conexão com a API (http://localhost:5080).' : `Erro ${e.status}`);
    toast.error(msg);
    return throwError(() => e);
  }));
};
