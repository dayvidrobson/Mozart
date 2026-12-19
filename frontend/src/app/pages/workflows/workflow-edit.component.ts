import { Component, inject, Input, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService, fmtDate, pretty, resultClass, RESULT_LABEL, statusClass, tryParse } from '../../core/api.service';
import { ToastService } from '../../core/toast.service';
import { CodeEditorComponent } from '../../shared/code-editor.component';
import { HistoryComponent } from '../../shared/history.component';
import { ModalComponent } from '../../shared/modal.component';
import { FlowCanvasComponent } from './flow-canvas.component';
import { RouteListComponent } from '../routers/route-list.component';
import { firstValueFrom } from 'rxjs';
import { CodeCompletion } from '../../shared/code-editor.component';
import { fieldCompletions, STOP_COMPLETIONS } from '../../shared/completions';

const STOP_MODES = [
  { code: 'NONE', name: 'Sem condição', desc: 'Segue as ligações do desenho: cada saída diz para onde ir.' },
  { code: 'FIRST_REJECT', name: 'Primeira reprovação', desc: 'Política 01 reprovou? Encerra Reprovado na hora, sem rodar 02, 03…' },
  { code: 'FIRST_REJECT_OR_PENDING', name: 'Primeira reprovação ou análise', desc: 'Encerra na primeira decisão que não for Aprovado, com o resultado dela.' },
  { code: 'CUSTOM', name: 'Personalizada', desc: 'Expressão sobre as contagens (run.*), o resultado de cada política e os dados recebidos.' },
];
const STOP_EXAMPLES = [
  { x: 'run.Rejected >= 1', d: 'Primeira reprovação' },
  { x: 'run.Rejected >= 2', d: 'Tolera uma reprovação; para na segunda' },
  { x: 'run.Rejected >= 1 || run.Pending >= 3', d: 'Reprovação ou 3 análises' },
  { x: 'context.Policies.BlacklistPolicy.Result == "REJECTED"', d: 'Só a Blacklist interrompe' },
  { x: 'run.Last == "REJECTED" && input.Amount > 50000', d: 'Reprovação em operação de valor alto' },
];

const SAMPLE_INPUT = {
  Customer: { Document: '12345678901', Name: 'Cliente Teste', Email: 'cliente@exemplo.com', State: 'SP', City: 'São Paulo', Income: 5000 },
  Company: { Cnpj: '12345678000199', MonthlyRevenue: 50000 },
  Product: 'CONTA_PJ', Channel: 'APP', Amount: 1000,
};

const BUREAU_OUTCOMES = ['SUCCESS', 'NOT_FOUND', 'ERROR', 'TIMEOUT', 'UNAVAILABLE'];

@Component({
  selector: 'app-workflow-edit',
  imports: [FormsModule, RouterLink, CodeEditorComponent, HistoryComponent, ModalComponent, FlowCanvasComponent, RouteListComponent],
  styles: [`
    .split { display: flex; flex-wrap: wrap; gap: 16px; align-items: flex-start; }
    .split > .left { flex: 999 1 560px; min-width: 0; }
    .split > .panel { flex: 1 1 320px; min-width: 0; border: 1px solid var(--line); border-radius: 8px; padding: 16px; display: flex; flex-direction: column; gap: 14px; background: #fff; }
    .palette { display: flex; flex-wrap: wrap; gap: 6px; margin-bottom: 10px; }
    .out-row { display: grid; grid-template-columns: 110px 1fr; gap: 8px; align-items: center; font-size: 13px; }
    .sub { font-size: 12px; font-weight: 600; color: var(--muted); text-transform: uppercase; letter-spacing: .04em; }
    .bcfg { border-top: 1px solid var(--line); padding-top: 10px; display: flex; flex-direction: column; gap: 8px; }
    .trace { display: flex; flex-direction: column; gap: 0; }
    .trace-item { display: grid; grid-template-columns: 28px 1fr auto; gap: 10px; padding: 8px 0; border-bottom: 1px solid var(--line); font-size: 14px; align-items: start; }
    .trace-item .n { color: var(--muted); font-family: var(--mono); font-size: 12px; padding-top: 2px; }
    .trace-item.note { color: var(--muted); font-style: italic; }
    .rules-mini { font-size: 12px; color: var(--muted); margin-top: 2px; }
    .rules-mini .hit { color: var(--text); font-weight: 600; }
    .result-box { display: flex; flex-wrap: wrap; gap: 16px; align-items: center; padding: 12px 16px; border-radius: 8px; background: var(--bg, #f3f5f8); }
    .kv { display: flex; flex-direction: column; font-size: 12px; color: var(--muted); }
    .kv b { font-size: 15px; color: var(--text); font-weight: 600; }
    .ov { display: grid; grid-template-columns: 160px 170px 1fr; gap: 10px; align-items: start; padding: 8px 0; border-bottom: 1px solid var(--line); }
    .ov textarea { font: 400 12px/18px var(--mono); border: 1px solid var(--line-2, #dfe3e9); border-radius: 6px; padding: 6px 8px; min-height: 38px; resize: vertical; }
    .iv-row { display: grid; grid-template-columns: 1fr 2fr 32px; gap: 10px; align-items: end; }
    .problems li { font-size: 13px; }
    .num { width: 90px; }
    .msec { border-top: 1px solid var(--line); padding-top: 14px; display: flex; flex-direction: column; gap: 10px; }
    .hint { font-size: 12px; color: #3d4654; background: #f1f5fd; border: 1px solid #dbe5f7; border-radius: 6px; padding: 8px 10px; line-height: 1.5; }
    .hint code { font-size: 11px; }
    .stop-modes { display: grid; grid-template-columns: repeat(auto-fit, minmax(210px, 1fr)); gap: 10px; }
    .stop-mode { display: flex; gap: 10px; align-items: flex-start; border: 1px solid var(--line); border-radius: 8px; padding: 10px 12px; cursor: pointer; font-size: 14px; }
    .stop-mode.on { border-color: #1f4f9e; background: #f1f5fd; }
    .stop-mode input { margin-top: 3px; }
    .trace-item.stop { background: #fff4f2; border-left: 3px solid #c2410c; padding-left: 8px; }
    .ctx-read { font-size: 12px; color: #1f4f9e; margin-top: 2px; }
    .spacer { flex: 1; }
  `],
  template: `
  @if (data && d) {
  <main class="page">
    <div class="crumbs"><a routerLink="/workflows">FraudSys › Mozart › Workflows</a> › {{ data.name }}</div>
    <div class="head">
      <div class="head-title">
        <h1>{{ d.name }}</h1>
        @if (data.currentVersionNumber) { <span class="chip green lg">v{{ data.currentVersionNumber }} · Publicada</span> }
        @if (data.inFlight) { <span class="chip lg" [class]="cls(data.inFlight.status)">v{{ data.inFlight.versionNumber }} · {{ data.inFlight.statusLabel }}</span> }
        @if (dirty) { <span class="chip blue lg">alterações não salvas</span> }
      </div>
      <label class="check" title="Liga ou desliga o workflow na hora, sem aprovação (fica na auditoria)">
        <input type="checkbox" [checked]="data.enabled" (change)="toggleEnabled($event)"> Estado do workflow: <b>{{ data.enabled ? 'Ativo' : 'Inativo' }}</b>
      </label>
    </div>

    @if (readonly) {
      <div class="banner warn">A v{{ data.inFlight.versionNumber }} está em aprovação. Para editar, aguarde a decisão ou cancele o pedido.
        @if (data.changeRequest) { <a [routerLink]="['/aprovacoes', data.changeRequest.id]">Ver pedido</a> }</div>
    } @else if (!data.inFlight && data.currentVersionNumber) {
      <div class="banner info">Você está vendo a v{{ data.currentVersionNumber }} publicada. Ao salvar, nasce o rascunho v{{ nextVersion() }}.</div>
    }

    <div class="grid-fields">
      <label class="field">Nome do workflow<input [(ngModel)]="d.name" (ngModelChange)="touch()" [disabled]="readonly"></label>
      <label class="field">Descritivo<input [(ngModel)]="d.description" (ngModelChange)="touch()" [disabled]="readonly"></label>
      <div class="field">Client IDs (vinculados pelo parceiro)
        <div class="row" style="gap:6px; padding:6px 0; min-height:37px; border-bottom:1px solid var(--field)">
          @for (c of data.clientIds; track c) { <span class="chip gray mono">{{ c }}</span> } @empty { <span class="small muted">Nenhum</span> }
        </div>
      </div>
      <div class="field">Execução
        <div class="row" style="gap:6px; padding:6px 0; min-height:37px; border-bottom:1px solid var(--field)">
          <span class="chip" [class]="syncClass(d.syncSupport)">{{ syncLabel(d.syncSupport) }}</span>
          @if (d.maxSyncLatencyMs) { <span class="small muted">até {{ d.maxSyncLatencyMs }} ms</span> }
        </div>
      </div>
    </div>
    @if (data.bindings?.length) {
      <p class="small muted">Quem usa: @for (b of data.bindings; track $index) { <span>{{ b.partner }}@if (b.product) { · {{ b.product }} }@if (b.channel) { · {{ b.channel }} } ({{ b.executionMode === 'SYNC' ? 'síncrono' : 'assíncrono' }})@if (!$last) {; } </span> }</p>
    }

    @if (problems.length || warnings.length) {
      <section class="card tight stack-sm">
        @if (problems.length) { <h3 class="msg-err">Precisa corrigir antes de enviar</h3><ul class="problems">@for (p of problems; track $index) { <li class="msg-err">{{ p }}</li> }</ul> }
        @if (warnings.length) { <h3 class="msg-warn">Avisos</h3><ul class="problems">@for (p of warnings; track $index) { <li class="msg-warn">{{ p }}</li> }</ul> }
      </section>
    }

    <!-- 1. Fluxo -->
    <section class="card">
      <div class="card-head">
        <div><h2>1. Montar o fluxo</h2><p>Cada passo segue para o próximo conforme o resultado. Clique num passo para configurar.</p></div>
        <div class="toggle" role="tablist">
          <button [class.on]="view === 'list'" (click)="setView('list')">Lista</button>
          <button [class.on]="view === 'visual'" (click)="setView('visual')">Visual</button>
          <button [class.on]="view === 'code'" (click)="setView('code')">Código</button>
        </div>
      </div>

      @if (view === 'code') {
        <p class="small muted" style="margin-bottom:8px">Passos e ligações em JSON. Edite e clique em "Aplicar" para levar para o editor.</p>
        <app-code [(value)]="codeText" [minHeight]="420" [readonly]="readonly" label="Definição do workflow" />
        <div class="footer-actions"><button class="btn btn-outline btn-sm" (click)="applyCode()" [disabled]="readonly">Aplicar</button></div>
      } @else {
        @if (!readonly) {
          <div class="palette">
            <span class="small muted" style="align-self:center">Incluir passo:</span>
            @for (t of paletteTypes(); track t.code) { <button class="btn btn-ghost btn-sm" (click)="addStep(t.code)" [title]="t.description">+ {{ t.name }}</button> }
          </div>
        }
        <div>
          <div>
            @if (view === 'visual') {
              <app-flow-canvas [steps]="d.steps" [transitions]="d.transitions" [stepTypes]="stepTypes" [selected]="selectedKey"
                [visited]="visited" [readonly]="readonly" (select)="openStep($event)" (moved)="touch()" />
              <p class="small muted" style="margin-top:6px"><b>Clique numa caixa para configurar.</b> Arraste para organizar. Verde = aprovado/segue, vermelho = reprovado, laranja = análise, cinza tracejado = falhas.</p>
            } @else {
              <div class="table-wrap">
                <table class="t">
                  <thead><tr><th style="width:4%">#</th><th>Passo</th><th style="width:16%">Tipo</th><th>O que faz</th><th style="width:34%">Saídas</th></tr></thead>
                  <tbody>
                    @for (s of d.steps; track s.key; let i = $index) {
                      <tr class="clickable" [class.sel]="s.key === selectedKey" (click)="openStep(s.key)">
                        <td class="muted">{{ i + 1 }}</td>
                        <td><b>{{ s.name || s.key }}</b>@if (s.isStart) { <span class="chip blue" style="margin-left:6px">início</span> }
                          @if (visited.has(s.key)) { <span class="chip green" style="margin-left:6px">simulado</span> }<br><span class="small muted mono">{{ s.key }}</span></td>
                        <td>{{ typeName(s.type) }}</td>
                        <td class="small">{{ summary(s) }}</td>
                        <td class="small">
                          @for (t of outgoing(s.key); track $index) {
                            <div>@if (t.result !== '*') { <span class="chip" [class]="rc(t.result)">{{ label[t.result] ?? t.result }}</span> } @else if (s.type !== 'PARALLEL') { <span class="chip blue">Qualquer outro</span> } → {{ stepName(t.to) }}</div>
                          } @empty { <span class="muted">—</span> }
                        </td>
                      </tr>
                    }
                  </tbody>
                </table>
              </div>
            }
          </div>

        </div>
      }
    </section>

    <div class="cols">
      <div class="main-col">
        <!-- 2. Condição de parada -->
        <section class="card stack">
          <div class="card-head"><div><h2>2. Condição de parada</h2>
            <p>Avaliada depois de cada decisão (política, sub-workflow, junção). Se for verdadeira, o workflow encerra ali, sem rodar o resto (e sem gastar com os bureaus seguintes).</p></div></div>
          <div class="stop-modes">
            @for (m of stopModes; track m.code) {
              <label class="stop-mode" [class.on]="d.stopCondition.mode === m.code">
                <input type="radio" name="stopmode" [checked]="d.stopCondition.mode === m.code" (change)="setStopMode(m.code)" [disabled]="readonly">
                <span><b>{{ m.name }}</b><br><span class="small muted">{{ m.desc }}</span></span>
              </label>
            }
          </div>
          @if (d.stopCondition.mode === 'CUSTOM') {
            <div class="field">Parar quando
              <app-code [(value)]="d.stopCondition.expression" (valueChange)="touch()" [readonly]="readonly" language="rules" [minHeight]="70"
                [completions]="stopCompletions" [check]="checkStop" label="Condição de parada" placeholder="run.Rejected >= 1 || run.Pending >= 3" /></div>
            <div class="row" style="gap:16px; align-items:end">
              <label class="field" style="min-width:300px">E encerra com
                <select [(ngModel)]="d.stopCondition.result" (ngModelChange)="touch()" [disabled]="readonly">
                  <option value="CONSOLIDATED">Consolidado (pior resultado até ali)</option>
                  <option value="LAST">O resultado da decisão que parou</option>
                  <option value="REJECTED">Reprovado</option><option value="PENDING">Análise</option><option value="APPROVED">Aprovado</option>
                </select></label>
              <label class="field" style="flex:1">Descrição (aparece no histórico e na aprovação)<input [(ngModel)]="d.stopCondition.description" (ngModelChange)="touch()" [disabled]="readonly"></label>
            </div>
            <div class="hint">
              <b>O que dá para usar:</b>&nbsp;<code>run.Rejected</code>, <code>run.Pending</code>, <code>run.Approved</code>, <code>run.Errors</code> (quantas decisões deste workflow), <code>run.Last</code> e <code>run.LastStep</code> (a que acabou de rodar),
              <code>context.Policies.&lt;Política&gt;.Result</code> (resultado de cada política) e <code>input.</code> (dados recebidos). Ctrl+Espaço lista tudo.
              <div class="row" style="gap:6px; margin-top:6px">
                @for (e of stopExamples; track e.x) { <button class="chip gray" style="border:0; cursor:pointer" (click)="d.stopCondition.expression = e.x; touch()" [disabled]="readonly" [title]="e.d">{{ e.x }}</button> }
              </div>
            </div>
          }
          @if (d.stopCondition.mode !== 'NONE') {
            <p class="small muted">Dica: ligue cada política na próxima por <b>"Qualquer outro"</b> (01 → 02 → 03…). Assim todas rodam em sequência e só a condição de parada decide quando encerrar.</p>
          }
        </section>

        <!-- 3. Timeout e cache -->
        <section class="card stack">
          <div class="card-head"><div><h2>3. Aplicar timeout e cache</h2><p>Por bureau, em cada passo de política. A contingência é chamada quando o bureau dá erro, timeout ou está indisponível.</p></div></div>
          <div class="table-wrap">
            <table class="t">
              <thead><tr><th>Passo</th><th>Bureau</th><th style="width:16%">Timeout (ms)</th><th style="width:10%">Cache</th><th style="width:26%">Contingência</th></tr></thead>
              <tbody>
                @for (r of bureauRows(); track $index) {
                  <tr>
                    <td><a href="" (click)="$event.preventDefault(); openStep(r.step.key)">{{ r.step.name || r.step.key }}</a></td>
                    <td>{{ bureauName(r.bureauId) }}</td>
                    <td><input type="number" class="inline-input num" [(ngModel)]="r.cfg.timeoutMs" (ngModelChange)="touch()" [disabled]="readonly" aria-label="Timeout"></td>
                    <td><input type="checkbox" class="check" [(ngModel)]="r.cfg.cache" (ngModelChange)="touch()" [disabled]="readonly" aria-label="Cache"></td>
                    <td><select class="inline-input" [(ngModel)]="r.cfg.fallbackBureauId" (ngModelChange)="touch()" [disabled]="readonly" aria-label="Contingência">
                      <option [ngValue]="null">Nenhuma</option>
                      @for (o of lookups.bureaus; track o.id) { @if (o.id !== r.bureauId) { <option [ngValue]="o.id">{{ o.name }}</option> } }
                    </select></td>
                  </tr>
                } @empty { <tr><td colspan="5" class="empty">Nenhum passo de política com bureaus.</td></tr> }
              </tbody>
            </table>
          </div>
        </section>

        <!-- 4. Tags / 5. Exceções -->
        <div class="cols">
          <section class="card stack" style="flex:1 1 300px">
            <h2>4. Tags</h2>
            <div class="row" style="gap:6px">
              @for (t of tags(); track t) { <span class="chip gray">{{ t }} @if (!readonly) { <button (click)="removeTag(t)" aria-label="Tirar tag">✕</button> }</span> }
              @if (!readonly) { <input #tg class="inline-input" style="width:160px" placeholder="+ tag e Enter" (keydown.enter)="addTag(tg)" aria-label="Nova tag"> }
            </div>
          </section>
          <section class="card stack" style="flex:1 1 300px">
            <h2>5. Exceções</h2>
            <label class="check"><input type="checkbox" [checked]="hasManual()" (change)="toggleManual($any($event.target).checked)" [disabled]="readonly"> Enviar resultados "Análise" para análise manual</label>
            <label class="check"><input type="checkbox" [(ngModel)]="d.enabledReversion" (ngModelChange)="touch()" [disabled]="readonly"> Permitir reversão da decisão</label>
            <span class="small muted">Sem análise manual, o que cair em "Análise" é reprovado.</span>
          </section>
        </div>

        <!-- 6. Simular -->
        <section class="card stack">
          <div class="card-head">
            <div><h2>6. Simular</h2><p>Roda o workflow aqui, sem Kafka e sem chamar os bureaus de verdade: você escolhe o que cada bureau responde.</p></div>
            <label class="field" style="min-width:220px">Versão
              <select [(ngModel)]="simVersion">
                @if (data.currentVersionId) { <option [ngValue]="null">Publicada (v{{ data.currentVersionNumber }})</option> }
                @if (data.inFlight) { <option [ngValue]="data.inFlight.id">v{{ data.inFlight.versionNumber }} · {{ data.inFlight.statusLabel }} (salva)</option> }
              </select></label>
          </div>
          <app-code [(value)]="simInput" [minHeight]="170" label="Dados da requisição" />
          <div>
            <span class="sub">Resposta de cada bureau</span>
            @for (b of simBureaus(); track b) {
              <div class="ov">
                <b class="small" style="padding-top:8px">{{ bureauName(b) }}</b>
                <select class="inline-input" [(ngModel)]="overrides[b].outcome" [attr.aria-label]="'Resultado ' + bureauName(b)">
                  @for (o of bureauOutcomes; track o) { <option [value]="o">{{ o === 'SUCCESS' ? 'Responde' : label[o] }}</option> }
                </select>
                <textarea [(ngModel)]="overrides[b].text" [disabled]="overrides[b].outcome !== 'SUCCESS'" [attr.aria-label]="'Resposta ' + bureauName(b)"></textarea>
              </div>
            } @empty { <p class="small muted">Nenhum bureau neste workflow.</p> }
            @if (callsOthers()) { <p class="small muted" style="margin-top:6px">Workflows chamados (sub-workflow/redirecionamento) usam a resposta de exemplo dos bureaus deles.</p> }
          </div>
          <div class="footer-actions" style="margin-top:0">
            @if (dirty) { <span class="small msg-warn" style="align-self:center">A simulação usa a versão salva. Salve antes para simular as mudanças.</span> }
            <button class="btn btn-ghost" (click)="resetSim()">Limpar</button>
            <button class="btn btn-primary" (click)="simulate()" [disabled]="simulating">Simular</button>
          </div>

          @if (sim) {
            <div class="result-box">
              <div class="kv">Resultado<span class="chip lg" [class]="rc(sim.result)" style="margin-top:4px">{{ sim.resultLabel }}</span></div>
              <div class="kv">Custo estimado<b>{{ money(sim.estimatedCost) }}</b></div>
              <div class="kv">Chamadas de bureau<b>{{ sim.bureauCalls.length }}</b></div>
              <div class="kv">Versões usadas<b class="small" style="font-weight:500">@for (r of resolved(); track r[0]) { <span>{{ r[0] }} {{ r[1] }}@if (!$last) { · } </span> }</b></div>
            </div>
            <div class="trace">
              @for (t of sim.trace; track $index) {
                <div class="trace-item" [class.note]="t.type === 'NOTE'" [class.stop]="t.type === 'STOP'">
                  <span class="n">{{ $index + 1 }}</span>
                  <div>
                    @if (t.type !== 'NOTE') { <b>{{ t.name }}</b> <span class="small muted">· {{ typeName(t.type) }}</span><br> }
                    <span class="small">{{ t.detail }}</span>
                    @if (t.extra?.contextRead?.length) {
                      <div class="ctx-read">Leu de políticas anteriores: @for (c of t.extra.contextRead; track $index) { <code>{{ c.field }}</code> = <b>{{ c.value }}</b>@if (!$last) { · } }</div>
                    }
                    @if (t.extra?.rules?.length) {
                      <div class="rules-mini">@for (r of t.extra.rules; track $index) { <span [class.hit]="r.hit">{{ r.hit ? '●' : '○' }} {{ r.ruleName }}@if (r.error) { (erro: {{ r.error }}) }</span>@if (!$last) { · } }</div>
                    }
                  </div>
                  @if (t.outcome && t.outcome !== '*') { <span class="chip" [class]="rc(t.outcome)">{{ t.outcomeLabel }}</span> }
                </div>
              }
            </div>
            @if (sim.policyResults?.length) {
              <div class="table-wrap">
                <table class="t">
                  <thead><tr><th>context.Policies (disponível para as políticas seguintes)</th><th>Result</th><th>DecidedBy</th><th>Passo</th></tr></thead>
                  <tbody>
                    @for (p of sim.policyResults; track p.key) {
                      <tr><td class="mono small">context.Policies.{{ p.key }}</td><td><span class="chip" [class]="rc(p.result)">{{ p.resultLabel }}</span></td><td class="small">{{ p.decidedBy || '(padrão)' }}</td><td class="small mono">{{ p.step }}</td></tr>
                    }
                  </tbody>
                </table>
              </div>
            }
            @if (sim.bureauCalls.length) {
              <div class="table-wrap">
                <table class="t">
                  <thead><tr><th>Bureau</th><th>Chamado por</th><th>Resultado</th><th>Timeout</th><th>Custo</th></tr></thead>
                  <tbody>
                    @for (c of sim.bureauCalls; track $index) {
                      <tr><td>{{ c.bureau }}@if (c.disabledReason) { <br><span class="small msg-err">desligado: {{ c.disabledReason }}</span> }</td><td class="small">{{ c.via }}</td>
                        <td><span class="chip" [class]="rc(c.outcome)">{{ c.outcomeLabel }}</span></td><td>{{ c.timeoutMs ? c.timeoutMs + ' ms' : '—' }}</td><td>{{ money(c.cost) }}</td></tr>
                    }
                  </tbody>
                </table>
              </div>
            }
          }
        </section>
      </div>

      <aside class="side-col">
        <app-history [versions]="data.versions" (rollback)="rollback($event)" note="Voltar cria uma versão nova com o conteúdo da escolhida e passa por 1 aprovação." />
        <section class="card tight stack-sm">
          <h2>Políticas neste workflow</h2>
          @for (s of policySteps(); track s.key) {
            <div class="small"><a [routerLink]="['/politicas', s.policyId]" style="font-weight:600">{{ policy(s.policyId)?.name }}</a>
              <span [class.msg-warn]="s.versionMode === 'PINNED'" [class.muted]="s.versionMode !== 'PINNED'">
                · {{ s.versionMode === 'PINNED' ? 'fixada na v' + pinnedNumber(s) : 'segue a publicada' }}</span></div>
          } @empty { <span class="small muted">Nenhuma.</span> }
        </section>
      </aside>
    </div>

    <div class="footer-actions">
      @if (data.inFlight?.status === 'DRAFT' && data.currentVersionNumber) { <button class="btn btn-danger" (click)="discard()">Excluir rascunho</button> }
      <button class="btn btn-outline" (click)="save()" [disabled]="readonly || saving">Salvar</button>
      <button class="btn btn-primary" (click)="submitting = true" [disabled]="readonly || saving">Enviar para aprovação</button>
    </div>
  </main>
  }


  @if (editing(); as s) {
    <app-modal [title]="(readonly ? 'Passo: ' : 'Configurar passo: ') + (s.name || s.key)" [wide]="true" (close)="closeStep()">
      <div class="stack step-modal">

              <p class="small muted" style="margin-top:-4px">{{ typeDesc(s.type) }}</p>
              <div class="grid-fields" style="grid-template-columns: 1fr 1fr auto">
                <label class="field">Nome do passo<input [(ngModel)]="s.name" (ngModelChange)="touch()" [disabled]="readonly"></label>
                <label class="field">Chave (usada nas ligações e nos logs)
                  <input [ngModel]="s.key" (change)="renameKey(s, $any($event.target).value)" [disabled]="readonly" class="mono"></label>
                <label class="check" style="align-self:end; padding-bottom:8px"><input type="checkbox" [ngModel]="s.isStart" (ngModelChange)="setStart(s, $event)" [disabled]="readonly"> Passo inicial</label>
              </div>
              <div class="msec">

              @switch (s.type) {
                @case ('POLICY') {
                  <label class="field">Política
                    <select [(ngModel)]="s.policyId" (ngModelChange)="onPolicyChange(s)" [disabled]="readonly">
                      <option [ngValue]="null">Escolha…</option>
                      @for (p of lookups.policies; track p.id) { <option [ngValue]="p.id">{{ p.name }}</option> }
                    </select></label>
                  @if (policy(s.policyId); as p) {
                    <div class="stack-sm">
                      <label class="check"><input type="radio" [name]="'vm-' + s.key" [checked]="s.versionMode !== 'PINNED'" (change)="setMode(s, 'FOLLOW_CURRENT')" [disabled]="readonly">
                        Seguir a versão publicada @if (p.currentVersionNumber) { (hoje v{{ p.currentVersionNumber }}) } @else { (ainda não publicada) }</label>
                      <label class="check"><input type="radio" [name]="'vm-' + s.key" [checked]="s.versionMode === 'PINNED'" (change)="setMode(s, 'PINNED')" [disabled]="readonly"> Fixar versão</label>
                      @if (s.versionMode === 'PINNED') {
                        <select class="inline-input" [(ngModel)]="s.pinnedVersionId" (ngModelChange)="onPolicyChange(s)" [disabled]="readonly" aria-label="Versão fixada">
                          @for (v of p.versions; track v.id) { <option [ngValue]="v.id">v{{ v.versionNumber }}</option> }
                        </select>
                        <span class="small msg-warn">Versão fixada não recebe publicações nem rollbacks da política.</span>
                      }
                    </div>
                    <a class="small" [routerLink]="['/politicas', p.id]">Abrir política</a>
                    <div class="hint">Depois de rodar, o resultado fica disponível para as próximas políticas e para a condição de parada:
                      <code>context.Policies.{{ ctxKey(p.name) }}.Result</code> e <code>.DecidedBy</code> (regra que decidiu).</div>
                    @for (b of policyBureaus(s); track b) {
                      <div class="bcfg">
                        <span class="sub">{{ bureauName(b) }}</span>
                        @if (bcfg(s, b); as c) {
                          <div class="row">
                            <label class="field">Timeout (ms)<input type="number" class="num" [(ngModel)]="c.timeoutMs" (ngModelChange)="touch()" [disabled]="readonly"></label>
                            <label class="check"><input type="checkbox" [(ngModel)]="c.cache" (ngModelChange)="touch()" [disabled]="readonly"> Cache</label>
                          </div>
                          <label class="field">Contingência (se falhar)
                            <select [(ngModel)]="c.fallbackBureauId" (ngModelChange)="touch()" [disabled]="readonly">
                              <option [ngValue]="null">Nenhuma</option>
                              @for (o of lookups.bureaus; track o.id) { @if (o.id !== b) { <option [ngValue]="o.id">{{ o.name }}</option> } }
                            </select></label>
                        }
                      </div>
                    }
                  }
                }
                @case ('BUREAU_CALL') {
                  <label class="field">Bureau
                    <select [ngModel]="s.bureau?.bureauId ?? null" (ngModelChange)="setBureau(s, $event)" [disabled]="readonly">
                      <option [ngValue]="null">Escolha…</option>
                      @for (b of lookups.bureaus; track b.id) { <option [ngValue]="b.id">{{ b.name }}</option> }
                    </select></label>
                  @if (s.bureau) {
                    <div class="row">
                      <label class="check"><input type="checkbox" [(ngModel)]="s.bureau.enabledTimeout" (ngModelChange)="touch()" [disabled]="readonly"> Timeout</label>
                      <input type="number" class="inline-input num" [(ngModel)]="s.bureau.timeout" (ngModelChange)="touch()" [disabled]="readonly || !s.bureau.enabledTimeout" aria-label="Timeout em ms"><span class="small muted">ms</span>
                    </div>
                    <div class="row">
                      <label class="check"><input type="checkbox" [(ngModel)]="s.bureau.enabledCache" (ngModelChange)="touch()" [disabled]="readonly"> Cache</label>
                      <input type="number" class="inline-input num" [(ngModel)]="s.bureau.cacheSeconds" (ngModelChange)="touch()" [disabled]="readonly || !s.bureau.enabledCache" aria-label="Cache em segundos"><span class="small muted">segundos</span>
                    </div>
                    <p class="small muted">A resposta fica disponível para os passos seguintes (ex.: uma política pode ler o que este bureau trouxe).</p>
                  }
                }
                @case ('END') {
                  <label class="field">Resultado final
                    <select [ngModel]="s.config?.result" (ngModelChange)="setCfg(s, 'result', $event)" [disabled]="readonly">
                      <option value="APPROVED">Aprovado</option><option value="REJECTED">Reprovado</option><option value="PENDING">Análise</option>
                      <option value="CONSOLIDATED">Consolidado (pior resultado das decisões)</option>
                    </select></label>
                  @if (s.config?.result === 'CONSOLIDATED') { <div class="hint">Junta tudo o que rodou neste workflow: se alguma política reprovou, encerra Reprovado; senão, se alguma pediu análise (ou deu erro), Análise; senão, Aprovado. Use com "qualquer outro resultado → próxima política" para rodar todas e decidir no fim.</div> }
                }
                @case ('JOIN') {
                  <label class="field">Como combinar os caminhos
                    <select [ngModel]="s.config?.mode ?? 'ALL'" (ngModelChange)="setCfg(s, 'mode', $event)" [disabled]="readonly">
                      <option value="ALL">Esperar todos (o pior resultado vence)</option>
                      <option value="ANY">O primeiro que reprovar encerra</option>
                    </select></label>
                }
                @case ('SUB_WORKFLOW') {
                  <label class="field">Workflow
                    <select [(ngModel)]="s.subWorkflowId" (ngModelChange)="touch()" [disabled]="readonly">
                      <option [ngValue]="null">Escolha…</option>
                      @for (w of otherWorkflows(); track w.id) { <option [ngValue]="w.id">{{ w.name }}</option> }
                    </select></label>
                  @if (workflow(s.subWorkflowId); as w) {
                    <label class="check"><input type="radio" [name]="'sm-' + s.key" [checked]="s.versionMode !== 'PINNED'" (change)="s.versionMode = 'FOLLOW_CURRENT'; touch()" [disabled]="readonly"> Seguir a versão publicada</label>
                    <label class="check"><input type="radio" [name]="'sm-' + s.key" [checked]="s.versionMode === 'PINNED'" (change)="s.versionMode = 'PINNED'; s.pinnedSubVersionId = s.pinnedSubVersionId ?? w.versions[0]?.id; touch()" [disabled]="readonly"> Fixar versão</label>
                    @if (s.versionMode === 'PINNED') {
                      <select class="inline-input" [(ngModel)]="s.pinnedSubVersionId" (ngModelChange)="touch()" [disabled]="readonly" aria-label="Versão fixada">
                        @for (v of w.versions; track v.id) { <option [ngValue]="v.id">v{{ v.versionNumber }}</option> }
                      </select>
                    }
                  }
                }
                @case ('REDIRECT') {
                  <div class="hint">Redirecionamento dentro de um fluxo. Para escolher a jornada de um parceiro, prefira a tela <a routerLink="/redirecionamentos">Redirecionamento de Workflows</a>.</div>
                  <app-route-list [config]="s.config" [workflows]="otherWorkflows()" [readonly]="readonly" (changed)="touch()" />
                }
                @case ('INPUT_VALIDATION') {
                  <span class="small muted">Confere a requisição antes de gastar com bureaus. Se alguma expressão for falsa, a saída é "Inválida".</span>
                  @for (v of s.inputValidations; track $index; let i = $index) {
                    <div class="iv-row">
                      <label class="field">Nome<input [(ngModel)]="v.name" (ngModelChange)="touch()" [disabled]="readonly"></label>
                      <div class="field">Expressão
                        <app-code [(value)]="v.expression" (valueChange)="touch()" [readonly]="readonly" language="rules" [singleLine]="true" [minHeight]="38"
                          [completions]="inputCompletions" [check]="checkInput" label="Expressão da validação" placeholder="Utils.IsCpf(input.Customer.Document)" /></div>
                      @if (!readonly) { <button class="btn-icon" (click)="s.inputValidations.splice(i, 1); touch()" aria-label="Remover validação">✕</button> }
                    </div>
                  } @empty { <span class="small muted">Nenhuma validação.</span> }
                  @if (!readonly) { <div><button class="btn-link" (click)="s.inputValidations.push({ name: '', expression: '' }); touch()">+ validação</button></div> }
                  <p class="small muted">Ctrl+Espaço lista os campos. Funções: <code>Utils.IsCpf(x)</code>, <code>Utils.IsCnpj(x)</code>, <code>Utils.AgeInDays(data)</code>, <code>Utils.InList(x, "A,B")</code>.</p>
                }
                @case ('MANUAL_ANALYSIS') { <span class="small muted">Envia para a fila do Condicional. Na simulação, o workflow para aqui com "Análise".</span> }
              }

              </div>
              <div class="stack-sm msec">
                <span class="sub">Saídas: para onde vai depois deste passo</span>
                @if (s.type === 'PARALLEL') {
                  @for (t of outgoing(s.key); track $index) {
                    <div class="out-row"><span>Caminho {{ $index + 1 }}</span>
                      <div class="row" style="gap:6px; flex-wrap:nowrap"><span style="flex:1">{{ stepName(t.to) }}</span>@if (!readonly) { <button class="btn-icon" (click)="removeTransition(t)" aria-label="Tirar caminho">✕</button> }</div></div>
                  }
                  @if (!readonly) {
                    <select class="inline-input" [ngModel]="null" (ngModelChange)="addParallel(s, $event)" aria-label="Incluir caminho">
                      <option [ngValue]="null">+ caminho em paralelo</option>
                      @for (o of targets(s); track o.key) { <option [ngValue]="o.key">{{ o.name || o.key }}</option> }
                    </select>
                  }
                } @else if (outcomes(s).length) {
                  @for (o of outcomes(s); track o) {
                    <div class="out-row"><span class="chip" [class]="rc(o)">{{ label[o] ?? o }}</span>
                      <select class="inline-input" [ngModel]="target(s.key, o)" (ngModelChange)="setTarget(s.key, o, $event)" [disabled]="readonly" [attr.aria-label]="'Saída ' + o">
                        <option [ngValue]="null">— encerra ({{ endLabel(o) }})</option>
                        @for (t of targets(s); track t.key) { <option [ngValue]="t.key">{{ t.name || t.key }}</option> }
                      </select></div>
                  }
                  <div class="out-row"><span class="chip blue">Qualquer outro</span>
                    <select class="inline-input" [ngModel]="target(s.key, '*')" (ngModelChange)="setTarget(s.key, '*', $event)" [disabled]="readonly" aria-label="Qualquer outro resultado">
                      <option [ngValue]="null">— (sem ligação)</option>
                      @for (t of targets(s); track t.key) { <option [ngValue]="t.key">{{ t.name || t.key }}</option> }
                    </select></div>
                  <span class="small muted">"Qualquer outro" vale para os resultados sem ligação própria. Ex.: política 01 → qualquer resultado → política 02; quem encerra antes é a <b>condição de parada</b>.</span>
                } @else { <span class="small muted">Este passo encerra o fluxo.</span> }
              </div>
      </div>
      <div class="footer-actions">
        @if (!readonly) { <button class="btn btn-danger" (click)="removeStep(s)">Remover passo</button> }
        <span class="spacer"></span>
        <button class="btn btn-primary" (click)="closeStep()">Concluir</button>
      </div>
    </app-modal>
  }
  @if (submitting) {
    <app-modal title="Enviar para aprovação" (close)="submitting = false">
      <p class="small muted">Salva o rascunho, valida o fluxo e abre o pedido. Precisa de 1 aprovação; quem envia não aprova.</p>
      <label class="field">Justificativa<input [(ngModel)]="d.changeNote" placeholder="O que muda e por quê"></label>
      <div class="footer-actions"><button class="btn btn-ghost" (click)="submitting = false">Cancelar</button><button class="btn btn-primary" (click)="submit()">Enviar</button></div>
    </app-modal>
  }
  `
})
export class WorkflowEditComponent implements OnInit {
  @Input() id!: string;
  private api = inject(ApiService);
  private toast = inject(ToastService);
  private router = inject(Router);

  data: any; d: any; lookups: any; stepTypes: any[] = [];
  dirty = false; saving = false; submitting = false; simulating = false;
  view: 'list' | 'visual' | 'code' = 'visual';
  selectedKey: string | null = null;
  codeText = '';
  problems: string[] = []; warnings: string[] = [];
  simInput = pretty(SAMPLE_INPUT);
  simVersion: number | null = null;
  overrides: Record<number, { outcome: string; text: string }> = {};
  sim: any; visited = new Set<string>();
  bureauOutcomes = BUREAU_OUTCOMES;
  label: Record<string, string | undefined> = RESULT_LABEL; rc = resultClass; cls = statusClass; date = fmtDate;
  stepModalKey: string | null = null;
  stopModes = STOP_MODES; stopExamples = STOP_EXAMPLES;
  stopCompletions: CodeCompletion[] = [...STOP_COMPLETIONS];
  inputCompletions: CodeCompletion[] = [];
  // validação ao vivo (CodeMirror) com o mesmo motor do Maestro
  checkStop = (code: string) => firstValueFrom(this.api.post<any>('/workflows/check-expression', { kind: 'STOP', expression: code }));
  checkInput = (code: string) => firstValueFrom(this.api.post<any>('/workflows/check-expression', { kind: 'ROUTE', expression: code }));

  get readonly() { return !!this.data?.inFlight && this.data.inFlight.status !== 'DRAFT'; }

  ngOnInit() {
    this.api.lookups(true).subscribe(l => { this.lookups = l; this.stepTypes = l.stepTypes; this.load(); });
    this.api.get<any[]>('/fields').subscribe(f => {
      this.inputCompletions = fieldCompletions(f.filter(x => x.source === 'INPUT'));
      this.stopCompletions = [...STOP_COMPLETIONS, ...fieldCompletions(f.filter(x => x.source === 'INPUT' || x.source === 'POLICY_RESULT'))];
    });
  }

  load(keepSelection = false) {
    this.api.get(`/workflows/${this.id}`).subscribe(r => {
      if (r.kind === 'ROUTER') { this.router.navigate(['/redirecionamentos', r.id], { replaceUrl: true }); return; }
      this.data = r;
      const e = r.editing;
      this.d = {
        name: e.name, description: e.description, tags: e.tags, enabledReversion: e.enabledReversion, changeNote: '',
        syncSupport: e.syncSupport, maxSyncLatencyMs: e.maxSyncLatencyMs,
        stopCondition: { mode: 'NONE', expression: '', result: 'CONSOLIDATED', description: '', ...(e.stopCondition ?? {}) },
        steps: e.steps.map((s: any) => this.normalize(s)), transitions: e.transitions.map((t: any) => ({ ...t })),
      };
      this.autoLayout();
      if (!keepSelection || !this.d.steps.some((s: any) => s.key === this.selectedKey)) this.selectedKey = this.d.steps.find((s: any) => s.isStart)?.key ?? null;
      this.dirty = false;
      this.simVersion = r.currentVersionId ? null : r.inFlight?.id ?? null;
      this.problems = []; this.warnings = [];
      if (e.status === 'DRAFT') this.api.post(`/workflows/${this.id}/validate/${e.id}`).subscribe(v => { this.problems = v.errors; this.warnings = v.warnings; });
      this.codeText = this.toCode();
      this.fillOverrides();
    });
  }

  private normalize(s: any) {
    const config = s.config && typeof s.config === 'object' ? JSON.parse(JSON.stringify(s.config)) : {};
    const step: any = {
      key: s.key, name: s.name, type: s.type, isStart: !!s.isStart, policyId: s.policyId ?? null, versionMode: s.versionMode ?? 'FOLLOW_CURRENT',
      pinnedVersionId: s.pinnedVersionId ?? null, subWorkflowId: s.subWorkflowId ?? null, pinnedSubVersionId: s.pinnedSubVersionId ?? null,
      config, bureau: s.bureau ? { ...s.bureau } : null, inputValidations: (s.inputValidations ?? []).map((v: any) => ({ ...v })), x: s.x, y: s.y,
    };
    if (step.type === 'REDIRECT') { step.config.rules = step.config.rules ?? []; }
    if (step.type === 'POLICY') this.ensureBureauCfg(step);
    return step;
  }

  // passos sem posição (ex.: criados por código) ganham uma posição em cascata
  private autoLayout() {
    let y = 20;
    for (const s of this.d.steps) {
      if (s.x == null || s.y == null) { s.x = 40; s.y = y; }
      y = Math.max(y, s.y + 100);
    }
  }

  touch() { this.dirty = true; }
  nextVersion() { return Math.max(...this.data.versions.map((v: any) => v.versionNumber)) + 1; }
  setView(v: 'list' | 'visual' | 'code') {
    if (this.view === 'code' && v !== 'code' && this.codeText !== this.toCode()) {
      if (!confirm('O código foi alterado e não foi aplicado. Descartar?')) return;
    }
    if (v === 'code') this.codeText = this.toCode();
    this.view = v;
  }

  // ------------------------------------------------ modal do passo
  openStep(key: string) { this.selectedKey = key; this.stepModalKey = key; }
  closeStep() { this.stepModalKey = null; }
  editing() { return this.stepModalKey ? this.d.steps.find((s: any) => s.key === this.stepModalKey) ?? null : null; }
  // redirecionamento entre jornadas tem tela própria (Redirecionamento de Workflows)
  paletteTypes() { return this.stepTypes.filter(t => t.code !== 'REDIRECT'); }
  typeDesc(t: string) { return this.stepTypes.find(x => x.code === t)?.description ?? ''; }
  ctxKey(name: string) { const k = (name ?? '').trim().replace(/[^A-Za-z0-9_]/g, '_'); return /^\d/.test(k) ? '_' + k : k; }
  setStopMode(m: string) {
    this.d.stopCondition.mode = m;
    if (m === 'CUSTOM' && !this.d.stopCondition.expression) this.d.stopCondition.expression = 'run.Rejected >= 1 || run.Pending >= 3';
    this.touch();
  }

  // ------------------------------------------------ helpers de leitura
  typeName(t: string) { return t === 'STOP' ? 'Condição de parada' : this.stepTypes.find(x => x.code === t)?.name ?? t; }
  sel() { return this.d.steps.find((s: any) => s.key === this.selectedKey) ?? null; }
  stepName(key: string) { const s = this.d.steps.find((x: any) => x.key === key); return s ? (s.name || s.key) : key; }
  outgoing(key: string) { return this.d.transitions.filter((t: any) => t.from === key); }
  outcomes(s: any): string[] { return this.stepTypes.find(t => t.code === s.type)?.outcomes ?? []; }
  target(key: string, o: string) { return this.d.transitions.find((t: any) => t.from === key && t.result === o)?.to ?? null; }
  targets(s: any) { return this.d.steps.filter((x: any) => x.key !== s.key); }
  endLabel(o: string) {
    const r = o === 'APPROVED' || o === 'SUCCESS' || o === 'VALID' ? 'APPROVED' : o === 'REJECTED' || o === 'INVALID' ? 'REJECTED' : 'PENDING';
    return RESULT_LABEL[r] ?? r;
  }
  policy(id: number | null) { return id ? this.lookups.policies.find((p: any) => p.id === id) : null; }
  workflow(id: number | null) { return id ? this.lookups.workflows.find((w: any) => w.id === id) : null; }
  otherWorkflows() { return this.lookups.workflows.filter((w: any) => w.id !== +this.id); }
  bureauName(id: number) { return this.lookups?.bureaus.find((b: any) => b.id === id)?.name ?? `#${id}`; }
  pinnedNumber(s: any) { return this.policy(s.policyId)?.versions.find((v: any) => v.id === s.pinnedVersionId)?.versionNumber ?? '?'; }
  policySteps() { return this.d.steps.filter((s: any) => s.type === 'POLICY' && s.policyId); }
  ivStep() { return this.d.steps.find((s: any) => s.type === 'INPUT_VALIDATION') ?? null; }
  syncLabel(s: string) { return s === 'FULL' ? 'Pode rodar síncrono' : s === 'PARTIAL' ? 'Síncrono em parte (tem análise manual)' : s === 'NONE' ? 'Só assíncrono' : '—'; }
  syncClass(s: string) { return s === 'FULL' ? 'green' : s === 'PARTIAL' ? 'orange' : 'gray'; }

  summary(s: any): string {
    switch (s.type) {
      case 'POLICY': {
        const p = this.policy(s.policyId);
        if (!p) return 'Sem política';
        return p.name + (s.versionMode === 'PINNED' ? ` · fixada v${this.pinnedNumber(s)}` : ' · segue a publicada') +
          (this.policyBureaus(s).length ? ` · ${this.policyBureaus(s).map((b: number) => this.bureauName(b)).join(', ')}` : '');
      }
      case 'BUREAU_CALL': return s.bureau ? this.bureauName(s.bureau.bureauId) + (s.bureau.enabledTimeout ? ` · ${s.bureau.timeout} ms` : '') : 'Sem bureau';
      case 'END': return s.config?.result === 'CONSOLIDATED' ? 'Encerra com o pior resultado das decisões' : 'Encerra com ' + (RESULT_LABEL[s.config?.result] ?? '?');
      case 'JOIN': return (s.config?.mode ?? 'ALL') === 'ALL' ? 'Espera todos os caminhos' : 'Encerra no primeiro que reprovar';
      case 'PARALLEL': return `${this.outgoing(s.key).length} caminhos ao mesmo tempo`;
      case 'SUB_WORKFLOW': return this.workflow(s.subWorkflowId)?.name ?? 'Sem workflow';
      case 'REDIRECT': return `${s.config.rules?.length ?? 0} regra(s) · padrão ${this.workflow(s.config.defaultWorkflowId)?.name ?? '?'}`;
      case 'INPUT_VALIDATION': return `${s.inputValidations.length} validação(ões)`;
      case 'MANUAL_ANALYSIS': return 'Fila do Condicional';
      default: return '';
    }
  }

  // bureaus da política conforme a versão que o passo usa
  policyBureaus(s: any): number[] {
    const p = this.policy(s.policyId);
    if (!p) return [];
    if (s.versionMode === 'PINNED' && s.pinnedVersionId) return p.versionBureaus?.[String(s.pinnedVersionId)] ?? [];
    return p.bureauIds ?? [];
  }
  bcfg(s: any, b: number) { return s.config?.bureaus?.[String(b)] ?? null; }
  private ensureBureauCfg(s: any) {
    if (!this.lookups) return;
    s.config = s.config ?? {};
    s.config.bureaus = s.config.bureaus ?? {};
    for (const b of this.policyBureaus(s)) {
      const k = String(b);
      if (!s.config.bureaus[k]) s.config.bureaus[k] = { timeoutMs: 3000, timeUnit: 'Milissegundos', cache: false, fallbackBureauId: null };
    }
  }
  bureauRows() {
    const rows: any[] = [];
    for (const s of this.policySteps()) for (const b of this.policyBureaus(s)) { const cfg = this.bcfg(s, b); if (cfg) rows.push({ step: s, bureauId: b, cfg }); }
    return rows;
  }

  // ------------------------------------------------ edição
  onPolicyChange(s: any) {
    const p = this.policy(s.policyId);
    if (s.versionMode === 'PINNED' && p && !p.versions.some((v: any) => v.id === s.pinnedVersionId)) s.pinnedVersionId = p.versions[0]?.id ?? null;
    if (p && !s.name) s.name = p.name;
    this.ensureBureauCfg(s); this.fillOverrides(); this.touch();
  }
  setMode(s: any, m: string) {
    s.versionMode = m;
    if (m === 'PINNED' && !s.pinnedVersionId) s.pinnedVersionId = this.policy(s.policyId)?.currentVersionId ?? this.policy(s.policyId)?.versions[0]?.id ?? null;
    this.onPolicyChange(s);
  }
  setBureau(s: any, id: number | null) {
    s.bureau = id ? { bureauId: id, enabledCache: s.bureau?.enabledCache ?? false, cacheSeconds: s.bureau?.cacheSeconds ?? 3600, enabledTimeout: s.bureau?.enabledTimeout ?? true, timeout: s.bureau?.timeout ?? 3000, timeUnit: 'Milissegundos' } : null;
    if (id && !s.name) s.name = this.bureauName(id);
    this.fillOverrides(); this.touch();
  }
  setCfg(s: any, k: string, v: any) { s.config = { ...(s.config ?? {}), [k]: v }; this.touch(); }
  setStart(s: any, v: boolean) { for (const x of this.d.steps) x.isStart = false; s.isStart = v; this.touch(); }

  renameKey(s: any, raw: string) {
    const k = (raw || '').trim().toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/[^a-z0-9_]/g, '_');
    if (!k || k === s.key) return;
    if (this.d.steps.some((x: any) => x.key === k)) { this.toast.error('Já existe um passo com essa chave.'); return; }
    for (const t of this.d.transitions) { if (t.from === s.key) t.from = k; if (t.to === s.key) t.to = k; }
    if (this.selectedKey === s.key) this.selectedKey = k;
    s.key = k; this.touch();
  }

  setTarget(from: string, result: string, to: string | null) {
    this.d.transitions = this.d.transitions.filter((t: any) => !(t.from === from && t.result === result));
    if (to) this.d.transitions.push({ from, result, to });
    this.touch();
  }
  addParallel(s: any, to: string | null) {
    if (!to || this.d.transitions.some((t: any) => t.from === s.key && t.to === to)) return;
    this.d.transitions.push({ from: s.key, result: '*', to }); this.touch();
  }
  removeTransition(t: any) { this.d.transitions = this.d.transitions.filter((x: any) => x !== t); this.touch(); }
  addRedirect(s: any) { s.config.rules.push({ name: `Regra ${s.config.rules.length + 1}`, expression: '', workflowId: this.otherWorkflows()[0]?.id ?? null }); this.touch(); }

  private newKey(base: string) {
    let k = base, i = 2;
    while (this.d.steps.some((s: any) => s.key === k)) k = `${base}_${i++}`;
    return k;
  }

  addStep(type: string, opts: any = {}) {
    const base: Record<string, string> = { INPUT_VALIDATION: 'valida_entrada', POLICY: 'politica', BUREAU_CALL: 'bureau', PARALLEL: 'paralelo', JOIN: 'juncao',
      SUB_WORKFLOW: 'sub_workflow', REDIRECT: 'redireciona', MANUAL_ANALYSIS: 'analise_manual', END: 'fim' };
    const maxY = Math.max(0, ...this.d.steps.map((s: any) => s.y ?? 0));
    const s = this.normalize({
      key: this.newKey(opts.key ?? base[type] ?? 'passo'), name: opts.name ?? this.typeName(type), type, isStart: this.d.steps.length === 0,
      versionMode: 'FOLLOW_CURRENT', config: opts.config ?? (type === 'END' ? { result: 'APPROVED' } : type === 'JOIN' ? { mode: 'ALL' } :
        type === 'REDIRECT' ? { rules: [], defaultWorkflowId: this.otherWorkflows()[0]?.id ?? null } : {}),
      x: opts.x ?? 40, y: opts.y ?? maxY + 110,
    });
    if (type === 'POLICY') s.name = '';
    this.d.steps.push(s);
    this.selectedKey = s.key; this.touch();
    if (!opts.silent) this.stepModalKey = s.key;
    return s;
  }

  removeStep(s: any) {
    if (!confirm(`Remover o passo ${s.name || s.key}? As ligações dele também saem.`)) return;
    this.d.steps = this.d.steps.filter((x: any) => x !== s);
    this.d.transitions = this.d.transitions.filter((t: any) => t.from !== s.key && t.to !== s.key);
    this.selectedKey = null; this.stepModalKey = null; this.touch();
  }

  // ------------------------------------------------ exceções (análise manual)
  hasManual() { return this.d.steps.some((s: any) => s.type === 'MANUAL_ANALYSIS'); }
  private endStep(result: string) {
    return this.d.steps.find((s: any) => s.type === 'END' && s.config?.result === result)
      ?? this.addStep('END', { key: result === 'APPROVED' ? 'fim_aprovado' : result === 'REJECTED' ? 'fim_reprovado' : 'fim_analise',
        name: RESULT_LABEL[result], config: { result }, x: 520, silent: true });
  }
  toggleManual(on: boolean) {
    const keep = this.selectedKey;
    if (on) {
      const m = this.addStep('MANUAL_ANALYSIS', { name: 'Análise manual', x: 520, silent: true });
      const ok = this.endStep('APPROVED'), ko = this.endStep('REJECTED');
      this.d.transitions.push({ from: m.key, result: 'APPROVED', to: ok.key }, { from: m.key, result: 'REJECTED', to: ko.key });
      // quem caía em "Análise" (fim com Análise ou sem ligação) passa a ir para a fila
      const pendEnds = this.d.steps.filter((s: any) => s.type === 'END' && s.config?.result === 'PENDING').map((s: any) => s.key);
      for (const t of this.d.transitions) if (t.result === 'PENDING' && pendEnds.includes(t.to)) t.to = m.key;
      for (const s of this.d.steps) if (this.outcomes(s).includes('PENDING') && s.type !== 'MANUAL_ANALYSIS' && !this.target(s.key, 'PENDING')) this.d.transitions.push({ from: s.key, result: 'PENDING', to: m.key });
    } else {
      const ms = this.d.steps.filter((s: any) => s.type === 'MANUAL_ANALYSIS');
      if (!ms.length) return;
      const ko = this.endStep('REJECTED');
      const keys = ms.map((s: any) => s.key);
      for (const t of this.d.transitions) if (keys.includes(t.to)) t.to = ko.key;
      this.d.transitions = this.d.transitions.filter((t: any) => !keys.includes(t.from));
      this.d.steps = this.d.steps.filter((s: any) => !keys.includes(s.key));
    }
    this.selectedKey = this.d.steps.some((s: any) => s.key === keep) ? keep : null;
    this.touch();
  }

  // ------------------------------------------------ tags
  tags(): string[] { return (this.d.tags ?? '').split(',').map((t: string) => t.trim()).filter((t: string) => t); }
  addTag(el: HTMLInputElement) { const v = el.value.trim(); if (v) { this.d.tags = [...this.tags(), v].join(', '); el.value = ''; this.touch(); } }
  removeTag(t: string) { this.d.tags = this.tags().filter(x => x !== t).join(', '); this.touch(); }

  // ------------------------------------------------ código
  private stepInput(s: any) {
    return {
      key: s.key, name: s.name || null, type: s.type, isStart: s.isStart,
      policyId: s.type === 'POLICY' ? s.policyId : null, versionMode: s.type === 'POLICY' || s.type === 'SUB_WORKFLOW' ? s.versionMode : null,
      pinnedVersionId: s.type === 'POLICY' && s.versionMode === 'PINNED' ? s.pinnedVersionId : null,
      subWorkflowId: s.type === 'SUB_WORKFLOW' ? s.subWorkflowId : null,
      pinnedSubVersionId: s.type === 'SUB_WORKFLOW' && s.versionMode === 'PINNED' ? s.pinnedSubVersionId : null,
      config: s.config ?? {}, bureau: s.type === 'BUREAU_CALL' ? s.bureau : null,
      inputValidations: s.type === 'INPUT_VALIDATION' ? s.inputValidations : null, x: s.x, y: s.y,
    };
  }
  toCode() { return pretty({ steps: this.d.steps.map((s: any) => this.stepInput(s)), transitions: this.d.transitions }); }
  applyCode() {
    const p = tryParse(this.codeText);
    if (!p.ok || !p.value?.steps || !p.value?.transitions) { this.toast.error('JSON inválido: precisa de "steps" e "transitions". ' + (p.error ?? '')); return; }
    this.d.steps = p.value.steps.map((s: any) => this.normalize(s));
    this.d.transitions = p.value.transitions.map((t: any) => ({ from: t.from, result: t.result, to: t.to }));
    this.autoLayout(); this.fillOverrides(); this.touch();
    this.toast.ok('Código aplicado. Salve para validar.');
  }

  // ------------------------------------------------ gravação
  private body() {
    return {
      name: this.d.name, description: this.d.description, tags: this.d.tags, enabledReversion: !!this.d.enabledReversion,
      steps: this.d.steps.map((s: any) => this.stepInput(s)), transitions: this.d.transitions, changeNote: this.d.changeNote || null,
      stopCondition: this.d.stopCondition.mode === 'CUSTOM' ? this.d.stopCondition : { mode: this.d.stopCondition.mode },
    };
  }

  save(after?: () => void) {
    if (this.view === 'code' && this.codeText !== this.toCode()) { this.toast.error('Aplique ou descarte o código antes de salvar.'); return; }
    this.saving = true;
    this.api.put(`/workflows/${this.id}/draft`, this.body()).subscribe({
      next: (r: any) => {
        this.saving = false;
        this.api.lookups(true).subscribe(l => { this.lookups = l; });
        this.load(true);
        setTimeout(() => { this.problems = r.problems ?? []; this.warnings = r.warnings ?? []; }, 300);
        if (r.problems?.length) this.toast.show(`Rascunho v${r.versionNumber} salvo, mas há ${r.problems.length} problema(s) no fluxo.`, 'error');
        else if (!after) this.toast.ok(`Rascunho v${r.versionNumber} salvo.`);
        if (after) after();
      },
      error: () => this.saving = false,
    });
  }

  submit() {
    this.save(() => this.api.post(`/workflows/${this.id}/submit`, { justification: this.d.changeNote }).subscribe({
      next: (r: any) => { this.submitting = false; this.toast.ok('Pedido de aprovação aberto.'); this.router.navigate(['/aprovacoes', r.id]); },
    }));
  }

  discard() {
    if (!confirm('Excluir o rascunho e voltar para a versão publicada?')) return;
    this.api.delete(`/workflows/${this.id}/draft`).subscribe(() => { this.toast.ok('Rascunho excluído.'); this.load(); });
  }

  rollback(v: any) {
    const why = prompt(`Voltar ${this.data.name} para a v${v.versionNumber}? Motivo:`, `Voltar para a v${v.versionNumber}`);
    if (why === null) return;
    this.api.post(`/workflows/${this.id}/rollback/${v.id}`, { justification: why }).subscribe((r: any) => {
      this.toast.ok('Pedido de rollback aberto.');
      this.router.navigate(['/aprovacoes', r.id]);
    });
  }

  toggleEnabled(e: Event) {
    const on = (e.target as HTMLInputElement).checked;
    if (!confirm(on ? 'Ligar o workflow agora? Vale na hora, sem aprovação.' : 'Desligar o workflow agora? As requisições deixam de ser processadas.')) {
      (e.target as HTMLInputElement).checked = !on; return;
    }
    this.api.post(`/workflows/${this.id}/enabled`, { enabled: on }).subscribe(() => { this.data.enabled = on; this.toast.ok(on ? 'Workflow ligado.' : 'Workflow desligado.'); });
  }

  // ------------------------------------------------ simulação
  simBureaus(): number[] {
    const set = new Set<number>();
    for (const s of this.d.steps) {
      if (s.type === 'BUREAU_CALL' && s.bureau?.bureauId) set.add(s.bureau.bureauId);
      if (s.type === 'POLICY') for (const b of this.policyBureaus(s)) {
        set.add(b);
        const fb = this.bcfg(s, b)?.fallbackBureauId; if (fb) set.add(fb);
      }
    }
    return [...set].filter(b => this.overrides[b]);
  }
  private fillOverrides() {
    if (!this.lookups || !this.d) return;
    const ids = new Set<number>();
    for (const s of this.d.steps) {
      if (s.type === 'BUREAU_CALL' && s.bureau?.bureauId) ids.add(s.bureau.bureauId);
      if (s.type === 'POLICY') for (const b of this.policyBureaus(s)) { ids.add(b); const fb = this.bcfg(s, b)?.fallbackBureauId; if (fb) ids.add(fb); }
    }
    for (const b of ids) if (!this.overrides[b]) this.overrides[b] = { outcome: 'SUCCESS', text: pretty(this.lookups.bureaus.find((x: any) => x.id === b)?.sampleResponse ?? {}) };
  }
  resetSim() { this.overrides = {}; this.fillOverrides(); this.simInput = pretty(SAMPLE_INPUT); this.sim = null; this.visited = new Set(); }
  money(v: number) { return (v ?? 0).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' }); }
  callsOthers() { return this.d.steps.some((s: any) => s.type === 'SUB_WORKFLOW' || s.type === 'REDIRECT'); }
  resolved() { return Object.entries(this.sim?.resolvedVersions ?? {}); }

  simulate() {
    this.fillOverrides();
    const input = tryParse(this.simInput);
    if (!input.ok) { this.toast.error('Dados da requisição: JSON inválido.'); return; }
    const bureaus: any = {};
    for (const b of this.simBureaus()) {
      const o = this.overrides[b];
      const resp = tryParse(o.text);
      if (o.outcome === 'SUCCESS' && !resp.ok) { this.toast.error(`Resposta ${this.bureauName(b)}: JSON inválido.`); return; }
      bureaus[b] = { outcome: o.outcome, response: o.outcome === 'SUCCESS' ? resp.value : null };
    }
    this.simulating = true;
    this.api.post(`/workflows/${this.id}/simulate`, { input: input.value, bureaus, versionId: this.simVersion }).subscribe({
      next: r => {
        this.simulating = false; this.sim = r;
        this.visited = new Set(r.trace.filter((t: any) => t.stepKey).map((t: any) => t.stepKey));
      },
      error: () => this.simulating = false,
    });
  }
}
