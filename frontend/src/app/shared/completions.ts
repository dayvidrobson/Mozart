import { CodeCompletion } from './code-editor.component';

// Campos do catálogo viram sugestões do autocomplete do CodeMirror
export function fieldCompletions(fields: any[]): CodeCompletion[] {
  return (fields ?? []).map(f => ({
    label: f.path, type: 'property',
    detail: `${f.typeLabel} · ${sourceLabel(f)}`,
    info: [f.name, f.description].filter(x => x).join(' — '),
  }));
}

export function sourceLabel(f: any): string {
  return f.source === 'BUREAU' ? `bureau ${f.bureauName}` : f.source === 'INPUT' ? 'entrada' : f.source === 'POLICY_RESULT' ? 'resultado de política' : 'contexto';
}

export function fieldGroupName(f: any): string {
  return f.source === 'BUREAU' ? `Validador ${f.bureauName}` : f.source === 'INPUT' ? 'Inputs (dados recebidos)'
    : f.source === 'POLICY_RESULT' ? 'Resultado de outras políticas' : 'Contexto';
}

// Objeto "run" da condição de parada
export const STOP_COMPLETIONS: CodeCompletion[] = [
  { label: 'run.Rejected', detail: 'Número', info: 'Quantas decisões reprovaram até agora neste workflow', type: 'property' },
  { label: 'run.Pending', detail: 'Número', info: 'Quantas decisões pediram análise', type: 'property' },
  { label: 'run.Approved', detail: 'Número', info: 'Quantas decisões aprovaram', type: 'property' },
  { label: 'run.Errors', detail: 'Número', info: 'Quantas decisões deram erro (bureau sem resposta)', type: 'property' },
  { label: 'run.Executed', detail: 'Número', info: 'Quantas decisões já rodaram', type: 'property' },
  { label: 'run.Last', detail: 'Texto', info: 'Resultado da decisão que acabou de rodar: APPROVED, REJECTED, PENDING, ERROR', type: 'property' },
  { label: 'run.LastStep', detail: 'Texto', info: 'Chave do passo que acabou de rodar (ex.: p02_blacklist)', type: 'property' },
];
