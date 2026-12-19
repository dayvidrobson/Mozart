import { Component, ElementRef, EventEmitter, Input, Output, ViewChild } from '@angular/core';

// Console de código com numeração de linhas (como a tela de regra atual)
@Component({
  selector: 'app-code',
  template: `
  <div class="code" [style.minHeight.px]="minHeight">
    <div class="gutter" #gutter aria-hidden="true">@for (n of lines(); track n) { <div>{{ n }}</div> }</div>
    <textarea #ta [value]="value" (input)="onInput($event)" (scroll)="sync()" [readOnly]="readonly" spellcheck="false"
      [attr.aria-label]="label" [style.minHeight.px]="minHeight" (keydown)="onKey($event)"></textarea>
  </div>`,
  styles: [`
    .code { display: flex; border: 1px solid #dfe3e9; border-radius: 8px; background: #fafbfc; overflow: hidden; font: 400 13px/22px 'DM Mono', monospace; }
    .gutter { padding: 10px 0; min-width: 42px; text-align: right; color: #9aa3af; background: #f3f5f8; border-right: 1px solid #e3e7ec; overflow: hidden; user-select: none; }
    .gutter div { padding: 0 8px; height: 22px; }
    textarea { flex: 1; border: 0; background: transparent; resize: vertical; padding: 10px 12px; font: inherit; color: #2b313b; outline: none; white-space: pre; overflow: auto; tab-size: 2; }
    textarea:focus { background: #fff; }
  `]
})
export class CodeEditorComponent {
  @Input() value = '';
  @Input() readonly = false;
  @Input() minHeight = 120;
  @Input() label = 'Editor de código';
  @Output() valueChange = new EventEmitter<string>();
  @ViewChild('ta') ta!: ElementRef<HTMLTextAreaElement>;
  @ViewChild('gutter') gutter!: ElementRef<HTMLDivElement>;

  lines() { return Array.from({ length: Math.max(1, (this.value ?? '').split('\n').length) }, (_, i) => i + 1); }
  onInput(e: Event) { this.value = (e.target as HTMLTextAreaElement).value; this.valueChange.emit(this.value); }
  sync() { if (this.gutter) this.gutter.nativeElement.scrollTop = this.ta.nativeElement.scrollTop; }

  onKey(e: KeyboardEvent) {
    if (e.key === 'Tab' && !this.readonly) { e.preventDefault(); this.insert('  '); }
  }

  // usado pelo painel de atalhos: insere no cursor
  insert(text: string) {
    const ta = this.ta.nativeElement;
    const s = ta.selectionStart, end = ta.selectionEnd;
    this.value = this.value.slice(0, s) + text + this.value.slice(end);
    this.valueChange.emit(this.value);
    setTimeout(() => { ta.focus(); ta.selectionStart = ta.selectionEnd = s + text.length; });
  }
}
