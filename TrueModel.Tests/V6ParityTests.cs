using System.Text.Json;
using TrueModel;

namespace TrueModel.Tests;

// Expected values come from upstream ModelTrace 09a0ae5 fingerprint.analyze_global_outputs (Python/NumPy).
public class V6ParityTests
{
    private static string Bank => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "unified_bank.json"));

    public static IEnumerable<object[]> Cases()
    {
        using var fixtures = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "modeltrace-v6-replay.json")));
        return fixtures.RootElement.EnumerateArray().Select((c, i) => new object[] { $"{c.GetProperty("name").GetString()}/{c.GetProperty("operating_point").GetString()}", i }).ToArray();
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesUpstreamPython(string name, int index)
    {
        using var fixtures = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "modeltrace-v6-replay.json")));
        var fixture = fixtures.RootElement[index];
        var outputs = fixture.GetProperty("outputs").EnumerateArray()
            .Select(o => new ProbeOutput(o.GetProperty("text").GetString()!, o.GetProperty("expected_count").GetInt32())).ToArray();
        var actual = JsonSerializer.SerializeToElement(Attribution.AnalyzeGlobal(outputs, [Bank], 0, fixture.GetProperty("operating_point").GetString()!));
        var expected = fixture.GetProperty("expected");
        Assert.Equal("v6", actual.GetProperty("engine").GetString());
        foreach (var field in new[] { "prediction", "decision", "accepted_model", "reject_reason", "reject_reason_zh", "runner_up_candidate", "family_prediction" })
            Assert.True(expected.GetProperty(field).ToString() == actual.GetProperty(field).ToString(), $"{name} / {field}: {expected.GetProperty(field)} vs {actual.GetProperty(field)}");
        Assert.Equal(expected.GetProperty("used_outputs").GetInt32(), actual.GetProperty("used_outputs").GetInt32());
        foreach (var field in new[] { "probability", "in_library_probability", "unknown_probability", "runner_up_probability", "family_probability" })
            AssertClose(expected.GetProperty(field).GetDouble(), actual.GetProperty(field).GetDouble(), $"{name} / {field}");
        foreach (var field in new[] { "rival_dominance_ratio", "unknown_dominance_ratio" })
            AssertClose(expected.GetProperty(field).GetDouble(), actual.GetProperty(field).GetDouble(), $"{name} / {field}", relative: true);
        var rows = actual.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(expected.GetProperty("results").GetArrayLength(), rows.Length);
        foreach (var (row, i) in expected.GetProperty("results").EnumerateArray().Select((r, i) => (r, i)))
        {
            Assert.Equal(row.GetProperty("model").GetString(), rows[i].GetProperty("model").GetString());
            foreach (var field in new[] { "probability", "in_library_probability", "profile_similarity", "score", "conditional_probability" })
                AssertClose(row.GetProperty(field).GetDouble(), rows[i].GetProperty(field).GetDouble(), $"{name} / {row.GetProperty("model")} / {field}");
        }
        Assert.Equal(1, rows.Sum(r => r.GetProperty("probability").GetDouble()) + actual.GetProperty("unknown_probability").GetDouble(), 10);
    }

    private static void AssertClose(double expected, double actual, string label, bool relative = false)
    {
        var tolerance = relative ? 1e-7 * Math.Max(1, Math.Abs(expected)) : 1e-9;
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"{label}: expected {expected:R}, actual {actual:R}");
    }
}
