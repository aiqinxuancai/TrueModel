using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace TrueModel;

public sealed class AppDb(DbContextOptions<AppDb> options) : DbContext(options)
{
    public DbSet<Administrator> Administrators => Set<Administrator>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<SiteKey> Keys => Set<SiteKey>();
    public DbSet<MonitoredModel> Models => Set<MonitoredModel>();
    public DbSet<DetectionRun> Runs => Set<DetectionRun>();
    public DbSet<DetectionResult> Results => Set<DetectionResult>();
    public DbSet<JuiceMethodStatistic> JuiceMethodStatistics => Set<JuiceMethodStatistic>();
    public DbSet<FingerprintBank> Banks => Set<FingerprintBank>();
    public DbSet<FingerprintBankSnapshot> FingerprintBankSnapshots => Set<FingerprintBankSnapshot>();
    public DbSet<FingerprintTask> FingerprintTasks => Set<FingerprintTask>();
    public DbSet<AppSettings> Settings => Set<AppSettings>();
    public DbSet<NotificationSettings> Notifications => Set<NotificationSettings>();
    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();
    public DbSet<WorldMapRun> WorldMaps => Set<WorldMapRun>();
    public DbSet<CraneRidingRun> CraneRides => Set<CraneRidingRun>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<JuiceMethodStatistic>().HasKey(s => new { s.Endpoint, s.Model, s.Method });
        model.Entity<SiteKey>().HasOne<Site>().WithMany(s => s.Keys).HasForeignKey(k => k.SiteId).OnDelete(DeleteBehavior.Cascade);
        model.Entity<MonitoredModel>().HasOne<SiteKey>().WithMany(k => k.Models).HasForeignKey(m => m.SiteKeyId).OnDelete(DeleteBehavior.Cascade);
        model.Entity<MonitoredModel>().HasIndex(m => new { m.SiteKeyId, m.Name }).IsUnique();
        model.Entity<WorldMapRun>().ToTable("WorldMapRuns").HasIndex(w => w.ModelId);
        model.Entity<CraneRidingRun>().ToTable("CraneRidingRuns").HasIndex(w => w.ModelId);
        model.Entity<FingerprintBankSnapshot>().HasKey(b => b.Sha256);
        model.Entity<FingerprintTask>().HasIndex(t => new { t.Status, t.Id });
        // SQLite has no timezone metadata; restore UTC on reads for browser timers.
        var utc = new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        foreach (var entity in model.Model.GetEntityTypes())
            foreach (var property in entity.GetProperties())
                if (property.ClrType == typeof(DateTime) || property.ClrType == typeof(DateTime?)) property.SetValueConverter(utc);
    }
}
public sealed class DetectionRun
{
    public int Id { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
    public string Status { get; set; } = "Queued";
    public string Source { get; set; } = "Manual";
    public int Total { get; set; }
    public int Completed { get; set; }
    public int BankId { get; set; }
    public string? BankSelectionJson { get; set; }
    public bool CancelRequested { get; set; }
    public string TargetsJson { get; set; } = "[]";
    public string? DetectionSettingsJson { get; set; }
}
public sealed class DetectionResult
{
    public int Id { get; set; }
    public int RunId { get; set; }
    public int ModelId { get; set; }
    public string SiteName { get; set; } = "";
    public string KeyName { get; set; } = "";
    public string ModelName { get; set; } = "";
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public string Status { get; set; } = "Pending";
    public int StatusCode { get; set; }
    public long LatencyMs { get; set; }
    public string? Error { get; set; }
    public string ResponsesJson { get; set; } = "[]";
    public string? AttributionJson { get; set; }
    public int? JuiceValue { get; set; }
    public string? JuiceStatus { get; set; }
    public string? JuicePrompt { get; set; }
    public string? JuiceResponse { get; set; }
    public string? JuiceError { get; set; }
    public string? CandyStatus { get; set; }
    public string? CandyPrompt { get; set; }
    public string? CandyResponse { get; set; }
    public string? CandyError { get; set; }
    public string? CandyReasoningEffort { get; set; }
    public long? CandyReasoningTokens { get; set; }
    public long? CandyLatencyMs { get; set; }
    public string? Candy2Status { get; set; }
    public string? Candy3Status { get; set; }
    public string? Candy2Prompt { get; set; }
    public string? Candy3Prompt { get; set; }
    public string? Candy2Response { get; set; }
    public string? Candy3Response { get; set; }
    public string? Candy2Error { get; set; }
    public string? Candy3Error { get; set; }
    public long? Candy2ReasoningTokens { get; set; }
    public long? Candy3ReasoningTokens { get; set; }
    public long? Candy2LatencyMs { get; set; }
    public long? Candy3LatencyMs { get; set; }
}
// Manual-only probe history; each model keeps the newest WorldMapProbe.HistoryLimit runs.
public sealed class WorldMapRun
{
    public int Id { get; set; }
    public int ModelId { get; set; }
    public string ModelName { get; set; } = "";
    public string Status { get; set; } = "Queued";
    public string Language { get; set; } = "zh";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
    public long? LatencyMs { get; set; }
    public long? ReasoningTokens { get; set; }
    public int? LandCount { get; set; }
    public string? Prompt { get; set; }
    public string? Response { get; set; }
    public string? Script { get; set; }
    public string? Output { get; set; }
    public string? Error { get; set; }
}
// Manual SVG drawing probe; stored separately from attribution and world maps.
public sealed class CraneRidingRun
{
    public int Id { get; set; }
    public int ModelId { get; set; }
    public string ModelName { get; set; } = "";
    public string Status { get; set; } = "Queued";
    public string Language { get; set; } = "zh";
    public bool SimulatedContext { get; set; }
    public string ReasoningEffort { get; set; } = "default";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
    public long? LatencyMs { get; set; }
    public long? ReasoningTokens { get; set; }
    public string? Prompt { get; set; }
    public string? ConversationJson { get; set; }
    public string? Response { get; set; }
    public string? Svg { get; set; }
    public string? Error { get; set; }
}
public sealed class FingerprintBank
{
    public bool IsDefault { get; set; }
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Json { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;
    public bool Active { get; set; }
}
public sealed record FingerprintBankReference(int Id, string Sha256);
public sealed class FingerprintBankSnapshot
{
    public string Sha256 { get; set; } = "";
    public string Json { get; set; } = "";

    public static async Task Remember(AppDb db, FingerprintBank[] banks, CancellationToken token = default)
    {
        var hashes = banks.Select(b => b.Sha256).Distinct().ToArray();
        var stored = (await db.FingerprintBankSnapshots.Where(b => hashes.Contains(b.Sha256)).Select(b => b.Sha256).ToArrayAsync(token)).ToHashSet();
        // Share immutable JSON across queued tasks, including simultaneous submissions.
        foreach (var bank in banks.DistinctBy(b => b.Sha256).Where(b => !stored.Contains(b.Sha256)))
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT OR IGNORE INTO FingerprintBankSnapshots (Sha256, Json) VALUES ({bank.Sha256}, {bank.Json})", token);
    }
}
public sealed class FingerprintTask
{
    public int Id { get; set; }
    public int ModelId { get; set; }
    public string ModelName { get; set; } = "";
    public string SiteName { get; set; } = "";
    public string KeyName { get; set; } = "";
    public string TemplateName { get; set; } = "";
    public string TemplateSha256 { get; set; } = "";
    public int? DestinationBankId { get; set; }
    public string FingerprintModel { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Family { get; set; } = "";
    public string Language { get; set; } = "zh";
    public int Total { get; set; }
    public int Collected { get; set; }
    public string Status { get; set; } = "Queued";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
    public string? Error { get; set; }
    public int? ResultBankId { get; set; }
}
public sealed class AppSettings
{
    public string AttributionLanguage { get; set; } = "zh";
    public string CandyLanguage { get; set; } = "zh";
    public string Candy2Language { get; set; } = "zh";
    public string Candy3Language { get; set; } = "zh";
    public string WorldMapLanguage { get; set; } = "zh";
    public string CraneRidingLanguage { get; set; } = "zh";
    public string CraneRidingReasoningEffort { get; set; } = "medium";
    public string DetectionMethod { get; set; } = "modeltrace";
    public int HlwyConcurrency { get; set; } = 5;
    public int HlwySampleCount { get; set; } = 100;
    public bool HlwyAntiTarget { get; set; }
    public string HlwyBaselinesJson { get; set; } = "";
    public int Id { get; set; } = 1;
    public int IntervalMinutes { get; set; }
    public int MaxConcurrency { get; set; } = 2;
    public int TimeoutSeconds { get; set; } = 240;
    public int ChallengeCount { get; set; } = 3;
    // Parallel ModelTrace challenge requests per model (upstream API test default: 3).
    public int ChallengeConcurrency { get; set; } = 3;
    public string CandyReasoningEffort { get; set; } = "default";
    public string JuiceReasoningEffort { get; set; } = "default";
    public DateTime? NextRunAt { get; set; }
}
public sealed class Administrator
{
    public int Id { get; set; }
    public string Username { get; set; } = "admin";
    public string PasswordHash { get; set; } = "";
}
public sealed class Site
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string Protocol { get; set; } = ApiProtocols.Auto;
    public bool Enabled { get; set; } = true;
    public List<SiteKey> Keys { get; set; } = [];
}
public sealed class SiteKey
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public string Name { get; set; } = "";
    public string ProtectedValue { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public List<MonitoredModel> Models { get; set; } = [];
}
public sealed class MonitoredModel
{
    public string? CandyRefreshStatus { get; set; }
    public string? CandyRequestedEffort { get; set; }
    public string? CandyRequestedLanguage { get; set; }
    public string? Candy2RequestedLanguage { get; set; }
    public string? Candy3RequestedLanguage { get; set; }
    public int? JuiceValue { get; set; }
    public string? JuiceStatus { get; set; }
    public string? JuicePrompt { get; set; }
    public string? JuiceResponse { get; set; }
    public string? JuiceError { get; set; }
    public string? CandyStatus { get; set; }
    public string? CandyPrompt { get; set; }
    public string? CandyResponse { get; set; }
    public string? CandyError { get; set; }
    public string? CandyReasoningEffort { get; set; }
    public long? CandyReasoningTokens { get; set; }
    public long? CandyLatencyMs { get; set; }
    public string? Candy2Status { get; set; }
    public string? Candy3Status { get; set; }
    public string? Candy2Prompt { get; set; }
    public string? Candy3Prompt { get; set; }
    public string? Candy2Response { get; set; }
    public string? Candy3Response { get; set; }
    public string? Candy2Error { get; set; }
    public string? Candy3Error { get; set; }
    public long? Candy2ReasoningTokens { get; set; }
    public long? Candy3ReasoningTokens { get; set; }
    public long? Candy2LatencyMs { get; set; }
    public long? Candy3LatencyMs { get; set; }
    public DateTime? JuiceCheckedAt { get; set; }
    public DateTime? CandyCheckedAt { get; set; }
    public int Id { get; set; }
    public int SiteKeyId { get; set; }
    public string Name { get; set; } = "";
    public string? Protocol { get; set; }
    public bool Enabled { get; set; } = true;
    public bool IsFavorite { get; set; }
}
public static class Passwords
{
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 210000, HashAlgorithmName.SHA256, 32);
        return $"{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}";
    }
    public static bool Verify(string password, string encoded)
    {
        var parts = encoded.Split(':');
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(parts[0]), 210000, HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(actual, Convert.FromBase64String(parts[1]));
    }
}
