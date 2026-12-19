using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mozart.Api.Rules;

// Tipos de campo (mesmo enum de BureauInputs.Type)
public static class FieldTypes
{
    public const int Text = 1;
    public const int Number = 2;
    public const int Boolean = 3;
    public const int List = 4;
    public const int Date = 5;

    public static string Label(int t) => t switch
    {
        Number => "Número", Boolean => "Booleano", List => "Lista", Date => "Data", _ => "Texto"
    };
}

// O que o construtor edita. Gravado em Rules.ConditionTree.
//   { "type": "group", "op": "AND", "children": [ ... ] }
//   { "type": "condition", "field": "bureau.emailage.Country", "operator": "eq", "value": "MZ" }
public class ConditionNode
{
    [JsonPropertyName("type")] public string Type { get; set; } = "group";
    [JsonPropertyName("op")] public string? Op { get; set; }
    [JsonPropertyName("children")] public List<ConditionNode>? Children { get; set; }
    [JsonPropertyName("field")] public string? Field { get; set; }
    [JsonPropertyName("operator")] public string? Operator { get; set; }
    [JsonPropertyName("value")] public string? Value { get; set; }

    public static ConditionNode? Parse(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<ConditionNode>(json);

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });

    public IEnumerable<string> FieldKeys()
    {
        if (Type == "condition" && Field != null) yield return Field;
        foreach (var c in Children ?? new()) foreach (var f in c.FieldKeys()) yield return f;
    }
}

// Um campo como o construtor e o gerador o enxergam
public record FieldRef(string FieldKey, string Name, int Type, string RuleParameterName, string JsonNameField, string? Description, string Source, int? BureauId)
{
    public string Path => $"{RuleParameterName}.{JsonNameField}";
}

public class ExpressionBuildException : Exception
{
    public ExpressionBuildException(string message) : base(message) { }
}

// Gera a Expression (LINQ dinâmico do RulesEngine) a partir da ConditionTree
public static class ExpressionBuilder
{
    public static readonly Dictionary<string, string> Operators = new()
    {
        ["eq"] = "igual a", ["neq"] = "diferente de", ["gt"] = "maior que", ["gte"] = "maior ou igual a",
        ["lt"] = "menor que", ["lte"] = "menor ou igual a", ["contains"] = "contém", ["notContains"] = "não contém",
        ["startsWith"] = "começa com", ["in"] = "está em", ["notIn"] = "não está em",
        ["isTrue"] = "é verdadeiro", ["isFalse"] = "é falso", ["isEmpty"] = "está vazio", ["isNotEmpty"] = "não está vazio",
    };

    public static string Build(ConditionNode node, IReadOnlyDictionary<string, FieldRef> fields)
    {
        if (node.Type == "group")
        {
            var children = (node.Children ?? new()).Select(c => Build(c, fields)).Where(s => s.Length > 0).ToList();
            if (children.Count == 0) throw new ExpressionBuildException("Há um grupo sem condições.");
            var op = (node.Op ?? "AND").ToUpperInvariant() == "OR" ? " OR " : " AND ";
            return children.Count == 1 ? children[0] : "(" + string.Join(op, children) + ")";
        }

        if (string.IsNullOrWhiteSpace(node.Field)) throw new ExpressionBuildException("Há uma condição sem campo.");
        if (!fields.TryGetValue(node.Field, out var f)) throw new ExpressionBuildException($"O campo {node.Field} não existe ou não está disponível nesta política.");
        var path = f.Path;
        var op2 = node.Operator ?? "eq";
        string V() => Literal(node.Value, f.Type, f.Name);

        return op2 switch
        {
            "eq" => $"{path} == {V()}",
            "neq" => $"{path} != {V()}",
            "gt" => $"{path} > {V()}",
            "gte" => $"{path} >= {V()}",
            "lt" => $"{path} < {V()}",
            "lte" => $"{path} <= {V()}",
            "contains" => $"{path}.Contains({Quote(node.Value)})",
            "notContains" => $"!{path}.Contains({Quote(node.Value)})",
            "startsWith" => $"{path}.StartsWith({Quote(node.Value)})",
            "in" => "(" + string.Join(" OR ", Items(node.Value, f).Select(v => $"{path} == {v}")) + ")",
            "notIn" => "(" + string.Join(" AND ", Items(node.Value, f).Select(v => $"{path} != {v}")) + ")",
            "isTrue" => $"{path} == true",
            "isFalse" => $"{path} == false",
            "isEmpty" => f.Type == FieldTypes.List ? $"({path} == null OR {path}.Count == 0)" : $"({path} == null OR {path} == \"\")",
            "isNotEmpty" => f.Type == FieldTypes.List ? $"({path} != null AND {path}.Count > 0)" : $"({path} != null AND {path} != \"\")",
            _ => throw new ExpressionBuildException($"Operador desconhecido: {op2}")
        };
    }

    private static IEnumerable<string> Items(string? value, FieldRef f)
    {
        var items = (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (items.Length == 0) throw new ExpressionBuildException($"Informe ao menos um valor para {f.Name} (separados por vírgula).");
        return items.Select(i => Literal(i, f.Type == FieldTypes.List ? FieldTypes.Text : f.Type, f.Name));
    }

    private static string Literal(string? value, int type, string fieldName)
    {
        switch (type)
        {
            case FieldTypes.Number:
                if (!decimal.TryParse((value ?? "").Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
                    throw new ExpressionBuildException($"{fieldName} é numérico: \"{value}\" não é um número.");
                return d.ToString(CultureInfo.InvariantCulture);
            case FieldTypes.Boolean:
                var v = (value ?? "").Trim().ToLowerInvariant();
                if (v is "true" or "verdadeiro" or "sim") return "true";
                if (v is "false" or "falso" or "não" or "nao") return "false";
                throw new ExpressionBuildException($"{fieldName} é booleano: use verdadeiro ou falso.");
            default:
                return Quote(value);
        }
    }

    public static string Quote(string? s)
    {
        var sb = new StringBuilder("\"");
        foreach (var ch in s ?? "")
        {
            if (ch is '"' or '\\') sb.Append('\\');
            sb.Append(ch);
        }
        return sb.Append('"').ToString();
    }
}
