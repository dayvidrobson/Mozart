using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Mozart.Api.Data;
using Npgsql;

namespace Mozart.Api.Infrastructure;

// Erro de negócio: vira 400/409 com a mensagem para a tela
public class DomainException : Exception
{
    public int StatusCode { get; }
    public DomainException(string message, int statusCode = 400) : base(message) => StatusCode = statusCode;
}

// Usuário da requisição. No ambiente de teste vem do cabeçalho X-User-Id
// (seletor no topo da tela). Em produção sai do token do Cognito (sub -> Users.CognitoSub).
public class CurrentUser
{
    public int Id { get; set; } = 1;
    public string Name { get; set; } = "";
    public HashSet<string> Roles { get; set; } = new();
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize(object? o) => JsonSerializer.Serialize(o, Options);

    public static JsonNode? Node(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonNode.Parse(json); } catch { return null; }
    }

    public static string? Str(JsonNode? node, string prop) => node?[prop]?.GetValueKind() == JsonValueKind.String ? node[prop]!.GetValue<string>() : node?[prop]?.ToJsonString();

    public static int? Int(JsonNode? node, string prop)
    {
        var n = node?[prop];
        if (n == null) return null;
        return n.GetValueKind() switch
        {
            JsonValueKind.Number => n.GetValue<int>(),
            JsonValueKind.String when int.TryParse(n.GetValue<string>(), out var i) => i,
            _ => null
        };
    }

    public static bool Bool(JsonNode? node, string prop, bool fallback = false) =>
        node?[prop]?.GetValueKind() switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => fallback };
}

public static class Audit
{
    public static void Log(MozartDbContext db, int? actor, string entityType, int entityId, string action, object? data = null, int? versionId = null) =>
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = actor, EntityType = entityType, EntityId = entityId, VersionId = versionId, Action = action,
            Data = data == null ? null : Json.Serialize(data), OccurredAt = DateTime.UtcNow
        });
}

public static class ErrorHandling
{
    public static void UseMozartErrors(this WebApplication app) => app.Use(async (ctx, next) =>
    {
        try { await next(); }
        catch (Exception ex)
        {
            var (status, message) = Translate(ex);
            if (status >= 500) app.Logger.LogError(ex, "Erro não tratado");
            ctx.Response.StatusCode = status;
            await ctx.Response.WriteAsJsonAsync(new { message });
        }
    });

    private static (int, string) Translate(Exception ex)
    {
        if (ex is DomainException d) return (d.StatusCode, d.Message);
        var pg = ex as PostgresException ?? ex.InnerException as PostgresException;
        if (pg != null)
        {
            // Mensagens dos gatilhos de imutabilidade e das CHECKs vão direto para a tela
            return pg.SqlState switch
            {
                "P0001" => (409, pg.MessageText),
                "23505" => (409, $"Já existe um registro com esses dados ({pg.ConstraintName})."),
                "23514" => (400, $"Dados inválidos: {pg.ConstraintName}."),
                "23503" => (409, $"Referência inválida ou em uso ({pg.ConstraintName})."),
                _ => (500, pg.MessageText)
            };
        }
        if (ex is DbUpdateException { InnerException: not null } u) return Translate(u.InnerException);
        if (ex is BadHttpRequestException or JsonException) return (400, "Requisição inválida: " + ex.Message);
        return (500, "Erro inesperado: " + ex.Message);
    }
}

public static class Keys
{
    // RuleKey/StepKey estável: maiúsculas, sem acento, com _
    public static string Slug(string s, bool upper = true)
    {
        var norm = s.Normalize(System.Text.NormalizationForm.FormD);
        var chars = norm.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
        var slug = System.Text.RegularExpressions.Regex.Replace(new string(chars), "_+", "_").Trim('_');
        if (slug.Length == 0) slug = "ITEM";
        return upper ? slug.ToUpperInvariant() : slug.ToLowerInvariant();
    }

    public static string Unique(string baseKey, ISet<string> used)
    {
        var k = baseKey; var i = 2;
        while (used.Contains(k)) k = $"{baseKey}_{i++}";
        used.Add(k);
        return k;
    }
}
