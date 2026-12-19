using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Mozart.Api.Data;
using Mozart.Api.Infrastructure;
using Mozart.Api.Rules;

namespace Mozart.Api.Services;

public record BureauOverride(string? Outcome, JsonNode? Response);
public record SimulateInput(JsonNode? Input, Dictionary<string, BureauOverride>? Bureaus, int? VersionId);

// Simulador: roda o workflow aqui mesmo, como o Maestro faria (resolve versões,
// chama bureaus, aplica políticas, segue as ligações). Bureaus respondem com a
// resposta de exemplo publicada ou com o que a tela mandar (inclusive falhas).
public class WorkflowRunner
{
    private readonly MozartDbContext _db;
    private readonly WorkflowService _workflows;
    private readonly PolicyService _policies;
    private readonly FieldCatalog _fields;

    public WorkflowRunner(MozartDbContext db, WorkflowService workflows, PolicyService policies, FieldCatalog fields)
    {
        _db = db; _workflows = workflows; _policies = policies; _fields = fields;
    }

    private class Ctx
    {
        public JsonNode? Input;
        public Dictionary<string, BureauOverride> Overrides = new();
        public Dictionary<int, string?> Responses = new();     // bureauId -> resposta (null = falhou)
        public Dictionary<int, string> BureauOutcome = new();
        public List<JsonObject> Trace = new();
        public List<JsonObject> Calls = new();
        public Dictionary<string, string> Resolved = new();
        public int Steps;
        public decimal Cost;
        public JsonObject Context = new();                     // context.Policies.<Nome> (resultado das políticas que já rodaram)
    }

    // Uma execução de workflow (cada sub-workflow tem a sua): decisões tomadas e condição de parada
    private class Run
    {
        public string WorkflowName = "";
        public JsonNode? Stop;
        public List<string> Outcomes = new();
        public string? Stopped;
    }

    private record StepRun(string Outcome, string? Final);

    public async Task<object> SimulateAsync(int workflowId, SimulateInput input)
    {
        var w = await _db.Workflows.FindAsync(workflowId) ?? throw new DomainException("Workflow não encontrado.", 404);
        var versionId = input.VersionId ?? w.CurrentVersionId ?? throw new DomainException("O workflow ainda não tem versão publicada: escolha a versão para simular.");
        var ctx = new Ctx { Input = input.Input, Overrides = input.Bureaus ?? new(), Context = await _fields.ContextAsync() };
        if (!w.Enabled) ctx.Trace.Add(Note("Workflow desligado: em produção a requisição seria recusada. Simulando assim mesmo."));
        var final = await RunVersionAsync(versionId, ctx, 0, w.WorkflowName);
        return new
        {
            Result = final, ResultLabel = WorkflowService.OutcomeLabel(final),
            Trace = ctx.Trace, BureauCalls = ctx.Calls, ResolvedVersions = ctx.Resolved, EstimatedCost = Math.Round(ctx.Cost, 4),
            // o que ficou disponível em context.Policies para as políticas seguintes
            PolicyResults = (ctx.Context["Policies"] as JsonObject ?? new()).Where(kv => Json.Bool(kv.Value, "Executed"))
                .Select(kv => new { Key = kv.Key, Result = Json.Str(kv.Value, "Result"), ResultLabel = WorkflowService.OutcomeLabel(Json.Str(kv.Value, "Result")), DecidedBy = Json.Str(kv.Value, "DecidedBy"), Step = Json.Str(kv.Value, "Step") }),
        };
    }

    private static JsonObject Note(string text) => new() { ["type"] = "NOTE", ["detail"] = text };

    private async Task<string> RunVersionAsync(int versionId, Ctx ctx, int depth, string workflowName)
    {
        if (depth > 3) throw new DomainException("Sub-workflows aninhados demais (máximo 3).");
        var v = await _workflows.LoadVersion(versionId) ?? throw new DomainException("Versão do workflow não encontrada.");
        ctx.Resolved[$"workflow:{workflowName}"] = $"v{v.VersionNumber}";
        var types = (await _workflows.StepTypesAsync()).ToDictionary(t => t.VersionId, t => t.Code);
        var start = v.Steps.FirstOrDefault(s => s.IsStart) ?? throw new DomainException("O workflow não tem passo inicial.");
        var run = new Run { WorkflowName = workflowName, Stop = Json.Node(v.StopCondition) };
        var mode = Json.Str(run.Stop, "mode") ?? "NONE";
        if (mode != "NONE") ctx.Trace.Add(Note($"{workflowName} — condição de parada: {WorkflowService.StopLabel(run.Stop)}"));
        var (final, _) = await RunFromAsync(v, start, ctx, depth, types, stopAt: null, run);
        return final ?? "APPROVED";
    }

    // Depois de cada decisão: guarda o resultado e vê se a condição de parada manda encerrar
    private async Task<string?> DecisionAsync(Run run, Ctx ctx, Step s, string outcome, bool record = true)
    {
        // a junção só combina decisões já contadas nos caminhos: não conta de novo
        if (record) run.Outcomes.Add(outcome);
        var mode = Json.Str(run.Stop, "mode") ?? "NONE";
        string? result = null;
        string why = "";
        switch (mode)
        {
            case "FIRST_REJECT":
                if (outcome == "REJECTED") { result = "REJECTED"; why = "primeira reprovação"; }
                break;
            case "FIRST_REJECT_OR_PENDING":
                if (outcome is "REJECTED" or "PENDING") { result = outcome; why = outcome == "REJECTED" ? "primeira reprovação" : "primeira análise"; }
                break;
            case "CUSTOM":
                var expr = Json.Str(run.Stop, "expression") ?? "false";
                var parameters = WorkflowService.StopParameters(run.Outcomes, outcome, s.StepKey, ctx.Input, ctx.Context);
                var r = await RuleRunner.EvaluateAsync(new[] { new RuleToRun("stop", "stop", expr, null) }, parameters);
                if (r[0].Error != null) { ctx.Trace.Add(Note($"Condição de parada com erro ({r[0].Error}): ignorada")); break; }
                if (r[0].Hit)
                {
                    var res = Json.Str(run.Stop, "result") ?? "REJECTED";
                    result = res switch { "LAST" => outcome, "CONSOLIDATED" => WorkflowService.Consolidate(run.Outcomes), _ => res };
                    why = expr;
                }
                break;
        }
        if (result == null) return null;
        run.Stopped = result;
        ctx.Trace.Add(new JsonObject
        {
            ["stepKey"] = s.StepKey, ["name"] = "Condição de parada", ["type"] = "STOP", ["outcome"] = result, ["outcomeLabel"] = WorkflowService.OutcomeLabel(result),
            ["detail"] = $"Atingida depois de {s.Name ?? s.StepKey} ({why}): {run.WorkflowName} encerra com {WorkflowService.OutcomeLabel(result)} sem rodar os próximos passos. " +
                         $"Decisões até aqui: {run.Outcomes.Count(o => o == "APPROVED")} aprovada(s), {run.Outcomes.Count(o => o == "REJECTED")} reprovada(s), {run.Outcomes.Count(o => o == "PENDING")} em análise.",
        });
        return result;
    }

    // Anda pelo grafo a partir de um passo. Devolve o resultado final ou o JOIN em que parou.
    private async Task<(string? Final, Step? JoinReached)> RunFromAsync(WorkflowVersion v, Step step, Ctx ctx, int depth, Dictionary<int, string> types, HashSet<int>? stopAt, Run run)
    {
        var current = step;
        while (true)
        {
            if (++ctx.Steps > 200) throw new DomainException("O fluxo passou de 200 passos: verifique as ligações.");
            var code = types.GetValueOrDefault(current.StepTypeVersionId) ?? "?";
            if (code == "JOIN" && stopAt != null && stopAt.Contains(current.StepId)) return (null, current);

            StepRun sr;
            if (code == "PARALLEL")
            {
                sr = await ParallelAsync(v, current, ctx, depth, types, run);
                if (sr.Final != null) return (sr.Final, null);
                var join = v.Steps.First(s => s.StepId == int.Parse(sr.Outcome.Split(':')[1]));
                var joinOutcome = sr.Outcome.Split(':')[2];
                Trace(ctx, join, "JOIN", joinOutcome, "Junção dos caminhos paralelos");
                var stoppedJ = await DecisionAsync(run, ctx, join, joinOutcome, record: false);
                if (stoppedJ != null) return (stoppedJ, null);
                var nextJ = Next(v, join, joinOutcome);
                if (nextJ == null) return (EndFor(joinOutcome), null);
                current = nextJ;
                continue;
            }

            sr = code switch
            {
                "INPUT_VALIDATION" => await InputValidationAsync(v, current, ctx),
                "POLICY" => await PolicyAsync(current, ctx),
                "BUREAU_CALL" => await BureauStepAsync(v, current, ctx),
                "SUB_WORKFLOW" => await SubWorkflowAsync(current, ctx, depth),
                "REDIRECT" => await RedirectAsync(current, ctx, depth),
                "MANUAL_ANALYSIS" => Finish(ctx, current, "PENDING", "Enviado para análise manual (Condicional). A decisão do analista continua o fluxo."),
                "END" => EndStep(ctx, current, run),
                "JOIN" => Passthrough(ctx, current),
                _ => throw new DomainException($"Tipo de passo {code} não é simulado.")
            };
            if (sr.Final != null) return (sr.Final, null);
            if (code is "POLICY" or "SUB_WORKFLOW" or "REDIRECT")
            {
                var stopped = await DecisionAsync(run, ctx, current, sr.Outcome);
                if (stopped != null) return (stopped, null);
            }

            var next = Next(v, current, sr.Outcome);
            if (next == null)
            {
                var end = EndFor(sr.Outcome);
                if (end != sr.Outcome) ctx.Trace.Add(Note($"Sem ligação para {WorkflowService.OutcomeLabel(sr.Outcome)} em {current.Name ?? current.StepKey}: o workflow encerra com {WorkflowService.OutcomeLabel(end)}."));
                return (end, null);
            }
            current = next;
        }
    }

    // resultado sem ligação: os três resultados de política encerram com ele mesmo; o resto vira análise
    private static string EndFor(string outcome) => outcome switch
    {
        "APPROVED" or "REJECTED" or "PENDING" => outcome,
        "SUCCESS" or "VALID" => "APPROVED",
        "INVALID" => "REJECTED",
        _ => "PENDING"
    };

    private static Step? Next(WorkflowVersion v, Step from, string outcome)
    {
        var t = v.Transitions.FirstOrDefault(t => t.FromStepId == from.StepId && t.ActionResult == outcome)
             ?? v.Transitions.FirstOrDefault(t => t.FromStepId == from.StepId && t.ActionResult == "*");
        return t == null ? null : v.Steps.First(s => s.StepId == t.ToStepId);
    }

    private static void Trace(Ctx ctx, Step s, string type, string outcome, string? detail, JsonNode? extra = null)
    {
        var o = new JsonObject
        {
            ["stepKey"] = s.StepKey, ["name"] = s.Name ?? s.StepKey, ["type"] = type, ["outcome"] = outcome,
            ["outcomeLabel"] = WorkflowService.OutcomeLabel(outcome), ["detail"] = detail,
        };
        if (extra != null) o["extra"] = extra;
        ctx.Trace.Add(o);
    }

    private static StepRun Finish(Ctx ctx, Step s, string result, string detail)
    {
        Trace(ctx, s, s.StepKey, result, detail);
        ctx.Trace[^1]["type"] = result == "PENDING" && detail.StartsWith("Enviado") ? "MANUAL_ANALYSIS" : "END";
        return new StepRun(result, result);
    }

    // Fim "consolidado": o pior resultado entre as decisões deste workflow
    private static StepRun EndStep(Ctx ctx, Step s, Run run)
    {
        var result = Json.Str(Json.Node(s.Config), "result") ?? "APPROVED";
        if (result != "CONSOLIDATED") return Finish(ctx, s, result, "Fim do workflow");
        var final = WorkflowService.Consolidate(run.Outcomes);
        return Finish(ctx, s, final, $"Fim consolidado: {run.Outcomes.Count(o => o == "APPROVED")} aprovada(s), {run.Outcomes.Count(o => o == "REJECTED")} reprovada(s), " +
            $"{run.Outcomes.Count(o => o == "PENDING")} em análise, {run.Outcomes.Count(o => o is "ERROR" or "TIMEOUT" or "UNAVAILABLE")} com erro → vale o pior: {WorkflowService.OutcomeLabel(final)}");
    }

    private static StepRun Passthrough(Ctx ctx, Step s)
    {
        Trace(ctx, s, "JOIN", "APPROVED", "Junção sem paralelo: segue adiante");
        return new StepRun("APPROVED", null);
    }

    private async Task<StepRun> InputValidationAsync(WorkflowVersion v, Step s, Ctx ctx)
    {
        var rows = await _db.InputValidations.Where(i => i.StepId == s.StepId).OrderBy(i => i.PositionExecute).ToListAsync();
        if (rows.Count == 0) { Trace(ctx, s, "INPUT_VALIDATION", "VALID", "Sem regras de entrada"); return new StepRun("VALID", null); }
        var parameters = new Dictionary<string, object> { ["input"] = RuleRunner.ToExpando(ctx.Input?.ToJsonString()) };
        var results = await RuleRunner.EvaluateAsync(rows.Select(r => new RuleToRun(r.InputValidationId.ToString(), r.InputValidationName, r.Expression, "VALID")).ToList(), parameters);
        var failed = results.Where(r => !r.Hit).ToList();
        var outcome = failed.Count == 0 ? "VALID" : "INVALID";
        var detail = failed.Count == 0 ? $"{results.Count} regra(s) de entrada ok"
            : "Falhou: " + string.Join("; ", failed.Select(f => f.RuleName + (f.Error != null ? $" ({f.Error})" : "")));
        Trace(ctx, s, "INPUT_VALIDATION", outcome, detail);
        return new StepRun(outcome, null);
    }

    // Chama (simula) o bureau. Respeita a chave de emergência e o que a tela pediu.
    private async Task<string> CallBureauAsync(int bureauId, Ctx ctx, string via, int? timeoutMs)
    {
        if (ctx.BureauOutcome.TryGetValue(bureauId, out var already)) return already;
        var b = await _db.Bureaus.FindAsync(bureauId) ?? throw new DomainException("Bureau não encontrado.");
        var bv = b.CurrentVersionId.HasValue ? await _db.BureauVersions.FindAsync(b.CurrentVersionId.Value) : null;
        var cfg = BureauConfig.Parse(bv?.Config);
        ctx.Overrides.TryGetValue(bureauId.ToString(), out var ov);
        string outcome;
        string? response = null;
        if (!b.Enabled) outcome = "UNAVAILABLE";
        else if (bv == null) outcome = "ERROR";
        else
        {
            outcome = string.IsNullOrWhiteSpace(ov?.Outcome) ? "SUCCESS" : ov!.Outcome!.ToUpperInvariant();
            if (outcome == "SUCCESS") response = ov?.Response?.ToJsonString() ?? cfg.SampleResponse ?? "{}";
        }
        ctx.BureauOutcome[bureauId] = outcome;
        ctx.Responses[bureauId] = response;
        decimal cost = 0;
        if (outcome is "SUCCESS" or "NOT_FOUND")
        {
            var c = await _db.BureauCosts.Include(x => x.Tiers).Where(x => x.BureauId == bureauId && x.PartnerId == null && x.Status == VersionStatus.Published)
                .OrderByDescending(x => x.ValidFrom).FirstOrDefaultAsync();
            cost = c?.Tiers.OrderBy(t => t.FromCall).FirstOrDefault()?.UnitCost ?? 0;
            ctx.Cost += cost;
        }
        if (bv != null) ctx.Resolved[$"bureau:{b.Name}"] = $"v{bv.VersionNumber}";
        ctx.Calls.Add(new JsonObject
        {
            ["bureauId"] = bureauId, ["bureau"] = b.Name, ["outcome"] = outcome, ["outcomeLabel"] = WorkflowService.OutcomeLabel(outcome),
            ["via"] = via, ["timeoutMs"] = timeoutMs ?? bv?.DefaultTimeoutMs, ["cost"] = cost, ["disabledReason"] = b.Enabled ? null : b.DisabledReason,
        });
        return outcome;
    }

    private async Task<StepRun> BureauStepAsync(WorkflowVersion v, Step s, Ctx ctx)
    {
        var cb = await _db.ConfigurationBureaus.FirstOrDefaultAsync(c => c.StepId == s.StepId) ?? throw new DomainException($"{s.StepKey}: bureau não configurado.");
        var outcome = await CallBureauAsync(cb.BureauId, ctx, s.Name ?? s.StepKey, cb.EnabledTimeout ? cb.TimeStampTimeout : null);
        var name = (await _db.Bureaus.FindAsync(cb.BureauId))!.Name;
        Trace(ctx, s, "BUREAU_CALL", outcome, $"{name}: {WorkflowService.OutcomeLabel(outcome)}");
        return new StepRun(outcome, null);
    }

    private async Task<StepRun> PolicyAsync(Step s, Ctx ctx)
    {
        var p = await _db.Policies.FindAsync(s.PolicyId) ?? throw new DomainException($"{s.StepKey}: política não encontrada.");
        var versionId = s.VersionMode == "PINNED" ? s.PolicyVersionId!.Value : p.CurrentVersionId ?? throw new DomainException($"A política {p.PolicyName} não tem versão publicada.");
        var pv = await _db.PolicyVersions.Include(x => x.BureauRows).FirstAsync(x => x.Id == versionId);
        ctx.Resolved[$"política:{p.PolicyName}"] = $"v{pv.VersionNumber}" + (s.VersionMode == "PINNED" ? " (fixada)" : "");

        // bureaus da política: chama os que ainda não foram consultados (com timeout/cache do workflow)
        var pcfg = Json.Node(s.Config)?["bureaus"] as JsonObject;
        var failed = new List<string>();
        foreach (var br in pv.BureauRows)
        {
            var bcfg = pcfg?[br.BureauId.ToString()];
            var outcome = await CallBureauAsync(br.BureauId, ctx, $"política {p.PolicyName}", Json.Int(bcfg, "timeoutMs"));
            if (outcome != "SUCCESS")
            {
                // contingência configurada no workflow: chama outro bureau no lugar
                var fallback = Json.Int(bcfg, "fallbackBureauId");
                if (fallback.HasValue)
                {
                    var fo = await CallBureauAsync(fallback.Value, ctx, $"contingência de {(await _db.Bureaus.FindAsync(br.BureauId))!.Name}", null);
                    if (fo == "SUCCESS")
                    {
                        ctx.Responses[br.BureauId] = ctx.Responses[fallback.Value];
                        continue;
                    }
                }
                failed.Add((await _db.Bureaus.FindAsync(br.BureauId))!.Name + ": " + WorkflowService.OutcomeLabel(outcome));
            }
        }
        var responses = pv.BureauRows.ToDictionary(b => b.BureauId, b => ctx.Responses.GetValueOrDefault(b.BureauId));
        // o que esta política lê das anteriores (context.Policies.X)
        var (o, full) = await _policies.EvaluateVersionAsync(versionId, ctx.Input, responses, useSamples: false, context: ctx.Context);
        var reads = full.RuleRows.SelectMany(r => System.Text.RegularExpressions.Regex.Matches(r.Expression ?? "", @"context\.Policies\.(\w+)\.(\w+)").Select(m => (P: m.Groups[1].Value, F: m.Groups[2].Value)))
            .Distinct().ToList();
        var result = o.Result;
        var detail = o.DecidedBy != null ? $"Regra atingida: {o.DecidedBy}" : "Nenhuma regra atingida: resultado padrão";
        if (failed.Count > 0 && o.DecidedBy == null)
        {
            result = "ERROR";
            detail = "Bureau sem resposta (" + string.Join(", ", failed) + "): a política não pôde decidir";
        }
        var rules = new JsonArray(o.Rules.Select(r => (JsonNode)new JsonObject
        {
            ["ruleName"] = r.RuleName, ["hit"] = r.Hit, ["result"] = PolicyService.ResultLabel(r.SuccessEvent), ["error"] = r.Error
        }).ToArray());
        var extra = new JsonObject { ["rules"] = rules };
        if (reads.Count > 0)
            extra["contextRead"] = new JsonArray(reads.Select(x => (JsonNode)new JsonObject
            {
                ["field"] = $"context.Policies.{x.P}.{x.F}",
                ["value"] = ctx.Context["Policies"]?[x.P]?[x.F]?.ToJsonString().Trim('"'),
            }).ToArray());
        Trace(ctx, s, "POLICY", result, $"{p.PolicyName} v{pv.VersionNumber}: {detail}", extra);
        // disponível para as próximas políticas (e para a condição de parada)
        if (ctx.Context["Policies"] is JsonObject pol)
            pol[FieldCatalog.PolicyKey(p.PolicyName)] = new JsonObject { ["Result"] = result, ["DecidedBy"] = o.DecidedBy ?? "", ["Executed"] = true, ["Step"] = s.StepKey };
        return new StepRun(result, null);
    }

    private async Task<StepRun> SubWorkflowAsync(Step s, Ctx ctx, int depth)
    {
        var w = await _db.Workflows.FindAsync(s.SubWorkflowId) ?? throw new DomainException($"{s.StepKey}: sub-workflow não encontrado.");
        var vid = s.VersionMode == "PINNED" ? s.SubWorkflowVersionId!.Value : w.CurrentVersionId ?? throw new DomainException($"{w.WorkflowName} não tem versão publicada.");
        ctx.Trace.Add(Note($"Entrando no sub-workflow {w.WorkflowName}"));
        var r = await RunVersionAsync(vid, ctx, depth + 1, w.WorkflowName);
        Trace(ctx, s, "SUB_WORKFLOW", r, $"{w.WorkflowName} terminou em {WorkflowService.OutcomeLabel(r)}");
        return new StepRun(r, null);
    }

    // Redirecionamento de workflows: a primeira regra verdadeira escolhe o workflow
    private async Task<StepRun> RedirectAsync(Step s, Ctx ctx, int depth)
    {
        var cfg = Json.Node(s.Config);
        var rules = cfg?["rules"]?.AsArray() ?? new JsonArray();
        var list = rules.Select((r, i) => new RuleToRun(i.ToString(), Json.Str(r, "name") ?? $"Regra {i + 1}", Json.Str(r, "expression") ?? "false", Json.Int(r, "workflowId")?.ToString())).ToList();
        var parameters = new Dictionary<string, object> { ["input"] = RuleRunner.ToExpando(ctx.Input?.ToJsonString()) };
        var outcomes = list.Count == 0 ? new() : await RuleRunner.EvaluateAsync(list, parameters);
        var hit = outcomes.FirstOrDefault(o => o.Hit);
        var targetId = hit != null ? int.Parse(hit.SuccessEvent!) : Json.Int(cfg, "defaultWorkflowId") ?? throw new DomainException($"{s.StepKey}: sem workflow padrão.");
        var w = await _db.Workflows.FindAsync(targetId) ?? throw new DomainException("Workflow de destino não encontrado.");
        ctx.Trace.Add(Note(hit != null ? $"Redirecionado para {w.WorkflowName} pela regra {hit.RuleName}" : $"Nenhuma regra de redirecionamento: segue no padrão {w.WorkflowName}"));
        var r = await RunVersionAsync(w.CurrentVersionId ?? throw new DomainException($"{w.WorkflowName} não tem versão publicada."), ctx, depth + 1, w.WorkflowName);
        Trace(ctx, s, "REDIRECT", r, $"{w.WorkflowName} terminou em {WorkflowService.OutcomeLabel(r)}");
        return new StepRun(r, null);
    }

    // Paralelo: roda cada caminho até a junção e combina (ALL: qualquer reprovação reprova; ANY: o primeiro que aprovar)
    private async Task<StepRun> ParallelAsync(WorkflowVersion v, Step s, Ctx ctx, int depth, Dictionary<int, string> types, Run run)
    {
        var branches = v.Transitions.Where(t => t.FromStepId == s.StepId).Select(t => v.Steps.First(x => x.StepId == t.ToStepId)).ToList();
        var joins = v.Steps.Where(x => types.GetValueOrDefault(x.StepTypeVersionId) == "JOIN").Select(x => x.StepId).ToHashSet();
        Trace(ctx, s, "PARALLEL", "*", $"{branches.Count} caminhos em paralelo: {string.Join(", ", branches.Select(b => b.Name ?? b.StepKey))}");
        var results = new List<string>();
        Step? join = null;
        foreach (var b in branches)
        {
            var (final, reached) = await RunFromAsync(v, b, ctx, depth, types, joins, run);
            if (run.Stopped != null) return new StepRun("", run.Stopped);
            if (reached != null) { join ??= reached; results.Add(ctx.Trace.LastOrDefault(t => t["outcome"] != null)?["outcome"]?.GetValue<string>() ?? "APPROVED"); }
            else if (final != null) results.Add(final);
        }
        if (join == null) return new StepRun("", results.Contains("REJECTED") ? "REJECTED" : results.Contains("PENDING") ? "PENDING" : "APPROVED");
        var mode = Json.Str(Json.Node(join.Config), "mode") ?? "ALL";
        string combined = mode == "ANY"
            ? (results.Any(r => r is "APPROVED" or "SUCCESS" or "VALID") ? "APPROVED" : results.Contains("PENDING") ? "PENDING" : "REJECTED")
            : (results.Contains("REJECTED") || results.Contains("INVALID") ? "REJECTED" : results.Any(r => r is "PENDING" or "ERROR" or "TIMEOUT" or "UNAVAILABLE") ? "PENDING" : "APPROVED");
        return new StepRun($"JOIN:{join.StepId}:{combined}", null);
    }
}
