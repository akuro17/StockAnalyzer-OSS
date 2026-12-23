using System.IO;
using System.Text.Json;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Run 4 of the backtest edge-verification plan (G-8): a required argument that only accepts named values and is missing now carries the same
/// "Allowed values: ..." hint a wrong value already had. The code and the message text of the error do not change.
/// </summary>
public sealed class ToolArgumentValidatorHintTests
{
    // The declared order is deliberately not alphabetical: the hint must follow the schema, never a sort.
    private static readonly string Schema = ToolSchema.Object()
        .String("kind", "k", required: true, allowedValues: new[] { "screener", "backtest", "alpha" })
        .String("name", "n", required: true)
        .Build();

    [Fact]
    public void NullableClosedObjectIsSelectiveAndStillChecksNestedArguments()
    {
        var schema=ToolSchema.Object().NullableObject("policy",ToolSchema.Object().Integer("b","buffer")).FreeObject("account","old").Build();
        foreach(string input in new[]{ "{}", """{"policy":null}""","""{"policy":{}}""","""{"policy":{"b":2}}""","""{"account":{}}""" })
            ToolArgumentValidator.Validate(Parse(schema),Parse(input));
        foreach(var (input,path) in new[]{ ("""{"account":null}""","account"),("""{"policy":5}""","policy"),
            ("""{"policy":{"b":"2"}}""","policy.b"),("""{"policy":{"extra":1}}""","policy.extra") })
            Assert.Equal(path,Rejects(schema,input).Parameter);
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    private static ToolException Rejects(string schema, string argumentsJson)
        => Assert.Throws<ToolException>(() => ToolArgumentValidator.Validate(Parse(schema), Parse(argumentsJson)));

    [Fact]
    public void AMissingEnumArgumentListsTheAllowedValuesInDeclaredOrderAndKeepsItsMessageAndCode()
    {
        ToolException error = Rejects(Schema, """{"name":"x"}""");

        Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
        Assert.Equal("Missing required argument 'kind'.", error.Message);
        Assert.Equal("kind", error.Parameter);
        Assert.Equal("Allowed values: screener, backtest, alpha.", error.Hint);
    }

    [Fact]
    public void AMissingEnumAndAWrongValueShareOneHintWording()
    {
        ToolException missing = Rejects(Schema, """{"name":"x"}""");
        ToolException wrong = Rejects(Schema, """{"kind":"nope","name":"x"}""");

        Assert.Equal("Argument 'kind' has an unsupported value.", wrong.Message);
        Assert.Equal(wrong.Hint, missing.Hint);
    }

    [Fact]
    public void AMissingArgumentWithoutAnEnumHasNoHintAsBefore()
    {
        ToolException error = Rejects(Schema, """{"kind":"screener"}""");

        Assert.Equal("Missing required argument 'name'.", error.Message);
        Assert.Null(error.Hint);
    }

    [Fact]
    public void AMissingEnumInsideANestedObjectIsReportedWithItsPathAndTheHint()
    {
        string nested = """{"type":"object","properties":{"outer":{"type":"object","properties":{"mode":{"type":"string","enum":["b","a"]}},"required":["mode"]}}}""";

        ToolException error = Rejects(nested, """{"outer":{}}""");

        Assert.Equal("Missing required argument 'outer.mode'.", error.Message);
        Assert.Equal("Allowed values: b, a.", error.Hint);
    }

    [Fact]
    public void EveryRegisteredToolWithARequiredEnumArgumentNamesItsAllowedValuesWhenItIsMissing()
    {
        string root = Path.Combine(Path.GetTempPath(), "enum_hint_" + Guid.NewGuid().ToString("N"));
        using McpServerRuntime runtime = McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(root), new LogSink(TextWriter.Null), enableExecution: true, enableDiscussion: true);
        int checkedTools = 0;
        var names = new List<string>();

        foreach (RegisteredTool tool in runtime.Tools.Tools)
        {
            JsonElement schema = tool.Schema;
            if (!schema.TryGetProperty("required", out JsonElement required))
            {
                continue;
            }

            foreach (string target in required.EnumerateArray().Select(name => name.GetString()!))
            {
                JsonElement property = schema.GetProperty("properties").GetProperty(target);
                if (!property.TryGetProperty("enum", out JsonElement allowed))
                {
                    continue;
                }

                // Every other required argument is given a valid value, so the missing one is the first (and only) problem.
                var arguments = new Dictionary<string, object?>();
                foreach (string other in required.EnumerateArray().Select(name => name.GetString()!).Where(name => name != target))
                {
                    arguments[other] = SampleValue(schema.GetProperty("properties").GetProperty(other));
                }

                ToolException? error = Record.Exception(() => ToolArgumentValidator.Validate(schema, Parse(JsonSerializer.Serialize(arguments)))) as ToolException;
                if (error is null || error.Message != $"Missing required argument '{target}'.")
                {
                    continue; // another rule of the schema (for example minItems) fires first; the targeted sweep below still needs one hit
                }

                Assert.Equal($"Allowed values: {string.Join(", ", allowed.EnumerateArray().Select(a => a.GetString()))}.", error.Hint);
                checkedTools++;
                names.Add(tool.Tool.Name);
            }
        }

        Assert.Contains("sa_validate_condition_tree", names);
        Assert.True(checkedTools >= 1);
    }

    private static object? SampleValue(JsonElement property)
    {
        if (property.TryGetProperty("enum", out JsonElement allowed))
        {
            return allowed[0].GetString();
        }

        return property.GetProperty("type").GetString() switch
        {
            "string" => "x",
            "integer" => 1,
            "number" => 1,
            "boolean" => true,
            "array" => Array.Empty<object>(),
            _ => new Dictionary<string, object?>(),
        };
    }
}
