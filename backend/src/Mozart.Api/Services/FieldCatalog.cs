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
        return fields
            .Where(f => f.Source != "BUREAU" || includeAllBureaus || (f.BureauId.HasValue && ids.Contains(f.BureauId.Value)))
            .Select(f => new FieldDto(f.FieldKey, f.Name, f.Type, FieldTypes.Label(f.Type), $"{f.RuleParameterName}.{f.JsonNameField}",
                f.Description, f.Source, f.BureauId, f.BureauId.HasValue ? bureaus.GetValueOrDefault(f.BureauId.Value) : null))
            .ToList();
    }

    public async Task<Dictionary<string, FieldRef>> RefsAsync(IEnumerable<int> bureauIds)
    {
        var list = await ListAsync(bureauIds);
        var defs = await _db.FieldDefinitions.Where(f => f.Enabled).ToDictionaryAsync(f => f.FieldKey);
        return list.ToDictionary(f => f.FieldKey, f =>
        {
            var d = defs[f.FieldKey];
            return new FieldRef(d.FieldKey, d.Name, d.Type, d.RuleParameterName, d.JsonNameField, d.Description, d.Source, d.BureauId);
        });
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
        return d;
    }
}
