using Mozart.Api.Rules;

namespace Mozart.Tests;

public class RulesTests
{
    private static readonly Dictionary<string, FieldRef> Fields = new()
    {
        ["bureau.emailage.Country"] = new("bureau.emailage.Country", "Country", FieldTypes.Text, "emailage", "Country", null, "BUREAU", 1),
        ["bureau.emailage.Score"] = new("bureau.emailage.Score", "Score", FieldTypes.Number, "emailage", "Score", null, "BUREAU", 1),
        ["bureau.emailage.Reasons"] = new("bureau.emailage.Reasons", "Reasons", FieldTypes.List, "emailage", "Reasons", null, "BUREAU", 1),
        ["input.Customer.State"] = new("input.Customer.State", "UF", FieldTypes.Text, "input", "Customer.State", null, "INPUT", null),
    };

    [Fact]
    public void Builder_generates_expression()
    {
        var tree = ConditionNode.Parse("""{"type":"group","op":"AND","children":[{"type":"condition","field":"bureau.emailage.Country","operator":"eq","value":"MZ"},{"type":"group","op":"OR","children":[{"type":"condition","field":"bureau.emailage.Score","operator":"gte","value":"900"},{"type":"condition","field":"input.Customer.State","operator":"in","value":"SP, RJ"}]}]}""")!;
        var expr = ExpressionBuilder.Build(tree, Fields);
        Assert.Equal("(emailage.Country == \"MZ\" AND (emailage.Score >= 900 OR (input.Customer.State == \"SP\" OR input.Customer.State == \"RJ\")))", expr);
    }

    [Fact]
    public async Task Policy_first_hit_wins()
    {
        var p = new Dictionary<string, object>
        {
            ["emailage"] = RuleRunner.ToExpando("""{"Country":"MZ","Score":950,"Reasons":["fraud","risk"]}"""),
            ["input"] = RuleRunner.ToExpando("""{"Customer":{"State":"SP"}}"""),
        };
        var rules = new[]
        {
            new RuleToRun("a", "Score baixo", "emailage.Score < 100", "APPROVED"),
            new RuleToRun("b", "Moçambique", "emailage.Country == \"MZ\"", "REJECTED"),
            new RuleToRun("c", "Reasons", "emailage.Reasons.Contains(\"fraud\")", "PENDING"),
        };
        var r = await RuleRunner.RunPolicyAsync(rules, "APPROVED", p);
        Assert.Equal("REJECTED", r.Result);
        Assert.True(r.Rules[2].Hit, r.Rules[2].Error);
    }

    [Fact]
    public async Task Compile_reports_errors_and_fields()
    {
        var samples = new Dictionary<string, string?> { ["emailage"] = null, ["input"] = null };
        var ok = await RuleCompiler.CompileAsync("CODE", "emailage.Score >= 900 && input.Customer.State == \"SP\"", null, Fields, samples);
        Assert.True(ok.Ok, string.Join(";", ok.Errors));
        Assert.Equal(2, ok.FieldsUsed.Count);
        var bad = await RuleCompiler.CompileAsync("CODE", "emailage.Score >= ", null, Fields, samples);
        Assert.False(bad.Ok);
        var unk = await RuleCompiler.CompileAsync("CODE", "emailage.Naoexiste == 1", null, Fields, samples);
        Assert.False(unk.Ok);
    }
}
