import { Component, EventEmitter, Input, Output } from '@angular/core';
import { fmtDate, statusClass } from '../core/api.service';

// Histórico de versões com "Voltar para esta" (rollback = nova versão com o conteúdo da escolhida)
@Component({
  selector: 'app-history',
  template: `
  <section class="card tight stack">
    <h2>Histórico de versões</h2>
    @for (v of versions; track v.id) {
      <div class="hist-item">
        <span class="meta">
          <span><span class="chip" [class]="cls(v.status)">v{{ v.versionNumber }} · {{ v.statusLabel }}</span></span>
          <span class="muted small">{{ date(v.publishedAt ?? v.createdAt) }} · {{ v.publishedBy ? 'aprovada por ' + v.publishedBy : 'por ' + v.createdBy }}</span>
          @if (v.changeNote) { <span class="small">{{ v.changeNote }}</span> }
        </span>
        @if (v.canRollback) { <button class="btn-link" (click)="rollback.emit(v)">Voltar para esta</button> }
      </div>
    }
    <p class="muted small">{{ note }}</p>
  </section>`
})
export class HistoryComponent {
  @Input() versions: any[] = [];
  @Input() note = 'Voltar cria uma versão nova com o conteúdo da escolhida e passa pela aprovação de rollback.';
  @Output() rollback = new EventEmitter<any>();
  cls = statusClass;
  date = fmtDate;
}
