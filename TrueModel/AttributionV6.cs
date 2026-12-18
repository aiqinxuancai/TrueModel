using System.Text.Json;

namespace TrueModel;

// Port of ModelTrace fingerprint.py analyze_global_outputs at 09a0ae5 (Absolute-Dominance v6); see THIRD-PARTY-NOTICES.md.
public static partial class Attribution
{
    public const string V6Method = "Absolute-Dominance v6（多视角去混杂 + 绝对概率显著优势拒绝）";
    private const string RejectedName = "拒绝归因（未达显著优势阈值）";

    // The ModelTrace 55a2e4a bank keeps the fixed feature space used by custom fingerprints.
    private static readonly Lazy<string> legacyBank = new(() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "legacy_bank.json")));
    public static string LegacyBank => legacyBank.Value;

    public static bool IsV6(string json)
    {
        using var document = JsonDocument.Parse(json);
        return IsV6(document.RootElement);
    }

    internal static bool IsV6(JsonElement bank) =>
        bank.ValueKind == JsonValueKind.Object && bank.TryGetProperty("v6_portable", out var portable) && portable.ValueKind == JsonValueKind.Object;

    // Validation runs a full inference; remember banks that already passed (startup seeding, updates, imports).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> validatedV6 = new(StringComparer.Ordinal);

    private static void ValidateV6(JsonElement bank, string json)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)));
        if (validatedV6.ContainsKey(hash)) return;
        ValidateV6(bank);
        if (validatedV6.Count >= 16) validatedV6.Clear();
        validatedV6[hash] = true;
    }

    private static void ValidateV6(JsonElement bank)
    {
        var models = bank.GetProperty("models").EnumerateArray().ToArray();
        var ids = models.Select(m => m.GetProperty("id").GetString()).ToArray();
        if (ids.Length < 2 || ids.Length > 1000 || ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct().Count() != ids.Length)
            throw new FormatException("Invalid model count or duplicate model IDs.");
        foreach (var model in models)
        {
            if (string.IsNullOrWhiteSpace(model.GetProperty("display_name").GetString())) throw new FormatException("Missing model display name.");
            if ((model.TryGetProperty("family", out var family) && family.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) ||
                (model.TryGetProperty("family_name", out var familyName) && familyName.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)))
                throw new FormatException("Invalid model family.");
            var counts = model.GetProperty("counts");
            if (counts.GetArrayLength() != 355 || counts.EnumerateArray().Any(n => n.GetInt32() < 0)) throw new FormatException("Invalid model counts.");
        }
        var decoded = V6Portable.Decode(bank.GetProperty("v6_portable"));
        if (!decoded.PresentSources.Order(StringComparer.Ordinal).SequenceEqual(ids.Order(StringComparer.Ordinal)))
            throw new FormatException("Model list does not match the v6 sources.");
        // Exercise the full inference path once so incompatible tensors fail on import, not during detection.
        var sample = Enumerable.Range(0, 310).Select(i => i * 97 % 355 + 1);
        BuildV6Report([new ProbeOutput(string.Join(',', sample), 310)], bank, "default");
    }

    private static Dictionary<string, object?> BuildV6Report(IReadOnlyList<ProbeOutput> outputs, JsonElement bank, string operatingPoint)
    {
        var samples = Samples(outputs);
        var diagnostics = samples.Select((s, i) => new { index = i, parsed_numbers = s.Numbers.Length, minimum_numbers = s.Minimum, accepted = s.Numbers.Length >= s.Minimum }).ToArray();
        var accepted = samples.Where(s => s.Numbers.Length >= s.Minimum).Select(s => s.Numbers).ToArray();
        if (accepted.Length == 0) throw new InvalidOperationException("No usable numeric output; refusal or truncation cannot be attributed.");
        var models = bank.GetProperty("models").EnumerateArray().ToArray();
        var decoded = V6Portable.Decode(bank.GetProperty("v6_portable"));
        var operating = V6Portable.OperatingPoints.TryGetValue(operatingPoint, out var point) ? point : V6Portable.OperatingPoints["default"];
        var packet = V6Portable.ScorePacket(accepted, decoded, operating);
        var source = decoded.PresentSources.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i, StringComparer.Ordinal);

        var pooled = new int[355];
        foreach (var numbers in accepted) foreach (var n in numbers) pooled[n - 1]++;
        var familyOrder = models.Select(Family).Distinct().ToArray();
        var familyNames = familyOrder.ToDictionary(f => f, f => models.Where(m => Family(m) == f)
            .Select(m => m.TryGetProperty("family_name", out var n) ? n.GetString() : null).FirstOrDefault(n => !string.IsNullOrEmpty(n))
            ?? (f == "gpt" ? "GPT" : f == "claude" ? "Claude" : f));
        var rows = models.Select(m =>
        {
            var index = source[m.GetProperty("id").GetString()!];
            return new
            {
                Model = m.GetProperty("id").GetString()!, DisplayName = m.GetProperty("display_name").GetString()!, Family = Family(m),
                Probability = packet.KnownProbabilities[index], InLibrary = packet.ConditionalProbabilities[index], Score = packet.RawScores[index],
                Similarity = JsSimilarity(pooled, m.GetProperty("counts").EnumerateArray().Select(x => x.GetInt32()).ToArray()),
            };
        }).OrderByDescending(r => r.Probability).ThenByDescending(r => r.InLibrary).ToArray();
        var families = familyOrder.ToDictionary(f => f, f => rows.Where(r => r.Family == f).Sum(r => r.Probability));
        var results = rows.Select(r => new
        {
            model = r.Model, display_name = r.DisplayName, probability = r.Probability, in_library_probability = r.InLibrary, profile_similarity = r.Similarity,
            score = r.Score, family = r.Family, family_name = familyNames[r.Family], conditional_probability = families[r.Family] > 0 ? r.Probability / families[r.Family] : 0,
        }).ToArray();
        var winningFamily = familyOrder.Aggregate((best, f) => families[f] > families[best] ? f : best);
        var decision = packet.Decision;
        var queries = Math.Min(accepted.Length, 3).ToString(System.Globalization.CultureInfo.InvariantCulture);
        double beta = 1; double? cvAccuracy = null;
        if (bank.TryGetProperty("calibration", out var calibration) && calibration.TryGetProperty(queries, out var entry))
        {
            if (entry.TryGetProperty("beta", out var b) && b.TryGetDouble(out var bv) && double.IsFinite(bv)) beta = bv;
            if (entry.TryGetProperty("cv_accuracy", out var cv) && cv.ValueKind == JsonValueKind.Number && double.IsFinite(cv.GetDouble())) cvAccuracy = cv.GetDouble();
        }
        var acceptedName = decision.PredictedSource is null ? RejectedName : rows.First(r => r.Model == decision.PredictedSource).DisplayName;
        return new()
        {
            ["engine"] = "v6",
            ["prediction"] = results[0].model, ["prediction_name"] = results[0].display_name, ["probability"] = results[0].probability,
            ["in_library_probability"] = results[0].in_library_probability,
            ["decision"] = decision.Outcome, ["accepted_model"] = decision.PredictedSource, ["accepted_model_name"] = acceptedName,
            ["reject_reason"] = decision.RejectReason, ["reject_reason_zh"] = decision.RejectReasonZh,
            ["unknown_probability"] = packet.UnknownProbability, ["known_total_probability"] = 1 - packet.UnknownProbability,
            ["runner_up_candidate"] = decision.RunnerUpCandidate, ["runner_up_probability"] = decision.RunnerUpProbability,
            ["rival_dominance_ratio"] = decision.RivalDominanceRatio, ["unknown_dominance_ratio"] = decision.UnknownDominanceRatio,
            ["operating_point"] = operating.Id,
            ["thresholds"] = new { tau_abs = operating.TauAbs, dom_rival = operating.DomRival, dom_u = operating.DomU },
            ["used_outputs"] = accepted.Length, ["results"] = results, ["diagnostics"] = diagnostics,
            ["calibration"] = new { queries, beta, cv_accuracy = cvAccuracy }, ["candidate_bank_count"] = 1,
            ["family_prediction"] = winningFamily, ["family_prediction_name"] = familyNames[winningFamily], ["family_probability"] = families[winningFamily],
            ["family_probabilities"] = familyOrder.Select(f => new { family = f, display_name = familyNames[f], probability = families[f] }).ToArray(),
            ["method"] = V6Method,
        };
    }

    // v6 scores the default bank with open-set rejection. Custom banks stay in the fixed legacy feature space and are
    // matched jointly with the legacy default bank, reported separately under "custom_match".
    private static Dictionary<string, object?> BuildV6WithCustomMatch(IReadOnlyList<ProbeOutput> outputs, JsonElement v6Bank, IReadOnlyList<JsonElement> customBanks, string operatingPoint)
    {
        var report = BuildV6Report(outputs, v6Bank, operatingPoint);
        var legacyBanks = customBanks.Where(b => !IsV6(b)).ToArray();
        if (legacyBanks.Length == 0) return report;
        using var legacy = JsonDocument.Parse(LegacyBank);
        var candidates = SelectCandidates([.. legacyBanks, legacy.RootElement]);
        var customIds = candidates.Where(c => !c.Bank.Equals(legacy.RootElement)).SelectMany(c => c.Models).Select(m => m.GetProperty("id").GetString()!).ToHashSet(StringComparer.Ordinal);
        if (customIds.Count == 0) return report;
        var match = BuildGlobalReport(outputs, candidates, legacy.RootElement, customIds);
        match["custom_bank_count"] = legacyBanks.Length;
        report["custom_match"] = match;
        return report;
    }
}
