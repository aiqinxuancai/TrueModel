using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace TrueModel;

public sealed record DetectionScope(int? SiteId, int? KeyId, int? ModelId);
public sealed record Target(int ModelId, string ModelName, string KeyName, string SiteName, string BaseUrl, string ProtectedKey, string Protocol = ApiProtocols.Auto);
public static class DetectionJobs
{
    public static async Task<DetectionRun> Enqueue(AppDb db, DetectionScope scope, string source, HlwyBaselineUpdater? baselines = null)
    {
        var settings = await db.Settings.AsNoTracking().SingleOrDefaultAsync() ?? new AppSettings();
        if (settings.DetectionMethod == "hlwy") settings.HlwyBaselinesJson = JsonSerializer.Serialize(baselines?.Baselines(settings.HlwyBaselinesJson) ?? HlwyFingerprint.Baselines(settings.HlwyBaselinesJson));
        var rows = await (from m in db.Models join k in db.Keys on m.SiteKeyId equals k.Id join s in db.Sites on k.SiteId equals s.Id
            where m.Enabled && k.Enabled && s.Enabled && (scope.SiteId == null || s.Id == scope.SiteId) && (scope.KeyId == null || k.Id == scope.KeyId) && (scope.ModelId == null || m.Id == scope.ModelId)
            select new { m.Id, m.Name, KeyName = k.Name, SiteName = s.Name, s.BaseUrl, k.ProtectedValue, SiteProtocol = s.Protocol, ModelProtocol = m.Protocol }).ToArrayAsync();
        var targets = rows.Select(r => new Target(r.Id, r.Name, r.KeyName, r.SiteName, r.BaseUrl, r.ProtectedValue, ApiProtocols.Effective(r.SiteProtocol, r.ModelProtocol))).ToArray();
        if (targets.Length == 0) throw new InvalidOperationException("No enabled models in this scope.");
        // Callers hold DetectionControl.Gate through this check and the insert.
        var pendingRuns = await db.Runs.AsNoTracking().Where(r => r.Status == "Queued" || r.Status == "Running").ToArrayAsync();
        var pendingIds = pendingRuns.Select(r => r.Id).ToArray();
        var completed = (await db.Results.Where(r => pendingIds.Contains(r.RunId) && r.CandyStatus != "Running")
            .Select(r => new { r.RunId, r.ModelId }).ToArrayAsync()).Select(r => (r.RunId, r.ModelId)).ToHashSet();
        var busyModels = pendingRuns.SelectMany(r => (JsonSerializer.Deserialize<Target[]>(r.TargetsJson) ?? [])
            .Where(t => !completed.Contains((r.Id, t.ModelId))).Select(t => t.ModelId)).ToHashSet();
        targets = targets.Where(t => !busyModels.Contains(t.ModelId)).ToArray();
        if (targets.Length == 0) throw new InvalidOperationException("所选模型已在检测中或队列中，请勿重复提交。");
        var run = new DetectionRun { Total = targets.Length, DetectionSettingsJson = JsonSerializer.Serialize(settings), TargetsJson = JsonSerializer.Serialize(targets), Source = source };
        if (settings.DetectionMethod == "modeltrace")
        {
            var banks = await db.Banks.AsNoTracking().Where(b => b.IsDefault || b.Active)
                .OrderBy(b => b.IsDefault).ThenByDescending(b => b.Id).ToArrayAsync();
            if (banks.Length == 0) throw new InvalidOperationException("没有可用的指纹库");
            await FingerprintBankSnapshot.Remember(db, banks);
            // BankId identifies the calibration source. The snapshot order determines candidate priority.
            run.BankId = (banks.FirstOrDefault(b => b.IsDefault) ?? banks[0]).Id;
            run.BankSelectionJson = JsonSerializer.Serialize(banks.Select(b => new FingerprintBankReference(b.Id, b.Sha256)));
        }
        db.Runs.Add(run); await db.SaveChangesAsync(); return run;
    }
}
public sealed class DetectionWorker(IServiceScopeFactory scopes, ModelTraceClient client, IDataProtectionProvider protection, ILogger<DetectionWorker> logger, DetectionControl control) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var workers = new List<Task>();
        using (var startup = scopes.CreateScope())
        {
            var db = startup.ServiceProvider.GetRequiredService<AppDb>();
            await db.Results.Where(r => r.CandyStatus == "Running").ExecuteUpdateAsync(s => s
                .SetProperty(r => r.CandyStatus, "Interrupted")
                .SetProperty(r => r.JuiceStatus, r => r.JuiceStatus == "Running" ? "Interrupted" : r.JuiceStatus), stoppingToken);
            await db.Runs.Where(r => r.Status == "Running").ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, "Interrupted").SetProperty(r => r.CompletedAt, DateTime.UtcNow), stoppingToken);
        }
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    workers.RemoveAll(t => t.IsCompleted);
                    using var scope = scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
                    var settings = await db.Settings.SingleAsync(stoppingToken);
                    var finished = new List<DetectionRun>();
                    await control.Gate.WaitAsync(stoppingToken);
                    try
                    {
                        if (settings.IntervalMinutes > 0 && settings.NextRunAt <= DateTime.UtcNow)
                        {
                            try { await DetectionJobs.Enqueue(db, new(null, null, null), "Scheduled", scope.ServiceProvider.GetRequiredService<HlwyBaselineUpdater>()); }
                            catch (InvalidOperationException) { }
                            settings.NextRunAt = DateTime.UtcNow.AddMinutes(settings.IntervalMinutes);
                            await db.SaveChangesAsync(stoppingToken);
                        }
                        var runs = await db.Runs.Where(r => r.Status == "Queued" || r.Status == "Running").OrderBy(r => r.Id).ToArrayAsync(stoppingToken);
                        foreach (var run in runs)
                        {
                            var active = control.Active.Where(e => e.Key.RunId == run.Id).ToArray();
                            if (run.CancelRequested)
                            {
                                foreach (var entry in active) await entry.Value.CancelAsync();
                            }
                            if (active.Length == 0 && (run.CancelRequested || run.Completed >= run.Total))
                            {
                                run.Status = run.CancelRequested ? "Cancelled" : "Completed";
                                run.CompletedAt = DateTime.UtcNow;
                                finished.Add(run);
                                continue;
                            }
                            if (run.CancelRequested || control.Active.Count >= settings.MaxConcurrency) continue;
                            var completed = (await db.Results.Where(r => r.RunId == run.Id).Select(r => r.ModelId).ToArrayAsync(stoppingToken)).ToHashSet();
                            var targets = (JsonSerializer.Deserialize<Target[]>(run.TargetsJson) ?? [])
                                .Where(t => !completed.Contains(t.ModelId) && !control.Active.ContainsKey((run.Id, t.ModelId))).ToArray();
                            if (targets.Length == 0) continue;
                            var runSettings = run.DetectionSettingsJson is null ? new AppSettings { ChallengeCount = settings.ChallengeCount, CandyReasoningEffort = settings.CandyReasoningEffort, JuiceReasoningEffort = settings.JuiceReasoningEffort, AttributionLanguage = settings.AttributionLanguage, CandyLanguage = settings.CandyLanguage, Candy2Language = settings.Candy2Language, Candy3Language = settings.Candy3Language } : JsonSerializer.Deserialize<AppSettings>(run.DetectionSettingsJson)!;
                            (string[] Json, int CalibrationBankIndex) banks = runSettings.DetectionMethod == "hlwy" ? ([], 0) : await LoadBanks(db, run, stoppingToken);
                            foreach (var target in targets)
                            {
                                if (control.Active.Count >= settings.MaxConcurrency) break;
                                var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                                control.Active.Add((run.Id, target.ModelId), cancellation);
                                run.Status = "Running";
                                // Each detection holds one global slot through its result commit and supplemental probes.
                                workers.Add(RunDetection(target, run.Id, banks, runSettings, cancellation, stoppingToken));
                            }
                        }
                        await db.SaveChangesAsync(stoppingToken);
                    }
                    finally { control.Gate.Release(); }
                    foreach (var run in finished)
                        workers.Add(NotifyRun(run, stoppingToken));
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception e) { logger.LogError(e, "Detection worker failure"); }
                await Task.Delay(100, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            await Task.WhenAll(workers);
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AppDb>().Runs.Where(r => r.Status == "Running")
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, "Interrupted").SetProperty(r => r.CompletedAt, DateTime.UtcNow));
        }
    }

    private static async Task<(string[] Json, int CalibrationBankIndex)> LoadBanks(AppDb db, DetectionRun run, CancellationToken token)
    {
        if (run.BankSelectionJson is null)
        {
            var legacyBank = await db.Banks.Where(b => b.Id == run.BankId).Select(b => b.Json).SingleOrDefaultAsync(token);
            return (legacyBank is null ? [] : [legacyBank], 0);
        }
        var references = JsonSerializer.Deserialize<FingerprintBankReference[]>(run.BankSelectionJson)!;
        var hashes = references.Select(b => b.Sha256).Distinct().ToArray();
        var snapshots = await db.FingerprintBankSnapshots.Where(b => hashes.Contains(b.Sha256))
            .ToDictionaryAsync(b => b.Sha256, b => b.Json, token);
        if (snapshots.Count != hashes.Length) return ([], 0);
        var calibrationIndex = Array.FindIndex(references, b => b.Id == run.BankId);
        return (references.Select(b => snapshots[b.Sha256]).ToArray(), Math.Max(0, calibrationIndex));
    }

    private async Task NotifyRun(DetectionRun run, CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<NotificationService>()
                .NotifyRun(scope.ServiceProvider.GetRequiredService<AppDb>(), run, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { logger.LogWarning("Notification delivery could not be recorded for run {RunId}", run.Id); }
    }

    private async Task RunDetection(Target target, int runId, (string[] Json, int CalibrationBankIndex) banks, AppSettings settings, CancellationTokenSource cancellation, CancellationToken stoppingToken)
    {
        try
        {
            var result = await Probe(target, runId, banks, settings, cancellation.Token);
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDb>();
            await control.Gate.WaitAsync(stoppingToken);
            try
            {
                if (!await db.Models.AnyAsync(m => m.Id == target.ModelId, stoppingToken)) return;
                await using var transaction = await db.Database.BeginTransactionAsync(stoppingToken);
                db.Results.Add(result);
                await db.SaveChangesAsync(stoppingToken);
                await db.Runs.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Completed, r => r.Completed + 1), stoppingToken);
                await transaction.CommitAsync(stoppingToken);
            }
            finally { control.Gate.Release(); }
            if (settings.DetectionMethod == "hlwy" && result.CandyStatus == "Running")
                await CompleteHlwySupplemental(target, result, settings, cancellation.Token);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception e) { logger.LogError(e, "Detection failed for run {RunId}, model {ModelId}", runId, target.ModelId); }
        finally
        {
            await control.Gate.WaitAsync(CancellationToken.None);
            try { control.Active.Remove((runId, target.ModelId)); }
            finally { control.Gate.Release(); cancellation.Dispose(); }
        }
    }
    private async Task CompleteHlwySupplemental(Target target, DetectionResult result, AppSettings settings, CancellationToken token)
    {
        try
        {
            var key = protection.CreateProtector("ApiKeys.v1").Unprotect(target.ProtectedKey);
            var protocol = ApiProtocols.Normalize(target.Protocol);
            var juice = await client.ProbeJuice(target.BaseUrl, key, target.ModelName, token, reasoningEffort: settings.JuiceReasoningEffort, protocol: protocol);
            result.JuiceValue = juice.TryGetValue("juice_value", out var value) ? value as int? : null;
            result.JuiceStatus = juice.TryGetValue("juice_status", out var status) ? status as string : null;
            result.JuicePrompt = juice.TryGetValue("juice_prompt", out var prompt) ? prompt as string : null;
            result.JuiceResponse = juice.GetValueOrDefault("juice_response") as string;
            result.JuiceError = juice.GetValueOrDefault("juice_error") as string;
            var candy = await client.ProbeCandy(target.BaseUrl, key, target.ModelName, token, settings.CandyReasoningEffort, settings.CandyLanguage, settings.Candy2Language, settings.Candy3Language, protocol: protocol);
            result.CandyStatus = candy.CandyStatus;
            result.CandyPrompt = candy.CandyPrompt;
            result.CandyResponse = candy.CandyResponse;
            result.CandyError = candy.CandyError;
            result.CandyReasoningEffort = candy.CandyReasoningEffort;
            result.CandyReasoningTokens = candy.CandyReasoningTokens;
            result.CandyLatencyMs = candy.CandyLatencyMs;
            result.Candy2Status = candy.Candy2Status;
            result.Candy3Status = candy.Candy3Status;
            result.Candy2Prompt = candy.Candy2Prompt;
            result.Candy3Prompt = candy.Candy3Prompt;
            result.Candy2Response = candy.Candy2Response;
            result.Candy3Response = candy.Candy3Response;
            result.Candy2Error = candy.Candy2Error;
            result.Candy3Error = candy.Candy3Error;
            result.Candy2ReasoningTokens = candy.Candy2ReasoningTokens;
            result.Candy3ReasoningTokens = candy.Candy3ReasoningTokens;
            result.Candy2LatencyMs = candy.Candy2LatencyMs;
            result.Candy3LatencyMs = candy.Candy3LatencyMs;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            result.CandyStatus = "Interrupted";
            result.Candy2Status = "Interrupted";
            result.Candy3Status = "Interrupted";
            if (result.JuiceStatus == "Running") result.JuiceStatus = "Interrupted";
        }
        catch (Exception)
        {
            result.CandyStatus = "Failed";
            result.Candy2Status = "Failed";
            result.Candy3Status = "Failed";
            result.CandyError = "附加检测失败，HLWY 统计报告不受影响。";
            if (result.JuiceStatus == "Running") { result.JuiceStatus = "Failed"; result.JuiceError = "附加检测失败，未完成 Juice 获取；请检查模型配置后重试。"; }
        }
        // Update only supplemental fields: cancellation/deletion must never replace or resurrect a report.
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDb>().Results.Where(r => r.Id == result.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.JuiceValue, result.JuiceValue)
                .SetProperty(r => r.JuiceStatus, result.JuiceStatus)
                .SetProperty(r => r.JuicePrompt, result.JuicePrompt)
                .SetProperty(r => r.JuiceResponse, result.JuiceResponse)
                .SetProperty(r => r.JuiceError, result.JuiceError)
                .SetProperty(r => r.CandyStatus, result.CandyStatus)
                .SetProperty(r => r.CandyPrompt, result.CandyPrompt)
                .SetProperty(r => r.CandyResponse, result.CandyResponse)
                .SetProperty(r => r.CandyError, result.CandyError)
                .SetProperty(r => r.CandyReasoningEffort, result.CandyReasoningEffort)
                .SetProperty(r => r.CandyLatencyMs, result.CandyLatencyMs)
                .SetProperty(r => r.Candy2Status, result.Candy2Status)
                .SetProperty(r => r.Candy3Status, result.Candy3Status)
                .SetProperty(r => r.Candy2Prompt, result.Candy2Prompt)
                .SetProperty(r => r.Candy3Prompt, result.Candy3Prompt)
                .SetProperty(r => r.Candy2Response, result.Candy2Response)
                .SetProperty(r => r.Candy3Response, result.Candy3Response)
                .SetProperty(r => r.Candy2Error, result.Candy2Error)
                .SetProperty(r => r.Candy3Error, result.Candy3Error)
                .SetProperty(r => r.Candy2ReasoningTokens, result.Candy2ReasoningTokens)
                .SetProperty(r => r.Candy3ReasoningTokens, result.Candy3ReasoningTokens)
                .SetProperty(r => r.Candy2LatencyMs, result.Candy2LatencyMs)
                .SetProperty(r => r.Candy3LatencyMs, result.Candy3LatencyMs)
                .SetProperty(r => r.CandyReasoningTokens, result.CandyReasoningTokens));
    }

    private async Task<DetectionResult> Probe(Target target, int runId, (string[] Json, int CalibrationBankIndex) banks, AppSettings settings, CancellationToken token)
    {
        var result = new DetectionResult { RunId = runId, ModelId = target.ModelId, SiteName = target.SiteName, KeyName = target.KeyName, ModelName = target.ModelName };
        if (settings.DetectionMethod == "modeltrace" && banks.Json.Length == 0)
        {
            result.Status = "Failed";
            result.Error = "检测任务的指纹库已丢失，请重新提交检测";
            return result;
        }
        var watch = Stopwatch.StartNew();
        try
        {
            var key = protection.CreateProtector("ApiKeys.v1").Unprotect(target.ProtectedKey);
            var protocol = ApiProtocols.Normalize(target.Protocol);
            var response = settings.DetectionMethod == "hlwy"
                ? await client.TestHlwy(target.BaseUrl, key, target.ModelName, settings, token, includeSupplemental: false, protocol: protocol)
                : await client.Test(target.BaseUrl, key, target.ModelName, banks.Json, settings.ChallengeCount, token, settings.CandyReasoningEffort, settings.JuiceReasoningEffort,
                    settings.AttributionLanguage, settings.CandyLanguage, settings.Candy2Language, settings.Candy3Language, banks.CalibrationBankIndex, protocol: protocol,
                    challengeConcurrency: settings.ChallengeConcurrency);
            result.ResponsesJson = response.GetProperty("responses").GetRawText();
            result.JuiceValue = response.TryGetProperty("juice_value", out var juice) && juice.ValueKind == JsonValueKind.Number ? juice.GetInt32() : null;
            result.JuiceStatus = response.TryGetProperty("juice_status", out var juiceStatus) ? juiceStatus.GetString() : null;
            result.JuicePrompt = response.TryGetProperty("juice_prompt", out var juicePrompt) ? juicePrompt.GetString() : null;
            result.JuiceResponse = response.TryGetProperty("juice_response", out var juiceResponse) ? juiceResponse.GetString() : null;
            result.JuiceError = response.TryGetProperty("juice_error", out var juiceError) ? juiceError.GetString() : null;
            if (response.TryGetProperty("candy", out var candy))
            {
                var probe = candy.Deserialize<CandyProbeResult>()!;
                result.CandyStatus = probe.CandyStatus;
                result.CandyPrompt = probe.CandyPrompt;
                result.CandyResponse = probe.CandyResponse;
                result.CandyError = probe.CandyError;
                result.CandyReasoningEffort = probe.CandyReasoningEffort;
                result.CandyReasoningTokens = probe.CandyReasoningTokens;
                result.CandyLatencyMs = probe.CandyLatencyMs;
                result.Candy2Status = probe.Candy2Status;
                result.Candy3Status = probe.Candy3Status;
                result.Candy2Prompt = probe.Candy2Prompt;
                result.Candy3Prompt = probe.Candy3Prompt;
                result.Candy2Response = probe.Candy2Response;
                result.Candy3Response = probe.Candy3Response;
                result.Candy2Error = probe.Candy2Error;
                result.Candy3Error = probe.Candy3Error;
                result.Candy2ReasoningTokens = probe.Candy2ReasoningTokens;
                result.Candy3ReasoningTokens = probe.Candy3ReasoningTokens;
                result.Candy2LatencyMs = probe.Candy2LatencyMs;
                result.Candy3LatencyMs = probe.Candy3LatencyMs;
            }
            result.StatusCode = response.TryGetProperty("status_code", out var status) ? status.GetInt32() : 0;
            if (response.TryGetProperty("error", out var error))
            {
                result.Error = error.GetString(); result.Status = "Failed";
                result.LatencyMs = watch.ElapsedMilliseconds; return result;
            }
            var report = response.GetProperty("result");
            if (settings.DetectionMethod == "hlwy")
            {
                result.AttributionJson = report.GetRawText();
                result.CandyStatus = "Running";
                result.Candy2Status = "Running";
                result.Candy3Status = "Running";
                result.CandyReasoningEffort = settings.CandyReasoningEffort;
                result.JuiceStatus = JuiceProbe.Supports(target.ModelName) ? "Running" : null;
                result.Status = "Success";
                result.LatencyMs = watch.ElapsedMilliseconds;
                return result;
            }
            static object[] Candidates(JsonElement report) => report.GetProperty("results").EnumerateArray().Select(c => new
            {
                Model = c.GetProperty("model").GetString()!, DisplayName = c.GetProperty("display_name").GetString()!, Family = c.GetProperty("family").GetString()!,
                Probability = c.GetProperty("probability").GetDouble(), Score = c.GetProperty("score").GetDouble(),
                Custom = c.TryGetProperty("custom", out var custom) && custom.ValueKind == JsonValueKind.True,
            }).ToArray<object>();
            static Dictionary<string, double> Families(JsonElement report) => report.GetProperty("family_probabilities").EnumerateArray().ToDictionary(
                c => c.GetProperty("family").GetString()!, c => c.GetProperty("probability").GetDouble());
            static string? Text(JsonElement report, string name) => report.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var customMatch = report.TryGetProperty("custom_match", out var custom) && custom.ValueKind == JsonValueKind.Object ? custom : (JsonElement?)null;
            // v6 reports add an open-set decision; legacy reports (snapshots queued before the upgrade) leave these fields null.
            result.AttributionJson = JsonSerializer.Serialize(new {
                UsedOutputs = report.GetProperty("used_outputs").GetInt32(),
                Beta = report.GetProperty("calibration").GetProperty("beta").GetDouble(),
                Candidates = Candidates(report), Families = Families(report),
                Engine = Text(report, "engine") ?? "legacy", Decision = Text(report, "decision"), AcceptedModel = Text(report, "accepted_model"),
                UnknownProbability = report.TryGetProperty("unknown_probability", out var unknown) ? unknown.GetDouble() : (double?)null,
                RejectReason = Text(report, "reject_reason_zh"),
                CustomMatch = customMatch is { } match ? new { Candidates = Candidates(match), Families = Families(match),
                    Beta = match.GetProperty("calibration").GetProperty("beta").GetDouble(), BankCount = match.GetProperty("custom_bank_count").GetInt32() } : null,
                ModelTrace = report
            });
            result.Status = "Success";
        }
        catch (OperationCanceledException) { result.Status = token.IsCancellationRequested ? "Cancelled" : "Timeout"; result.Error = result.Status; }
        catch (Exception) { result.Status = "Failed"; result.Error = "检测失败：接口响应或指纹库格式异常。"; }
        result.LatencyMs = watch.ElapsedMilliseconds;

        return result;
    }
}
