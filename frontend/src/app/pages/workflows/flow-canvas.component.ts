import { Component, EventEmitter, Input, Output } from '@angular/core';
import { RESULT_LABEL } from '../../core/api.service';

const W = 200, H = 62;

// Editor visual: caixas arrastáveis e setas com o resultado que leva de um passo ao outro
@Component({
  selector: 'app-flow-canvas',
  template: `
  <div class="wrap">
    <div class="canvas" [style.width.px]="size().w" [style.height.px]="size().h" (pointermove)="move($event)" (pointerup)="up()" (pointerleave)="up()">
      <svg class="edges" [attr.width]="size().w" [attr.height]="size().h" role="img" aria-label="Ligações entre os passos">
        <defs>
          @for (c of colors; track c.k) {
            <marker [attr.id]="'wf-arrow-' + c.k" markerWidth="10" markerHeight="10" refX="8" refY="5" markerUnits="userSpaceOnUse" orient="auto"><path d="M0,0 L10,5 L0,10 z" [attr.fill]="c.v"></path></marker>
          }
        </defs>
        @for (e of edges(); track $index) {
          <path [attr.d]="e.d" fill="none" [attr.stroke]="e.color" [attr.stroke-width]="e.hot ? 2.5 : 1.5" [attr.marker-end]="'url(#wf-arrow-' + e.k + ')'" [attr.stroke-dasharray]="e.dash"></path>
        }
      </svg>
      @for (e of edges(); track $index) {
        <div class="elabel" [style.left.px]="e.lx" [style.top.px]="e.ly" [style.color]="e.color">{{ e.label }}</div>
      }
      @for (s of steps; track s.key) {
        <div class="node" [class]="'node t-' + s.type" [class.sel]="s.key === selected" [class.visited]="visited.has(s.key)"
          [style.left.px]="s.x ?? 0" [style.top.px]="s.y ?? 0" (pointerdown)="down($event, s)" (click)="click(s)" title="Clique para configurar; arraste para mover"
          tabindex="0" (keydown.enter)="select.emit(s.key)" [attr.aria-label]="typeName(s.type) + ': ' + (s.name || s.key)">
          <span class="ntype">{{ typeName(s.type) }}@if (s.isStart) { · início }@if (s.type === 'POLICY' && s.versionMode === 'PINNED') { · fixada }</span>
          <span class="nname">{{ s.name || s.key }}</span>
          @if (visited.has(s.key)) { <span class="dot" title="Passou por aqui na simulação">●</span> }
        </div>
      }
    </div>
  </div>`,
  styles: [`
    .wrap { overflow: auto; border: 1px solid #dfe3e9; border-radius: 8px; background: #fafbfc;
      background-image: radial-gradient(#dde3eb 1px, transparent 1px); background-size: 20px 20px; max-height: 640px; }
    .canvas { position: relative; min-width: 100%; }
    .edges { position: absolute; left: 0; top: 0; pointer-events: none; }
    .elabel { position: absolute; transform: translate(-50%, -50%); font-size: 11px; font-weight: 700; background: #fafbfc; padding: 0 4px; border-radius: 4px; white-space: nowrap; pointer-events: none; text-transform: uppercase; letter-spacing: .02em; }
    .node { position: absolute; width: ${W}px; height: ${H}px; box-sizing: border-box; border: 1px solid #c3cad4; border-radius: 8px; background: #fff;
      padding: 8px 12px; display: flex; flex-direction: column; justify-content: center; cursor: grab; user-select: none; touch-action: none; box-shadow: 0 1px 2px rgba(0,0,0,.04); }
    .node:active { cursor: grabbing; }
    .node.sel { border: 2px solid #1f4f9e; padding: 7px 11px; box-shadow: 0 0 0 3px rgba(31,79,158,.12); }
    .node.visited { background: #f2faf4; }
    .node .ntype { font-size: 11px; color: #5b6472; text-transform: uppercase; letter-spacing: .04em; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .node .nname { font-size: 14px; font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .node .dot { position: absolute; right: 8px; top: 6px; color: #1e6b34; font-size: 10px; }
    .node.t-END { background: #f3f5f8; }
    .node.t-MANUAL_ANALYSIS { background: #fff8ee; }
    .node.t-PARALLEL, .node.t-JOIN { background: #eef3fc; }
    .node.t-BUREAU_CALL { border-left: 4px solid #1b5bc4; }
    .node.t-REDIRECT, .node.t-SUB_WORKFLOW { border-left: 4px solid #8a4b00; }
  `]
})
export class FlowCanvasComponent {
  @Input() steps: any[] = [];
  @Input() transitions: any[] = [];
  @Input() stepTypes: any[] = [];
  @Input() selected: string | null = null;
  @Input() visited: Set<string> = new Set();
  @Input() readonly = false;
  @Output() select = new EventEmitter<string>();
  @Output() moved = new EventEmitter<void>();

  colors = [
    { k: 'g', v: '#1e6b34' }, { k: 'r', v: '#a52121' }, { k: 'o', v: '#8a4b00' }, { k: 'b', v: '#1f4f9e' }, { k: 'n', v: '#5b6472' },
  ];
  private drag: { s: any; dx: number; dy: number; moved: boolean } | null = null;

  typeName(t: string) { return this.stepTypes.find(x => x.code === t)?.name ?? t; }

  size() {
    const w = Math.max(760, ...this.steps.map(s => (s.x ?? 0) + W + 60));
    const h = Math.max(420, ...this.steps.map(s => (s.y ?? 0) + H + 60));
    return { w, h };
  }

  edges() {
    const byKey = new Map(this.steps.map(s => [s.key, s]));
    // agrupa por par para separar setas paralelas
    const pairs = new Map<string, number>();
    return this.transitions.filter(t => byKey.has(t.from) && byKey.has(t.to)).map(t => {
      const a = byKey.get(t.from)!, b = byKey.get(t.to)!;
      const pk = t.from + '>' + t.to;
      const n = pairs.get(pk) ?? 0; pairs.set(pk, n + 1);
      const ax = (a.x ?? 0), ay = (a.y ?? 0), bx = (b.x ?? 0), by = (b.y ?? 0);
      let x1: number, y1: number, x2: number, y2: number, d: string;
      if (by > ay + H / 2) {               // para baixo
        x1 = ax + W / 2 + n * 14; y1 = ay + H; x2 = bx + W / 2 + n * 14; y2 = by;
        const c = Math.max(30, (y2 - y1) / 2);
        d = `M${x1},${y1} C${x1},${y1 + c} ${x2},${y2 - c} ${x2},${y2 - 2}`;
      } else if (Math.abs(by - ay) <= H / 2) { // lado a lado
        const right = bx > ax;
        x1 = right ? ax + W : ax; y1 = ay + H / 2 + n * 10; x2 = right ? bx : bx + W; y2 = by + H / 2 + n * 10;
        const c = Math.max(30, Math.abs(x2 - x1) / 2) * (right ? 1 : -1);
        d = `M${x1},${y1} C${x1 + c},${y1} ${x2 - c},${y2} ${x2 + (right ? -2 : 2)},${y2}`;
      } else {                              // volta para cima: contorna pela direita
        x1 = ax + W; y1 = ay + H / 2; x2 = bx + W; y2 = by + H / 2;
        const off = 60 + n * 16;
        d = `M${x1},${y1} C${x1 + off},${y1} ${x2 + off},${y2} ${x2 + 2},${y2}`;
      }
      const r = t.result;
      const k = r === 'APPROVED' || r === 'SUCCESS' || r === 'VALID' ? 'g' : r === 'REJECTED' || r === 'INVALID' ? 'r'
        : r === 'PENDING' ? 'o' : r === '*' ? 'b' : 'n';
      const color = this.colors.find(c => c.k === k)!.v;
      const hot = this.visited.has(t.from) && this.visited.has(t.to);
      return {
        d, k, color, hot, dash: k === 'n' ? '5 4' : null,
        label: r === '*' ? (this.steps.find((x: any) => x.key === t.from)?.type === 'PARALLEL' ? '' : 'qualquer') : (RESULT_LABEL[r] ?? r), lx: (x1 + x2) / 2 + (Math.abs(x2 - x1) < 10 ? 10 : 0), ly: (y1 + y2) / 2,
      };
    });
  }

  down(e: PointerEvent, s: any) {
    if (this.readonly) return;
    (e.currentTarget as HTMLElement).setPointerCapture?.(e.pointerId);
    this.drag = { s, dx: e.clientX - (s.x ?? 0), dy: e.clientY - (s.y ?? 0), moved: false };
  }
  move(e: PointerEvent) {
    if (!this.drag) return;
    const x = Math.max(0, Math.round((e.clientX - this.drag.dx) / 10) * 10);
    const y = Math.max(0, Math.round((e.clientY - this.drag.dy) / 10) * 10);
    if (x !== this.drag.s.x || y !== this.drag.s.y) { this.drag.s.x = x; this.drag.s.y = y; this.drag.moved = true; }
  }
  up() {
    this.dragged = !!this.drag?.moved;
    if (this.drag?.moved) this.moved.emit();
    this.drag = null;
  }
  // soltar depois de arrastar não abre a configuração
  private dragged = false;
  click(s: any) { if (this.dragged) { this.dragged = false; return; } this.select.emit(s.key); }
}
