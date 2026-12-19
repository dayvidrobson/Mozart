using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Mozart.Api.Data;
using Mozart.Api.Endpoints;
using Mozart.Api.Infrastructure;
using Mozart.Api.Seed;
using Mozart.Api.Services;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<MozartDbContext>(o => o.UseNpgsql(builder.Configuration.GetConnectionString("Mozart"), n => n.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never);
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<FieldCatalog>();
builder.Services.AddScoped<PolicyService>();
builder.Services.AddScoped<BureauService>();
builder.Services.AddScoped<WorkflowService>();
builder.Services.AddScoped<WorkflowRunner>();
builder.Services.AddScoped<AdminService>();
builder.Services.AddScoped<IVersionedHandler>(sp => sp.GetRequiredService<PolicyService>());
builder.Services.AddScoped<IVersionedHandler>(sp => sp.GetRequiredService<BureauService>());
builder.Services.AddScoped<IVersionedHandler>(sp => sp.GetRequiredService<WorkflowService>());
builder.Services.AddScoped<ApprovalService>();
builder.Services.AddSingleton<Seeder>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins("http://localhost:4200").AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

await Database.PrepareAsync(app);

app.UseMozartErrors();
app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();

// Usuário da requisição: cabeçalho X-User-Id (seletor no topo da tela, só no ambiente de teste).
// Em produção, trocar por JWT do Cognito e mapear o sub para Users.CognitoSub.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        var user = ctx.RequestServices.GetRequiredService<CurrentUser>();
        if (int.TryParse(ctx.Request.Headers["X-User-Id"], out var id)) user.Id = id;
        var db = ctx.RequestServices.GetRequiredService<MozartDbContext>();
        var u = await db.Users.Include(x => x.Roles).ThenInclude(r => r.Role).FirstOrDefaultAsync(x => x.UserId == user.Id);
        if (u == null) { ctx.Response.StatusCode = 401; await ctx.Response.WriteAsJsonAsync(new { message = "Usuário desconhecido." }); return; }
        if (u.Status == "DISABLED") { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsJsonAsync(new { message = "Usuário desativado." }); return; }
        user.Name = u.Name;
        user.Roles = u.Roles.Select(r => r.Role!.Code).ToHashSet();
    }
    await next();
});

app.MapMozart();
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program { }

static class Database
{
    // Cria o banco a partir de db/schema.sql (database-first) e carrega os dados de teste
    public static async Task PrepareAsync(WebApplication app)
    {
        var cfg = app.Configuration.GetSection("Mozart");
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MozartDbContext>();
            if (cfg.GetValue("ApplySchemaOnStartup", true))
            {
                var conn = (NpgsqlConnection)db.Database.GetDbConnection();
                // espera o Postgres terminar de subir (no Docker ele reinicia uma vez na primeira subida)
                for (var attempt = 1; ; attempt++)
                {
                    try { await conn.OpenAsync(); break; }
                    catch (Exception ex) when (attempt < 30 && ex is NpgsqlException or System.Net.Sockets.SocketException)
                    {
                        app.Logger.LogWarning("Banco ainda não está pronto ({Message}). Tentando de novo em 2s ({Attempt}/30)", ex.Message, attempt);
                        await Task.Delay(2000);
                    }
                }
                await using var check = new NpgsqlCommand("SELECT to_regclass('\"Users\"') IS NOT NULL", conn);
                var exists = (bool)(await check.ExecuteScalarAsync())!;
                if (!exists)
                {
                    var path = new[] { Path.Combine(AppContext.BaseDirectory, "db", "schema.sql"), Path.Combine(app.Environment.ContentRootPath, "..", "..", "db", "schema.sql") }
                        .First(File.Exists);
                    app.Logger.LogInformation("Criando o banco a partir de {Path}", path);
                    await using var cmd = new NpgsqlCommand(await File.ReadAllTextAsync(path), conn);
                    await cmd.ExecuteNonQueryAsync();
                }
                await conn.CloseAsync();
            }
        }
        if (cfg.GetValue("SeedOnStartup", true)) await app.Services.GetRequiredService<Seeder>().RunAsync();
    }
}
