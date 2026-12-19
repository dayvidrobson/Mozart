using System.Dynamic;
using System.Text.Json;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using RulesEngine.Models;
using RE = RulesEngine.RulesEngine;

namespace Mozart.Api.Rules;

public record RuleToRun(string RuleKey, string RuleName, string Expression, string? SuccessEvent, bool Enabled = true);

public record RuleOutcome(string RuleKey, string RuleName, bool Hit, string? SuccessEvent, string? Error);

public record PolicyOutcome(string Result, string? DecidedBy, List<RuleOutcome> Rules);

// Resultados possíveis de uma política (mesmos valores das transições do workflow)
public static class RuleResults
{
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Pending = "PENDING";
    public static readonly string[] All = { Approved, Rejected, Pending };
}

// Executa regras no Microsoft RulesEngine. O motor fica só no back: a tela não escolhe.
public static class RuleRunner
{
    private static readonly ReSettings Settings = new() { CustomTypes = new[] { typeof(Utils) } };

    public static ExpandoObject ToExpando(JsonElement? json)
    {
        if (json is null || json.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return new ExpandoObject();
        return JsonConvert.DeserializeObject<ExpandoObject>(json.Value.GetRawText(), new ExpandoObjectConverter()) ?? new ExpandoObject();
    }

    public static ExpandoObject ToExpando(string? json) =>
        string.IsNullOrWhiteSpace(json) ? new ExpandoObject()
            : JsonConvert.DeserializeObject<ExpandoObject>(json, new ExpandoObjectConverter()) ?? new ExpandoObject();

    // Roda as regras na ordem. Regra "atingida" (expressão verdadeira) decide o resultado
    // com o seu SuccessEvent; a primeira atingida vence. Nenhuma atingida = DefaultResult.
    public static async Task<PolicyOutcome> RunPolicyAsync(IEnumerable<RuleToRun> rules, string defaultResult, IDictionary<string, object> parameters)
    {
        var list = rules.Where(r => r.Enabled).ToList();
        var outcomes = await EvaluateAsync(list, parameters);
        var first = outcomes.FirstOrDefault(o => o.Hit);
        return new PolicyOutcome(first?.SuccessEvent ?? defaultResult, first?.RuleName, outcomes);
    }

    public static async Task<List<RuleOutcome>> EvaluateAsync(IReadOnlyList<RuleToRun> rules, IDictionary<string, object> parameters)
    {
        if (rules.Count == 0) return new();
        var workflow = new RulesEngine.Models.Workflow
        {
            WorkflowName = "policy",
            Rules = rules.Select((r, i) => new RulesEngine.Models.Rule
            {
                RuleName = $"{i:D4}_{r.RuleKey}",
                Expression = string.IsNullOrWhiteSpace(r.Expression) ? "false" : r.Expression,
                SuccessEvent = r.SuccessEvent,
                RuleExpressionType = RuleExpressionType.LambdaExpression,
            }).ToList()
        };
        var engine = new RE(new[] { workflow }, Settings);
        var ruleParams = parameters.Select(p => new RuleParameter(p.Key, p.Value)).ToArray();
        var results = await engine.ExecuteAllRulesAsync("policy", ruleParams);
        return results.Select((res, i) => new RuleOutcome(
            rules[i].RuleKey, rules[i].RuleName,
            res.IsSuccess,
            rules[i].SuccessEvent,
            string.IsNullOrEmpty(res.ExceptionMessage) ? null : Clean(res.ExceptionMessage))).ToList();
    }

    // Mensagem do RulesEngine sem o prefixo técnico
    private static string Clean(string msg)
    {
        var idx = msg.IndexOf("Exception while parsing expression", StringComparison.Ordinal);
        var m = idx >= 0 ? msg[(idx + "Exception while parsing expression".Length)..].Trim(' ', '`', '-', ':') : msg;
        var tick = m.LastIndexOf("` - ", StringComparison.Ordinal);
        if (tick >= 0) m = m[(tick + 4)..];
        m = m.Replace("Error while compiling rule", "Erro ao compilar a regra")
             .Replace("Expression expected", "faltou uma expressão (operador sem valor?)")
             .Replace("Unknown identifier", "Nome desconhecido")
             .Replace("is not defined for the types", "não vale para os tipos");
        return m.Trim();
    }
}

// Funções extras disponíveis nas regras em código (Utils.IsCpf(...) etc.)
public static class Utils
{
    public static bool IsCpf(string? s) => !string.IsNullOrEmpty(s) && new string(s.Where(char.IsDigit).ToArray()).Length == 11;
    public static bool IsCnpj(string? s) => !string.IsNullOrEmpty(s) && new string(s.Where(char.IsDigit).ToArray()).Length == 14;
    public static int AgeInDays(string? isoDate) => DateTime.TryParse(isoDate, out var d) ? (int)(DateTime.UtcNow - d).TotalDays : -1;
    public static bool InList(string? value, string csv) => value != null && csv.Split(',').Select(x => x.Trim()).Contains(value);
}
