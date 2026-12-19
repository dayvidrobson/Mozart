using System.Dynamic;
using System.Text.RegularExpressions;

namespace Mozart.Api.Rules;

public record CompileResult(bool Ok, string? Expression, List<string> Errors, List<string> Warnings, List<string> FieldsUsed);

// Valida uma regra antes de salvar: gera a expressão (construtor), compila no
// RulesEngine com dados sintéticos e lista os campos lidos.
public static class RuleCompiler
{
    public static async Task<CompileResult> CompileAsync(
        string authoringMode, string? expression, ConditionNode? tree,
        IReadOnlyDictionary<string, FieldRef> fields,
        IReadOnlyDictionary<string, string?> parameterSamples)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        string? expr = expression;

        if (authoringMode == "BUILDER")
        {
            if (tree == null) return new(false, null, new() { "A regra não tem condições." }, warnings, new());
            try { expr = ExpressionBuilder.Build(tree, fields); }
            catch (ExpressionBuildException ex) { return new(false, null, new() { ex.Message }, warnings, new()); }
        }

        if (string.IsNullOrWhiteSpace(expr)) return new(false, expr, new() { "A expressão está vazia." }, warnings, new());

        var used = FieldsUsed(expr, fields);
        var unknownParams = UnknownParameters(expr, fields, parameterSamples.Keys);
        foreach (var p in unknownParams) warnings.Add($"\"{p}\" não é uma fonte de dados desta política (bureau não vinculado ou nome errado).");

        foreach (var p in UnknownFields(expr, fields)) warnings.Add($"{p} não é um campo cadastrado.");

        var parameters = BuildSamples(fields, parameterSamples);
        var outcome = await RuleRunner.EvaluateAsync(new[] { new RuleToRun("check", "check", expr, null) }, parameters);
        var err = outcome[0].Error;
        if (err != null) errors.Add(err);

        if (used.Count == 0 && errors.Count == 0) warnings.Add("A regra não lê nenhum campo cadastrado: confira se é isso mesmo.");
        return new(errors.Count == 0, expr, errors, warnings, used);
    }

    // Objetos de exemplo: resposta de exemplo do bureau + todo campo cadastrado com valor do tipo
    public static Dictionary<string, object> BuildSamples(IReadOnlyDictionary<string, FieldRef> fields, IReadOnlyDictionary<string, string?> parameterSamples)
    {
        var result = new Dictionary<string, object>();
        foreach (var (param, sample) in parameterSamples)
            result[param] = RuleRunner.ToExpando(sample);
        foreach (var f in fields.Values)
        {
            if (!result.TryGetValue(f.RuleParameterName, out var obj)) result[f.RuleParameterName] = obj = new ExpandoObject();
            SetIfMissing((ExpandoObject)obj, f.JsonNameField, Sample(f.Type));
        }
        return result;
    }

    private static object Sample(int type) => type switch
    {
        FieldTypes.Number => 0L,
        FieldTypes.Boolean => false,
        FieldTypes.List => new List<object> { "" },
        _ => ""
    };

    public static void SetIfMissing(ExpandoObject root, string path, object value)
    {
        var parts = path.Split('.');
        IDictionary<string, object?> cur = root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (!cur.TryGetValue(parts[i], out var next) || next is not ExpandoObject)
                cur[parts[i]] = next = new ExpandoObject();
            cur = (ExpandoObject)next!;
        }
        if (!cur.ContainsKey(parts[^1])) cur[parts[^1]] = value;
    }

    private static readonly Regex PathRx = new(@"(?<![\w.""])([A-Za-z_][\w]*)((?:\.[A-Za-z_][\w]*)+)", RegexOptions.Compiled);

    public static List<string> FieldsUsed(string expr, IReadOnlyDictionary<string, FieldRef> fields)
    {
        var byPath = fields.Values.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().FieldKey, StringComparer.OrdinalIgnoreCase);
        var used = new List<string>();
        foreach (Match m in PathRx.Matches(StripStrings(expr)))
        {
            // tenta o caminho inteiro e vai encurtando (ex.: emailage.Country.Contains)
            var parts = (m.Groups[1].Value + m.Groups[2].Value).Split('.');
            for (var n = parts.Length; n >= 2; n--)
            {
                var p = string.Join('.', parts.Take(n));
                if (byPath.TryGetValue(p, out var key)) { if (!used.Contains(key)) used.Add(key); break; }
            }
        }
        return used;
    }

    private static IEnumerable<string> UnknownFields(string expr, IReadOnlyDictionary<string, FieldRef> fields)
    {
        var paths = fields.Values.Select(f => f.Path).ToList();
        var parameters = fields.Values.Select(f => f.RuleParameterName).ToHashSet();
        var methods = new HashSet<string> { "Contains", "StartsWith", "EndsWith", "Length", "Count", "ToLower", "ToUpper", "Trim", "Any", "Equals" };
        foreach (Match m in PathRx.Matches(StripStrings(expr)))
        {
            if (!parameters.Contains(m.Groups[1].Value)) continue;
            var parts = (m.Groups[1].Value + m.Groups[2].Value).Split('.').TakeWhile(p => !methods.Contains(p)).ToArray();
            var full = string.Join('.', parts);
            if (parts.Length >= 2 && !paths.Any(p => p.Equals(full, StringComparison.OrdinalIgnoreCase) || p.StartsWith(full + ".", StringComparison.OrdinalIgnoreCase)))
                yield return full;
        }
    }

    private static IEnumerable<string> UnknownParameters(string expr, IReadOnlyDictionary<string, FieldRef> fields, IEnumerable<string> extra)
    {
        var known = new HashSet<string>(fields.Values.Select(f => f.RuleParameterName).Concat(extra), StringComparer.Ordinal) { "Utils" };
        return PathRx.Matches(StripStrings(expr)).Select(m => m.Groups[1].Value)
            .Where(p => !known.Contains(p)).Distinct();
    }

    private static string StripStrings(string s) => Regex.Replace(s, "\"(?:\\\\.|[^\"\\\\])*\"", "\"\"");
}
