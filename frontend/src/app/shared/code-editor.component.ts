import { AfterViewInit, Component, ElementRef, EventEmitter, Input, OnChanges, OnDestroy, Output, SimpleChanges, ViewChild } from '@angular/core';
import { autocompletion, closeBrackets, closeBracketsKeymap, completionKeymap, CompletionContext, CompletionResult } from '@codemirror/autocomplete';
import { defaultKeymap, history, historyKeymap, indentWithTab } from '@codemirror/commands';
import { json, jsonParseLinter } from '@codemirror/lang-json';
import { bracketMatching, HighlightStyle, StreamLanguage, syntaxHighlighting } from '@codemirror/language';
import { csharp } from '@codemirror/legacy-modes/mode/clike';
import { Diagnostic, linter, lintGutter } from '@codemirror/lint';
import { Compartment, EditorState, Extension } from '@codemirror/state';
import { EditorView, highlightActiveLine, highlightActiveLineGutter, keymap, lineNumbers, placeholder } from '@codemirror/view';
import { tags as t } from '@lezer/highlight';

// O que o autocomplete oferece: caminho completo (input.Customer.City), tipo e descrição
export interface CodeCompletion { label: string; detail?: string; info?: string; type?: string; }
// Validação feita pelo back (mesmo compilador que roda em produção)
export type CodeCheck = (code: string) => Promise<{ errors?: string[]; warnings?: string[] }>;

const highlight = HighlightStyle.define([
  { tag: t.keyword, color: '#1f4f9e', fontWeight: '600' },
  { tag: [t.string, t.special(t.string)], color: '#1a7f4b' },
  { tag: t.number, color: '#b45309' },
  { tag: [t.bool, t.null], color: '#7c3aed' },
  { tag: t.operator, color: '#c2410c' },
  { tag: t.propertyName, color: '#1b5bc4' },
  { tag: t.variableName, color: '#2b313b' },
  { tag: t.comment, color: '#9aa3af', fontStyle: 'italic' },
  { tag: t.typeName, color: '#0f766e' },
]);

const theme = EditorView.theme({
  '&': { fontSize: '13px', backgroundColor: '#fafbfc', borderRadius: '8px' },
  '&.cm-focused': { outline: 'none', backgroundColor: '#fff' },
  '.cm-content': { fontFamily: "'DM Mono', monospace", padding: '10px 0', caretColor: '#1f4f9e' },
  '.cm-gutters': { backgroundColor: '#f3f5f8', color: '#9aa3af', borderRight: '1px solid #e3e7ec', fontFamily: "'DM Mono', monospace" },
  '.cm-activeLine': { backgroundColor: '#f1f5fd' },
  '.cm-activeLineGutter': { backgroundColor: '#e8eefb' },
  '.cm-tooltip-autocomplete': { fontFamily: "'DM Mono', monospace", fontSize: '12px' },
  '.cm-completionDetail': { color: '#6b7280', fontStyle: 'normal', marginLeft: '8px', fontFamily: "'DM Sans', sans-serif" },
  '.cm-completionInfo': { fontFamily: "'DM Sans', sans-serif", fontSize: '12px', maxWidth: '320px' },
  '.cm-diagnostic': { fontFamily: "'DM Sans', sans-serif", fontSize: '12px' },
  '.cm-placeholder': { color: '#9aa3af' },
});

// Palavras e funções do RulesEngine (LINQ dinâmico) que valem em qualquer expressão
const BASE: CodeCompletion[] = [
  { label: 'true', type: 'keyword' }, { label: 'false', type: 'keyword' }, { label: 'null', type: 'keyword' },
  { label: 'Utils.IsCpf()', detail: 'função', info: 'Documento com 11 dígitos', type: 'function' },
  { label: 'Utils.IsCnpj()', detail: 'função', info: 'Documento com 14 dígitos', type: 'function' },
  { label: 'Utils.InList(, "A,B")', detail: 'função', info: 'Valor está na lista separada por vírgula', type: 'function' },
  { label: 'Utils.AgeInDays("")', detail: 'função', info: 'Dias desde a data informada', type: 'function' },
  { label: '.Contains("")', detail: 'texto/lista', type: 'method' }, { label: '.StartsWith("")', detail: 'texto', type: 'method' },
  { label: '.Length', detail: 'tamanho do texto', type: 'property' }, { label: '.Count', detail: 'tamanho da lista', type: 'property' },
];

// Editor de código (CodeMirror 6). language="rules": expressão do RulesEngine com autocomplete
// dos campos e validação no back enquanto digita; language="json": JSON com checagem de sintaxe.
@Component({
  selector: 'app-code',
  template: `<div #host class="cm-host" [style.minHeight.px]="minHeight" [attr.aria-label]="label"></div>`,
  styles: [`
    .cm-host { border: 1px solid #dfe3e9; border-radius: 8px; background: #fafbfc; overflow: hidden; display: flex; flex-direction: column; }
    .cm-host:focus-within { border-color: #1f4f9e; }
    :host ::ng-deep .cm-editor { flex: 1; }
    :host ::ng-deep .cm-scroller { overflow: auto; }
  `]
})
export class CodeEditorComponent implements AfterViewInit, OnChanges, OnDestroy {
  @Input() value = '';
  @Input() readonly = false;
  @Input() minHeight = 120;
  @Input() label = 'Editor de código';
  @Input() language: 'json' | 'rules' = 'json';
  @Input() completions: CodeCompletion[] = [];
  @Input() check?: CodeCheck;
  @Input() placeholder = '';
  @Input() singleLine = false;
  @Output() valueChange = new EventEmitter<string>();
  @ViewChild('host') host!: ElementRef<HTMLDivElement>;

  private view?: EditorView;
  private ro = new Compartment();

  ngAfterViewInit() {
    const ext: Extension[] = [
      history(), closeBrackets(), bracketMatching(), highlightActiveLine(),
      keymap.of([indentWithTab, ...defaultKeymap, ...historyKeymap, ...completionKeymap, ...closeBracketsKeymap]),
      syntaxHighlighting(highlight), theme, EditorView.lineWrapping,
      this.ro.of([EditorState.readOnly.of(this.readonly), EditorView.editable.of(!this.readonly)]),
      EditorView.updateListener.of(u => {
        if (!u.docChanged) return;
        this.value = u.state.doc.toString();
        this.valueChange.emit(this.value);
      }),
      EditorView.theme({ '.cm-content, .cm-gutter': { minHeight: `${this.singleLine ? 0 : this.minHeight - 2}px` } }),
    ];
    if (!this.singleLine) ext.push(lineNumbers(), highlightActiveLineGutter());
    if (this.placeholder) ext.push(placeholder(this.placeholder));
    if (this.language === 'json') ext.push(json(), linter(jsonParseLinter(), { delay: 400 }), lintGutter());
    else {
      ext.push(StreamLanguage.define(csharp));
      ext.push(autocompletion({ override: [ctx => this.complete(ctx)], activateOnTyping: true, icons: false }));
      if (this.check) ext.push(linter(v => this.lint(v), { delay: 500 }), ...(this.singleLine ? [] : [lintGutter()]));
    }
    this.view = new EditorView({ state: EditorState.create({ doc: this.value ?? '', extensions: ext }), parent: this.host.nativeElement });
  }

  ngOnChanges(ch: SimpleChanges) {
    if (!this.view) return;
    if (ch['value'] && (this.value ?? '') !== this.view.state.doc.toString())
      this.view.dispatch({ changes: { from: 0, to: this.view.state.doc.length, insert: this.value ?? '' } });
    if (ch['readonly'])
      this.view.dispatch({ effects: this.ro.reconfigure([EditorState.readOnly.of(this.readonly), EditorView.editable.of(!this.readonly)]) });
  }

  ngOnDestroy() { this.view?.destroy(); }

  // insere no cursor (painel de atalhos)
  insert(text: string) {
    if (!this.view || this.readonly) return;
    const { from, to } = this.view.state.selection.main;
    this.view.dispatch({ changes: { from, to, insert: text }, selection: { anchor: from + text.length } });
    this.view.focus();
  }

  // autocomplete por caminho: "context.Po" sugere context.Policies.EmailAgePolicy.Result...
  private complete(ctx: CompletionContext): CompletionResult | null {
    const word = ctx.matchBefore(/[\w.]*/);
    if (!word || (word.from === word.to && !ctx.explicit)) return null;
    const typed = word.text;
    const items = [...this.completions, ...BASE];
    // depois de um ponto: só o que continua o caminho digitado
    const options = items
      .filter(c => !typed.includes('.') || c.label.toLowerCase().startsWith(typed.slice(0, typed.lastIndexOf('.') + 1).toLowerCase()) || c.label.startsWith('.'))
      .map(c => ({ label: c.label, detail: c.detail, info: c.info, type: c.type ?? 'variable',
        apply: c.label.startsWith('.') && typed.includes('.') ? typed.slice(0, typed.lastIndexOf('.')) + c.label : c.label }));
    return { from: word.from, options, validFor: /^[\w.]*$/ };
  }

  // erros do compilador viram sublinhado; "(at index N)" aponta o lugar exato
  private async lint(view: EditorView): Promise<Diagnostic[]> {
    const code = view.state.doc.toString();
    if (!code.trim() || !this.check) return [];
    let r: { errors?: string[]; warnings?: string[] };
    try { r = await this.check(code); } catch { return []; }
    const out: Diagnostic[] = [];
    const len = code.length;
    const locate = (msg: string): [number, number] => {
      const idx = /at index (\d+)/i.exec(msg);
      if (idx) { const p = Math.min(+idx[1], Math.max(len - 1, 0)); const m = /^[\w.]+/.exec(code.slice(p)); return [p, Math.min(len, p + Math.max(1, m?.[0].length ?? 1))]; }
      // aviso que cita um caminho (ex.: "input.Foo não é um campo"): sublinha onde aparece
      const path = /([A-Za-z_]\w*(?:\.\w+)+)/.exec(msg);
      if (path) { const p = code.indexOf(path[1]); if (p >= 0) return [p, p + path[1].length]; }
      return [0, len];
    };
    // erro sem posição (ex.: tipo incompatível por campo inexistente): aponta para o campo desconhecido do aviso
    const firstWarned = (r.warnings ?? []).map(w => locate(w)).find(([f, t]) => !(f === 0 && t === len));
    for (const e of r.errors ?? []) {
      let [from, to] = locate(e);
      if (from === 0 && to === len && firstWarned) [from, to] = firstWarned;
      out.push({ from, to, severity: 'error', message: e.replace(/^.*? - /, '') });
    }
    for (const w of r.warnings ?? []) { const [from, to] = locate(w); out.push({ from, to, severity: 'warning', message: w }); }
    return out;
  }
}
