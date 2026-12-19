import { Component, EventEmitter, Input, Output } from '@angular/core';

@Component({
  selector: 'app-modal',
  template: `
  <div class="modal-back" (click)="close.emit()">
    <div class="modal" [class.wide]="wide" role="dialog" aria-modal="true" [attr.aria-label]="title" (click)="$event.stopPropagation()">
      <div class="row"><h2>{{ title }}</h2><span class="spacer"></span><button class="btn-icon" (click)="close.emit()" aria-label="Fechar">✕</button></div>
      <ng-content />
    </div>
  </div>`
})
export class ModalComponent {
  @Input() title = '';
  @Input() wide = false;
  @Output() close = new EventEmitter<void>();
}
