using Microsoft.EntityFrameworkCore;
using Mozart.Api.Data;
using Mozart.Api.Infrastructure;
using Mozart.Api.Rules;

namespace Mozart.Api.Services;

public record FieldDto(string FieldKey, string Name, int Type, string TypeLabel, string Path, string? Description, string Source, int? BureauId, string? BureauName);

// Integração do bureau (BureauVersions.Config): o protocolo fica no conector (código);
// o que muda com frequência fica aqui, versionado.
public class BureauConfig
{
    public string Connector { get; set; } = "REST_JSON";
    public string? Endpoint { get; set; }
    public string? CredentialRef { get; set; }
    public string ParameterName { get; set; } = "";
    public int Retries { get; set; } = 1;
    public string? SampleResponse { get; set; }   // JSON de exemplo: base dos campos e do simulador

    public static BureauConfig Parse(string? json)
    {
        var n = Json.Node(json);
        return new BureauConfig
        {
            Connector = Json.Str(n, "connector") ?? "REST_JSON",
            Endpoint = Json.Str(n, "endpoint"),
            CredentialRef = Json.Str(n, "credentialRef"),
            ParameterName = Json.Str(n, "parameterName") ?? "",
            Retries = Json.Int(n, "retries") ?? 1,
            SampleResponse = n?["sampleResponse"]?.ToJsonString(),
        };
    }

    public string ToJson()
    {
        var node = new System.Text.Json.Nodes.JsonObject
        {
            ["connector"] = Connector, ["endpoint"] = Endpoint, ["credentialRef"] = CredentialRef,
            ["parameterName"] = ParameterName, ["retries"] = Retries,
            ["sampleResponse"] = Json.Node(SampleResponse),
        };
        return node.ToJsonString();
    }
}

public record OutputField(string Path, string Name, int Type, string? Description);

public static class OutputSchema
{
    public static List<OutputField> Parse(string? json)
    {
        var arr = Json.Node(json)?["fields"]?.AsArray();
        if (arr == null) return new();
        return arr.Select(f => new OutputField(
            Json.Str(f, "path") ?? "", Json.Str(f, "name") ?? Json.Str(f, "path") ?? "",
            Json.Int(f, "type") ?? FieldTypes.Text, Json.Str(f, "description"))).ToList();
    }

    public static string ToJson(IEnumerable<OutputField> fields) => Json.Serialize(new { fields = fields.Select(f => new { path = f.Path, name = f.Name, type = f.Type, description = f.Description }) });
}

public class FieldCatalog
{
    private readonly MozartDbContext _db;
    public FieldCatalog(MozartDbContext db) => _db = db;

    public async Task<List<FieldDto>> ListAsync(IEnumerable<int>? bureauIds, bool includeAllBureaus = false)
    {
        var ids = bureauIds?.ToHashSet() ?? new HashSet<int>();
        var bureaus = await _db.Bureaus.ToDictionaryAsync(b => b.Id, b => b.Name);
        var fields = await _db.FieldDefinitions.Where(f => f.Enabled).OrderBy(f => f.Source).ThenBy(f => f.FieldKey).ToListAsync();
        var list = fields
            .Where(f => f.Source != "BUREAU" || includeAllBureaus || (f.BureauId.HasValue && ids.Contains(f.BureauId.Value)))
            .Select(f => new FieldDto(f.FieldKey, f.Name, f.Type, FieldTypes.Label(f.Type), $"{f.RuleParameterName}.{f.JsonNameField}",
                f.Description, f.Source, f.BureauId, f.BureauId.HasValue ? bureaus.GetValueOrDefault(f.BureauId.Value) : null))
            .ToList();
        list.AddRange((await PolicyContextFieldsAsync()).Select(r => new FieldDto(r.FieldKey, r.Name, r.Type, FieldTypes.Label(r.Type),
            $"{r.RuleParameterName}.{r.JsonNameField}", r.Description, "POLICY_RESULT", null, null)));
        return list;
    }

    public async Task<Dictionary<string, FieldRef>> RefsAsync(IEnumerable<int> bureauIds)
    {
        var list = await ListAsync(bureauIds);
        var defs = await _db.FieldDefinitions.Where(f => f.Enabled).ToDictionaryAsync(f => f.FieldKey);
        var synthetic = (await PolicyContextFieldsAsync()).ToDictionary(r => r.FieldKey);
        return list.ToDictionary(f => f.FieldKey, f =>
        {
            if (synthetic.TryGetValue(f.FieldKey, out var r)) return r;
            var d = defs[f.FieldKey];
            return new FieldRef(d.FieldKey, d.Name, d.Type, d.RuleParameterName, d.JsonNameField, d.Description, d.Source, d.BureauId);
        });
    }

    // ------------------------------------------------------------------ resultado de outras políticas
    // Cada política vira context.Policies.<Nome>.{Result, DecidedBy, Executed}: o Maestro preenche
    // conforme as políticas rodam no workflow; quem roda depois lê o que veio antes.
    public static string PolicyKey(string policyName)
    {
        var k = System.Text.RegularExpressions.Regex.Replace(policyName.Trim(), @"[^A-Za-z0-9_]", "_");
        return k.Length == 0 || char.IsDigit(k[0]) ? "_" + k : k;
    }

    public const string NotRun = "NOT_RUN";

    public async Task<List<FieldRef>> PolicyContextFieldsAsync()
    {
        var names = await _db.Policies.OrderBy(p => p.PolicyName).Select(p => p.PolicyName).ToListAsync();
        return names.SelectMany(n =>
        {
            var k = PolicyKey(n);
            return new[]
            {
                new FieldRef($"context.Policies.{k}.Result", $"{n}: resultado", FieldTypes.Text, "context", $"Policies.{k}.Result",
                    "APPROVED, REJECTED, PENDING, ERROR ou NOT_RUN (ainda não rodou neste workflow)", "CONTEXT", null),
                new FieldRef($"context.Policies.{k}.DecidedBy", $"{n}: regra que decidiu", FieldTypes.Text, "context", $"Policies.{k}.DecidedBy",
                    "Nome da regra atingida (vazio quando caiu no resultado padrão)", "CONTEXT", null),
                new FieldRef($"context.Policies.{k}.Executed", $"{n}: rodou", FieldTypes.Boolean, "context", $"Policies.{k}.Executed",
                    "Verdadeiro se a política já rodou neste workflow", "CONTEXT", null),
            };
        }).ToList();
    }

    // Contexto inicial: toda política como "não rodou"; depois aplica o que veio (simulador ou teste)
    public async Task<System.Text.Json.Nodes.JsonObject> ContextAsync(System.Text.Json.Nodes.JsonNode? overlay = null)
    {
        var policies = new System.Text.Json.Nodes.JsonObject();
        foreach (var n in await _db.Policies.Select(p => p.PolicyName).ToListAsync())
            policies[PolicyKey(n)] = new System.Text.Json.Nodes.JsonObject { ["Result"] = NotRun, ["DecidedBy"] = "", ["Executed"] = false };
        var ctx = new System.Text.Json.Nodes.JsonObject { ["Policies"] = policies };
        if (overlay is System.Text.Json.Nodes.JsonObject o) Merge(ctx, o);
        return ctx;
    }

    private static void Merge(System.Text.Json.Nodes.JsonObject target, System.Text.Json.Nodes.JsonObject src)
    {
        foreach (var (k, v) in src)
        {
            if (v is System.Text.Json.Nodes.JsonObject so && target[k] is System.Text.Json.Nodes.JsonObject to) Merge(to, so);
            else
            {
                target[k] = v?.DeepClone();
                // resultado informado sem "Executed": marca como rodou
                if (k == "Result" && !src.ContainsKey("Executed")) target["Executed"] = (v?.ToString() ?? NotRun) != NotRun;
            }
        }
    }

    // Nome do parâmetro de cada bureau nas regras e a resposta de exemplo publicada
    public async Task<Dictionary<int, (string Param, string? Sample, string Name)>> BureauParamsAsync(IEnumerable<int>? bureauIds = null)
    {
        var q = from b in _db.Bureaus
                join v in _db.BureauVersions on b.CurrentVersionId equals v.Id
                select new { b.Id, b.Name, v.Config };
        var rows = await q.ToListAsync();
        var ids = bureauIds?.ToHashSet();
        return rows.Where(r => ids == null || ids.Contains(r.Id)).ToDictionary(r => r.Id, r =>
        {
            var c = BureauConfig.Parse(r.Config);
            return (string.IsNullOrEmpty(c.ParameterName) ? Keys.Slug(r.Name, upper: false) : c.ParameterName, c.SampleResponse, r.Name);
        });
    }

    public async Task<Dictionary<string, string?>> SamplesAsync(IEnumerable<int> bureauIds)
    {
        var p = await BureauParamsAsync(bureauIds);
        var d = p.Values.ToDictionary(x => x.Param, x => x.Sample);
        d["input"] = null;
        d["context"] = (await ContextAsync()).ToJsonString();
        return d;
    }
}
