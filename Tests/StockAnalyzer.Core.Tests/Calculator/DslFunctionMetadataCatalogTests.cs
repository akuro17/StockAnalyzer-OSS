using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

public sealed class DslFunctionMetadataCatalogTests
{
    [Fact]
    public void MetadataCatalog_CoversEveryFunctionInExpressionCalculatorWithNoMissingOrExtraEntries()
    {
        IReadOnlyList<CalculatorFunctionInfo> functions = ExpressionCalculator.Functions;
        IReadOnlyDictionary<string, DslFunctionMetadata> catalog = DslFunctionMetadataCatalog.Entries;

        var functionNames = functions.Select(static f => f.Name).ToHashSet(StringComparer.Ordinal);
        var missing = functionNames.Where(name => !catalog.ContainsKey(name)).OrderBy(static n => n, StringComparer.Ordinal).ToList();
        var extra = catalog.Keys.Where(name => !functionNames.Contains(name)).OrderBy(static n => n, StringComparer.Ordinal).ToList();

        Assert.True(missing.Count == 0, $"Missing metadata entries ({missing.Count}): {string.Join(", ", missing)}");
        Assert.True(extra.Count == 0, $"Extra metadata entries ({extra.Count}): {string.Join(", ", extra)}");
        Assert.Equal(functions.Count, catalog.Count);
    }

    [Fact]
    public void MetadataCatalog_AllEntriesHaveValidCategorySummaryExampleAndReturnKindSsot()
    {
        foreach (CalculatorFunctionInfo fn in ExpressionCalculator.Functions)
        {
            Assert.True(DslFunctionMetadataCatalog.TryGetMetadata(fn.Name, out DslFunctionMetadata meta), $"Missing metadata for '{fn.Name}'.");
            Assert.Equal(fn.Name, meta.Name);
            Assert.NotEqual(DslFunctionCategory.All, meta.Category);
            Assert.False(string.IsNullOrWhiteSpace(meta.Summary), $"Empty summary for '{fn.Name}'.");
            Assert.False(string.IsNullOrWhiteSpace(meta.Example), $"Empty example for '{fn.Name}'.");

            DslFunctionReturnKind expectedKind = CalculatorArrayFunctions.ReturnsArray(fn.Name)
                ? DslFunctionReturnKind.Array
                : fn.Name is "if_gt" or "if_ge" or "if_eq"
                    ? DslFunctionReturnKind.ScalarOrArray
                    : DslFunctionReturnKind.Scalar;

            Assert.Equal(expectedKind, meta.ReturnKind);
            Assert.Equal(expectedKind, fn.ReturnKind);
        }

        Assert.False(DslFunctionMetadataCatalog.TryGetMetadata(null, out _));
        Assert.False(DslFunctionMetadataCatalog.TryGetMetadata(string.Empty, out _));
        Assert.False(DslFunctionMetadataCatalog.TryGetMetadata("no_such_function", out _));
    }

    [Fact]
    public void MetadataCatalog_CorrectedEntriesMatchImplementationContractsAndUseSevenBitAscii()
    {
        var expectedFragments = new (string Name, string Fragment)[]
        {
            ("anova_1way", "[fStat, pValue, dfBetween, dfWithin]"),
            ("chi2_gof", "[chi2Stat, pValue, df]"),
            ("granger_test", "[fStat, pValue, df1, df2]"),
            ("tri_right", "[hyp, area, perim, degA, degB, alt]"),
            ("tri_scalene", "[area, perim, degA, degB, degC, inradius, circumradius]"),
            ("rt_tri_from_angle_base_deg", "[hyp, height]"),
            ("circle_inscribed_reg_poly", "[side, perim, area]"),
            ("bit_and", "53-bit"),
            ("bit_or", "53-bit"),
            ("bit_xor", "53-bit"),
            ("bit_not", "53-bit"),
            ("bit_shl", "53-bit"),
            ("bit_shr", "logical right shift"),
            ("p_adjust", "3=BY"),
            ("arr_sort", "0=asc, 1=desc"),
            ("arr_rank", "1-based average ranks"),
            ("rdp_simplify", "0-based"),
            ("diff_pct", "Scalar"),
            ("adf_test", "[tau, rho, halfLife, crit5Pct]"),
            ("johansen_test", "spreadZScore"),
            ("mat_norm", "1=Inf, 2=L1, 3=Spectral"),
            ("ols_stats", "[r2, adjR2, fStat, fPval, rmse]"),
            ("interp2d_bicubic", "PCHIP-based bicubic Hermite"),
            ("goertzel", "amplitude"),
            ("interp_cubic_spline", "S''=0"),
        };

        foreach ((string name, string fragment) in expectedFragments)
        {
            Assert.True(DslFunctionMetadataCatalog.TryGetMetadata(name, out DslFunctionMetadata meta), $"Missing metadata for '{name}'.");
            Assert.Contains(fragment, meta.Summary, StringComparison.Ordinal);
            Assert.All(meta.Summary, static ch => Assert.True(ch < 128, $"Non-ASCII char in summary: U+{(int)ch:X4}"));
        }
    }

    [Fact]
    public void DisplayCatalog_AllFieldsUseIndependentShippedJsonAndCanonicalRows()
    {
        var en = LocalizedDslFunctionCatalog.Load("en");
        var ja = LocalizedDslFunctionCatalog.Load("ja");
        Assert.Empty(en.MissingKeys); Assert.Empty(ja.MissingKeys);
        var names = ExpressionCalculator.Functions.Select(x => x.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(names, en.Functions.Select(x => x.Name));
        Assert.Equal(names, ja.Functions.Select(x => x.Name));
        using var stream = typeof(LocalizedDslFunctionCatalog).Assembly.GetManifestResourceStream("StockAnalyzer.Core.Resources.DslCatalog.ja.json");
        using var dict = System.Text.Json.JsonDocument.Parse(stream!);
        var fields = dict.RootElement.EnumerateObject().ToDictionary(k => k.Name, k => k.Value.GetString()!, StringComparer.Ordinal);
        const string summary = "DslFunc_Summary_";
        Assert.Equal(names, fields.Keys.Where(k => k.StartsWith(summary, StringComparison.Ordinal)).Select(k => k[summary.Length..]).Order(StringComparer.Ordinal));
        foreach (string name in names)
        {
            var m = DslFunctionMetadataCatalog.Entries[name];
            Assert.Equal((m.Summary, m.Example), (en[name].Summary, en[name].Example));
            Assert.Equal(fields[summary + name], ja[name].Summary);
            Assert.Contains(ja[name].Summary, ch => ch > 127);
            Assert.Equal(fields.GetValueOrDefault("DslFunc_Example_" + name, m.Example), ja[name].Example);
        }
    }

    [Fact]
    public void DisplayCatalog_ExternalPackReplacesOnlySpecifiedFieldsOnEachRequest()
    {
        var root = System.IO.Directory.CreateTempSubdirectory("dsl-pack-");
        try
        {
            string dir = System.IO.Path.Combine(root.FullName, "Resources", "DslCatalog");
            System.IO.Directory.CreateDirectory(dir);
            var absent = LocalizedDslFunctionCatalog.Load("fr", root.FullName);
            var en = LocalizedDslFunctionCatalog.Load("en", root.FullName);
            Assert.Equal(en.Functions.ToArray(), absent.Functions.ToArray());
            Assert.Equal(en.Functions.Count * 2, absent.MissingKeys.Count);
            Assert.Equal(absent.MissingKeys.OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.Field, StringComparer.Ordinal), absent.MissingKeys);
            Assert.All(absent.MissingKeys, k => Assert.Equal("fr", k.Locale));
            var map = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var f in en.Functions)
            {
                if (f.Name != "abs") map["DslFunc_Summary_" + f.Name] = "texte " + f.Name;
                map["DslFunc_Example_" + f.Name] = "exemple " + f.Name;
            }
            map["DslFunc_Summary_not_registered"] = "inconnu";
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir,"fr.json"), System.Text.Json.JsonSerializer.Serialize(map));
            var fr = LocalizedDslFunctionCatalog.Load("fr", root.FullName);
            Assert.Equal(new LocalizedDslFunctionCatalog.MissingKey("abs","Summary","fr"), Assert.Single(fr.MissingKeys));
            Assert.Equal(en["abs"].Summary, fr["abs"].Summary);
            Assert.Equal("exemple abs", fr["abs"].Example);
            Assert.Equal(en.Functions.Select(x => x.Name), fr.Functions.Select(x => x.Name));
            Assert.Equal("texte clamp", fr["clamp"].Summary);
            foreach (var locale in new[] { "en", "ja" })
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, locale + ".json"), "[");
                Assert.Empty(LocalizedDslFunctionCatalog.Load(locale, root.FullName).MissingKeys);
            }
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("")] [InlineData("ja\n")] [InlineData("ja/other")] [InlineData("stockanalyzer://lang")]
    [InlineData("fr_XX")] [InlineData("..")] [InlineData("e")]
    public void DisplayCatalog_InvalidLocaleRejected(string locale)
        => Assert.Throws<ArgumentException>(() => LocalizedDslFunctionCatalog.Load(locale));

    [Theory]
    [InlineData(511,true)] [InlineData(512,true)] [InlineData(513,false)]
    public void DisplayCatalog_ExampleUsesStandardUtf16CodeUnits(int count, bool valid)
    {
        string example = "\U0001F600" + new string('x', count-2);
        using var s = new System.IO.MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string,string>{{"DslFunc_Example_abs",example}}));
        if (valid) Assert.Equal(example, LocalizedDslFunctionCatalog.ReadPack(s,default)["DslFunc_Example_abs"]);
        else Assert.Throws<System.IO.InvalidDataException>(() => LocalizedDslFunctionCatalog.ReadPack(s,default));
    }

    [Theory]
    [InlineData(-1)] [InlineData(0)] [InlineData(1)] [InlineData(1000)]
    public void DisplayCatalog_BoundedNonSeekableStreamStopsAfterOneExtraByte(int delta)
    {
        byte[] bytes = Enumerable.Repeat((byte)' ', LocalizedDslFunctionCatalog.MaxPackBytes + delta).ToArray();
        bytes[0]=(byte)'{'; bytes[1]=(byte)'}';
        using var s = new NonSeekableMemory(bytes);
        if (delta <= 0) Assert.Empty(LocalizedDslFunctionCatalog.ReadPack(s,default));
        else Assert.Throws<System.IO.InvalidDataException>(() => LocalizedDslFunctionCatalog.ReadPack(s,default));
        Assert.Equal(Math.Min(bytes.Length,LocalizedDslFunctionCatalog.MaxPackBytes + 1),s.Consumed);
    }

    private sealed class NonSeekableMemory(byte[] bytes) : System.IO.MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public int Consumed => (int)base.Position;
    }

    [Theory]
    [InlineData("[]")] [InlineData("{")] [InlineData("{\"DslFunc_Summary_abs\":3}")]
    [InlineData("{\"DslFunc_Summary_abs\":\"one\",\"DslFunc_Summary_\\u0061bs\":\"two\"}")] [InlineData("{\"unexpected\":true}")]
    public void DisplayCatalog_MalformedPackIsNotMissing(string json)
    {
        using var s = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        Assert.Throws<System.IO.InvalidDataException>(() => LocalizedDslFunctionCatalog.ReadPack(s,default));
    }

    [Fact]
    public void DisplayCatalog_MalformedUtf8IsNotMissing()
    {
        var header = System.Text.Encoding.UTF8.GetBytes("{\"DslFunc_Summary_abs\":\"");
        using var s = new System.IO.MemoryStream(header.Concat(new byte[]{0xff,(byte)'"',(byte)'}'}).ToArray());
        Assert.Throws<System.IO.InvalidDataException>(() => LocalizedDslFunctionCatalog.ReadPack(s,default));
    }

}
