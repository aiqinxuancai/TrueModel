using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TrueModel;

AppContext.TryGetSwitch("TrueModel.Desktop", out var desktopDefault);
var windowsDesktopHost = desktopDefault && OperatingSystem.IsWindows();
if (args.Contains("--probe-stdin"))
{
    if (windowsDesktopHost) WindowsDesktopTray.AttachParentConsole();
    Console.InputEncoding = Encoding.UTF8;
    Console.OutputEncoding = new UTF8Encoding(false);
    using var input = System.Text.Json.JsonDocument.Parse(await Console.In.ReadToEndAsync());
    var request = input.RootElement;
    var engine = new ModelTraceClient(new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
    var bank = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "unified_bank.json"));
    var result = await engine.Test(request.GetProperty("base_url").GetString()!, request.GetProperty("api_key").GetString()!, request.GetProperty("model").GetString()!, bank, request.TryGetProperty("challenge_count", out var count) ? count.GetInt32() : 3, CancellationToken.None,
        request.TryGetProperty("candy_reasoning_effort", out var effort) ? effort.GetString() ?? "default" : "default",
        request.TryGetProperty("juice_reasoning_effort", out var juiceEffort) ? juiceEffort.GetString() ?? "default" : "default",
        protocol: request.TryGetProperty("protocol", out var proto) ? ApiProtocols.Normalize(proto.GetString()) : ApiProtocols.Auto);
    Console.WriteLine(result.GetRawText());
    return;
}
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory, WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot") });
var desktop = builder.Configuration.GetValue("Desktop:Enabled", desktopDefault);
if (windowsDesktopHost && !desktop) WindowsDesktopTray.AttachParentConsole();
if (desktop)
{
    // Bind once at an OS-assigned port, even when server endpoints are configured.
    builder.WebHost.UseUrls("http://127.0.0.1:0").PreferHostingUrls(true);
}
var data = Path.GetFullPath(builder.Configuration["DataDirectory"] ?? (desktop ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrueModel") : "data"));
var useTray = windowsDesktopHost && desktop && WindowsDesktopTray.IsAvailable;
if (useTray)
    AppDomain.CurrentDomain.UnhandledException += (_, e) =>
    {
        if (e.IsTerminating && e.ExceptionObject is Exception error) WindowsDesktopTray.ShowStartupError(error);
    };
using var tray = useTray ? WindowsDesktopTray.TryAcquire(data) : null;
if (useTray && tray is null) return;
Directory.CreateDirectory(data);
PythonSandbox.ProtectDataDirectory(data);
builder.Services.AddDbContext<AppDb>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Default") ?? $"Data Source={Path.Combine(data, "truemodel.db")}"));
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(data, "keys"))).SetApplicationName("TrueModel");
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "TrueModel.Session";
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();
builder.Services.AddHttpClient("probe", c => { c.Timeout = Timeout.InfiniteTimeSpan; c.MaxResponseContentBufferSize = 1_000_000; }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHostedService<DetectionWorker>();
builder.Services.AddHostedService<CandyWorker>();
// Resolve lazily: test hosts apply DataDirectory overrides only after the builder runs.
builder.Services.AddSingleton(sp => new WorldMapStore(Path.Combine(Path.GetFullPath(sp.GetRequiredService<IConfiguration>()["DataDirectory"] ?? data), "world-maps")));
builder.Services.AddSingleton<PythonSandbox>();
builder.Services.AddHostedService<WorldMapWorker>();
builder.Services.AddHostedService<CraneRidingWorker>();
builder.Services.AddSingleton<FingerprintEnrollmentWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FingerprintEnrollmentWorker>());
builder.Services.AddSingleton<DetectionControl>();
builder.Services.AddSingleton<JuiceHistory>();
builder.Services.AddHttpClient<ModelTraceClient>(c => c.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddHttpClient<DefaultBankUpdater>(c =>
{
    c.Timeout = TimeSpan.FromSeconds(60);
    c.MaxResponseContentBufferSize = 10_000_000;
    c.DefaultRequestHeaders.UserAgent.ParseAdd("TrueModel/1.0");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient("hlwy-baselines", c =>
{
    c.Timeout = TimeSpan.FromSeconds(30);
    c.MaxResponseContentBufferSize = 2_000_000;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton(sp =>
{
    var updater = new HlwyBaselineUpdater(sp.GetRequiredService<IHttpClientFactory>().CreateClient("hlwy-baselines"),
        Path.Combine(data, "hlwy-default-baselines.json"), sp.GetRequiredService<ILogger<HlwyBaselineUpdater>>());
    updater.LoadCache();
    return updater;
});
builder.Services.AddHostedService(sp => sp.GetRequiredService<HlwyBaselineUpdater>());
builder.Services.AddHttpClient<ModelDiscovery>(c => { c.Timeout = TimeSpan.FromSeconds(20); c.MaxResponseContentBufferSize = 2_000_000; })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddHttpClient<NotificationService>(c => { c.Timeout = TimeSpan.FromSeconds(15); c.MaxResponseContentBufferSize = 1_000_000; })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddAntiforgery(o => o.HeaderName = "X-CSRF-TOKEN");
var app = builder.Build();
bool passwordRequired;
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    await db.Database.EnsureCreatedAsync();
    // Upgrade databases created before configurable challenge counts existed.
    await db.Database.OpenConnectionAsync();
    using (var command = db.Database.GetDbConnection().CreateCommand())
    {
        command.CommandText = "PRAGMA table_info(Settings)";
        var hasCount = false;
        var hasCandyEffort = false;
        using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
            {
                hasCount |= reader.GetString(1) == "ChallengeCount";
                hasCandyEffort |= reader.GetString(1) == "CandyReasoningEffort";
            }
        if (!hasCandyEffort) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Settings ADD COLUMN CandyReasoningEffort TEXT NOT NULL DEFAULT 'default'");
        if (!hasCount) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Settings ADD COLUMN ChallengeCount INTEGER NOT NULL DEFAULT 3");
    }
    foreach (var table in new[] { "Settings", "Runs" })
    {
        using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"PRAGMA table_info({table})";
        var columns = new HashSet<string>();
        using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) columns.Add(reader.GetString(1));
        var additions = table == "Settings"
            ? new Dictionary<string, string> { ["AttributionLanguage"] = "TEXT NOT NULL DEFAULT 'zh'", ["CandyLanguage"] = "TEXT NOT NULL DEFAULT 'zh'", ["Candy2Language"] = "TEXT NOT NULL DEFAULT 'zh'", ["Candy3Language"] = "TEXT NOT NULL DEFAULT 'zh'", ["WorldMapLanguage"] = "TEXT NOT NULL DEFAULT 'zh'", ["CraneRidingLanguage"] = "TEXT NOT NULL DEFAULT 'zh'", ["CraneRidingReasoningEffort"] = "TEXT NOT NULL DEFAULT 'medium'", ["DetectionMethod"] = "TEXT NOT NULL DEFAULT 'modeltrace'", ["HlwySampleCount"] = "INTEGER NOT NULL DEFAULT 100", ["HlwyConcurrency"] = "INTEGER NOT NULL DEFAULT 5", ["ChallengeConcurrency"] = "INTEGER NOT NULL DEFAULT 3", ["HlwyAntiTarget"] = "INTEGER NOT NULL DEFAULT 0", ["HlwyBaselinesJson"] = "TEXT NOT NULL DEFAULT ''", ["JuiceReasoningEffort"] = "TEXT NOT NULL DEFAULT 'default'" }
            : new Dictionary<string, string> { ["DetectionSettingsJson"] = "TEXT NULL", ["BankSelectionJson"] = "TEXT NULL" };
        foreach (var column in additions)
            if (!columns.Contains(column.Key))
            {
                // Identifiers and types come exclusively from the fixed dictionaries above.
                command.CommandText = $"ALTER TABLE {table} ADD COLUMN {column.Key} {column.Value}";
                await command.ExecuteNonQueryAsync();
            }
    }
    using (var command = db.Database.GetDbConnection().CreateCommand())
    {
        command.CommandText = "PRAGMA table_info(Results)";
        var columns = new HashSet<string>();
        using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) columns.Add(reader.GetString(1));
        if (!columns.Contains("JuiceValue")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN JuiceValue INTEGER NULL");
        if (!columns.Contains("JuiceStatus")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN JuiceStatus TEXT NULL");
        if (!columns.Contains("JuicePrompt")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN JuicePrompt TEXT NULL");
        if (!columns.Contains("JuiceResponse")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN JuiceResponse TEXT NULL");
        if (!columns.Contains("JuiceError")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN JuiceError TEXT NULL");
        if (!columns.Contains("CandyStatus")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN CandyStatus TEXT NULL");
        if (!columns.Contains("CandyPrompt")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN CandyPrompt TEXT NULL");
        if (!columns.Contains("CandyResponse")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN CandyResponse TEXT NULL");
        if (!columns.Contains("CandyError")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN CandyError TEXT NULL");
        if (!columns.Contains("CandyReasoningEffort")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN CandyReasoningEffort TEXT NULL");
        if (!columns.Contains("CandyReasoningTokens")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN CandyReasoningTokens INTEGER NULL");
        if (!columns.Contains("CandyLatencyMs")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN CandyLatencyMs INTEGER NULL");
        if (!columns.Contains("Candy2Status")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy2Status TEXT NULL");
        if (!columns.Contains("Candy3Status")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy3Status TEXT NULL");
        if (!columns.Contains("Candy2Prompt")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy2Prompt TEXT NULL");
        if (!columns.Contains("Candy3Prompt")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy3Prompt TEXT NULL");
        if (!columns.Contains("Candy2Response")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy2Response TEXT NULL");
        if (!columns.Contains("Candy3Response")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy3Response TEXT NULL");
        if (!columns.Contains("Candy2Error")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy2Error TEXT NULL");
        if (!columns.Contains("Candy3Error")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy3Error TEXT NULL");
        if (!columns.Contains("Candy2ReasoningTokens")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy2ReasoningTokens INTEGER NULL");
        if (!columns.Contains("Candy3ReasoningTokens")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy3ReasoningTokens INTEGER NULL");
        if (!columns.Contains("Candy2LatencyMs")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy2LatencyMs INTEGER NULL");
        if (!columns.Contains("Candy3LatencyMs")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Results ADD COLUMN Candy3LatencyMs INTEGER NULL");
    }
    await db.Database.CloseConnectionAsync();
    await db.Database.OpenConnectionAsync();
    using (var command = db.Database.GetDbConnection().CreateCommand())
    {
        command.CommandText = "PRAGMA table_info(Models)";
        var columns = new HashSet<string>();
        using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) columns.Add(reader.GetString(1));
        if (!columns.Contains("IsFavorite")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN IsFavorite INTEGER NOT NULL DEFAULT 0");
        if (!columns.Contains("JuiceValue")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN JuiceValue INTEGER NULL");
        if (!columns.Contains("JuiceStatus")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN JuiceStatus TEXT NULL");
        if (!columns.Contains("JuicePrompt")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN JuicePrompt TEXT NULL");
        if (!columns.Contains("JuiceResponse")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN JuiceResponse TEXT NULL");
        if (!columns.Contains("JuiceError")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN JuiceError TEXT NULL");
        if (!columns.Contains("CandyStatus")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN CandyStatus TEXT NULL");
        if (!columns.Contains("CandyPrompt")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN CandyPrompt TEXT NULL");
        if (!columns.Contains("CandyResponse")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN CandyResponse TEXT NULL");
        if (!columns.Contains("CandyError")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN CandyError TEXT NULL");
        if (!columns.Contains("CandyReasoningEffort")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN CandyReasoningEffort TEXT NULL");
        if (!columns.Contains("CandyReasoningTokens")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN CandyReasoningTokens INTEGER NULL");
        if (!columns.Contains("CandyLatencyMs")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN CandyLatencyMs INTEGER NULL");
        if (!columns.Contains("Candy2Status")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy2Status TEXT NULL");
        if (!columns.Contains("Candy3Status")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy3Status TEXT NULL");
        if (!columns.Contains("Candy2Prompt")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy2Prompt TEXT NULL");
        if (!columns.Contains("Candy3Prompt")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy3Prompt TEXT NULL");
        if (!columns.Contains("Candy2Response")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy2Response TEXT NULL");
        if (!columns.Contains("Candy3Response")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy3Response TEXT NULL");
        if (!columns.Contains("Candy2Error")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy2Error TEXT NULL");
        if (!columns.Contains("Candy3Error")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy3Error TEXT NULL");
        if (!columns.Contains("Candy2ReasoningTokens")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy2ReasoningTokens INTEGER NULL");
        if (!columns.Contains("Candy3ReasoningTokens")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy3ReasoningTokens INTEGER NULL");
        if (!columns.Contains("Candy2LatencyMs")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy2LatencyMs INTEGER NULL");
        if (!columns.Contains("Candy3LatencyMs")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy3LatencyMs INTEGER NULL");
        if (!columns.Contains("CandyRefreshStatus")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN CandyRefreshStatus TEXT NULL");
        if (!columns.Contains("CandyRequestedEffort")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN CandyRequestedEffort TEXT NULL");
        if (!columns.Contains("CandyRequestedLanguage")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN CandyRequestedLanguage TEXT NULL");
        if (!columns.Contains("Candy2RequestedLanguage")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy2RequestedLanguage TEXT NULL");
        if (!columns.Contains("Candy3RequestedLanguage")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Candy3RequestedLanguage TEXT NULL");
        if (!columns.Contains("CandyCheckedAt")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN CandyCheckedAt TEXT NULL");
        if (!columns.Contains("JuiceCheckedAt")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN JuiceCheckedAt TEXT NULL");
        if (!columns.Contains("Protocol")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Models ADD COLUMN Protocol TEXT NULL");
    }
    using (var command = db.Database.GetDbConnection().CreateCommand())
    {
        command.CommandText = "PRAGMA table_info(Sites)";
        var hasProtocol = false;
        using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) hasProtocol |= reader.GetString(1) == "Protocol";
        if (!hasProtocol) await db.Database.ExecuteSqlRawAsync("ALTER TABLE Sites ADD COLUMN Protocol TEXT NOT NULL DEFAULT 'auto'");
    }
    await db.Database.CloseConnectionAsync();
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS JuiceMethodStatistics (
          Endpoint TEXT NOT NULL, Model TEXT NOT NULL, Method TEXT NOT NULL,
          Attempts INTEGER NOT NULL, Successes INTEGER NOT NULL, PRIMARY KEY (Endpoint, Model, Method));
        CREATE TABLE IF NOT EXISTS Notifications (
          Id INTEGER NOT NULL PRIMARY KEY, WebhookEnabled INTEGER NOT NULL, WebhookProtected TEXT NOT NULL,
          PushDeerEnabled INTEGER NOT NULL, PushDeerEndpoint TEXT NOT NULL, PushKeyProtected TEXT NOT NULL, OnlyFailures INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS NotificationDeliveries (
          Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, RunId INTEGER NULL, Channel TEXT NOT NULL,
          CreatedAt TEXT NOT NULL, Success INTEGER NOT NULL, Message TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS WorldMapRuns (
          Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ModelId INTEGER NOT NULL, ModelName TEXT NOT NULL, Status TEXT NOT NULL,
          Language TEXT NOT NULL, CreatedAt TEXT NOT NULL, CompletedAt TEXT NULL, LatencyMs INTEGER NULL, ReasoningTokens INTEGER NULL,
          LandCount INTEGER NULL, Prompt TEXT NULL, Response TEXT NULL, Script TEXT NULL, Output TEXT NULL, Error TEXT NULL);
        CREATE INDEX IF NOT EXISTS IX_WorldMapRuns_ModelId ON WorldMapRuns (ModelId);
        CREATE TABLE IF NOT EXISTS CraneRidingRuns (
          Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ModelId INTEGER NOT NULL, ModelName TEXT NOT NULL, Status TEXT NOT NULL,
          Language TEXT NOT NULL, CreatedAt TEXT NOT NULL, CompletedAt TEXT NULL, LatencyMs INTEGER NULL, ReasoningTokens INTEGER NULL,
          SimulatedContext INTEGER NOT NULL DEFAULT 0, ConversationJson TEXT NULL, ReasoningEffort TEXT NOT NULL DEFAULT 'default',
          Prompt TEXT NULL, Response TEXT NULL, Svg TEXT NULL, Error TEXT NULL);
        CREATE INDEX IF NOT EXISTS IX_CraneRidingRuns_ModelId ON CraneRidingRuns (ModelId);
        CREATE TABLE IF NOT EXISTS FingerprintBankSnapshots (Sha256 TEXT NOT NULL PRIMARY KEY, Json TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS FingerprintTasks (
          Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ModelId INTEGER NOT NULL, ModelName TEXT NOT NULL,
          SiteName TEXT NOT NULL, KeyName TEXT NOT NULL, TemplateName TEXT NOT NULL, TemplateSha256 TEXT NOT NULL,
          FingerprintModel TEXT NOT NULL, DisplayName TEXT NOT NULL, Family TEXT NOT NULL, Language TEXT NOT NULL,
          Total INTEGER NOT NULL, Collected INTEGER NOT NULL, Status TEXT NOT NULL, CreatedAt TEXT NOT NULL,
          CompletedAt TEXT NULL, Error TEXT NULL, ResultBankId INTEGER NULL, DestinationBankId INTEGER NULL);
        CREATE INDEX IF NOT EXISTS IX_FingerprintTasks_Status_Id ON FingerprintTasks (Status, Id);
        """);
    if (!await db.Notifications.AnyAsync()) db.Notifications.Add(new NotificationSettings());
    await db.Database.OpenConnectionAsync();
    using (var command = db.Database.GetDbConnection().CreateCommand())
    {
        command.CommandText = "PRAGMA table_info(FingerprintTasks)";
        var hasDestination = false;
        using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) hasDestination |= reader.GetString(1) == "DestinationBankId";
        if (!hasDestination) await db.Database.ExecuteSqlRawAsync("ALTER TABLE FingerprintTasks ADD COLUMN DestinationBankId INTEGER NULL");
    }
    using (var command = db.Database.GetDbConnection().CreateCommand())
    {
        command.CommandText = "PRAGMA table_info(CraneRidingRuns)";
        var columns = new HashSet<string>();
        using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) columns.Add(reader.GetString(1));
        if (!columns.Contains("SimulatedContext")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE CraneRidingRuns ADD COLUMN SimulatedContext INTEGER NOT NULL DEFAULT 0");
        if (!columns.Contains("ConversationJson")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE CraneRidingRuns ADD COLUMN ConversationJson TEXT NULL");
        if (!columns.Contains("ReasoningEffort")) await db.Database.ExecuteSqlRawAsync("ALTER TABLE CraneRidingRuns ADD COLUMN ReasoningEffort TEXT NOT NULL DEFAULT 'default'");
    }
    using (var command = db.Database.GetDbConnection().CreateCommand())
    {
        command.CommandText = "PRAGMA table_info(Banks)";
        var hasDefault = false;
        using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) hasDefault |= reader.GetString(1) == "IsDefault";
        if (!hasDefault)
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE Banks ADD COLUMN IsDefault INTEGER NOT NULL DEFAULT 0");
            // Identify the original seeded bank, not subsequent imports or downloaded copies.
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE Banks SET IsDefault = 1 WHERE Id = (
                    SELECT Id FROM Banks WHERE
                    (Name = 'ModelTrace 60949ef' AND Sha256 = 'B25D306B1A40FE489469C0FFF6B11C74A87A1F12BC6A461270201EED884034EF') OR
                    (Name = 'ModelTrace 55a2e4a' AND Sha256 = '6A678E6C73EB015C1C507D61CDD1313B41916D55186BB65920D1BF119EC5009E')
                    ORDER BY Id LIMIT 1)
                """);
        }
    }
    await db.Database.CloseConnectionAsync();
    var defaultJson = await File.ReadAllTextAsync(Path.Combine(app.Environment.ContentRootPath, "Assets", "unified_bank.json"));
    var defaultHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(defaultJson)));
    if (!await db.Banks.AnyAsync(b => b.IsDefault))
    {
        Attribution.Validate(defaultJson);
        db.Banks.Add(new FingerprintBank { Name = DefaultBanks.EmbeddedName, Json = defaultJson, Active = true, IsDefault = true, Sha256 = defaultHash });
    }
    if (!await db.Settings.AnyAsync()) db.Settings.Add(new AppSettings());
    var hasAdministrator = await db.Administrators.AnyAsync();
    var password = app.Configuration["Admin:Password"];
    if (!hasAdministrator && !string.IsNullOrEmpty(password))
    {
        if (password.Length < 12)
            throw new InvalidOperationException("Set Admin__Password to at least 12 characters.");
        db.Administrators.Add(new Administrator { Username = app.Configuration["Admin:Username"] ?? "admin", PasswordHash = Passwords.Hash(password) });
        hasAdministrator = true;
    }
    var requirePasswordByDefault = hasAdministrator && (!desktop || !string.IsNullOrEmpty(password));
    passwordRequired = app.Configuration.GetValue<bool?>("Admin:RequirePassword") ?? requirePasswordByDefault;
    if (passwordRequired && !hasAdministrator)
        throw new InvalidOperationException("Set Admin__Password to at least 12 characters to enable password authentication.");
    await db.SaveChangesAsync();
    // Preserve the single-bank selection of detections queued before bank snapshots existed.
    await db.Database.ExecuteSqlRawAsync("""
        INSERT OR IGNORE INTO FingerprintBankSnapshots (Sha256, Json)
        SELECT b.Sha256, b.Json FROM Banks b WHERE EXISTS (
            SELECT 1 FROM Runs r WHERE r.BankId = b.Id AND r.Status = 'Queued' AND r.BankSelectionJson IS NULL);
        UPDATE Runs SET BankSelectionJson = (
            SELECT json_array(json_object('Id', b.Id, 'Sha256', b.Sha256)) FROM Banks b WHERE b.Id = Runs.BankId)
        WHERE Status = 'Queued' AND BankId <> 0 AND BankSelectionJson IS NULL;
        """);
    // v6 cannot score a legacy-format default bank, so replace it in place (same ID). Queued runs keep their snapshots,
    // and a v6 default (embedded or downloaded) is never replaced.
    var currentDefault = await db.Banks.SingleOrDefaultAsync(b => b.IsDefault);
    if (currentDefault is not null && !Attribution.IsV6(currentDefault.Json))
    {
        Attribution.Validate(defaultJson);
        currentDefault.Name = DefaultBanks.EmbeddedName;
        currentDefault.Json = defaultJson;
        currentDefault.Sha256 = defaultHash;
        currentDefault.ImportedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }
}
if (desktop)
{
    app.Use((context, next) =>
    {
        var host = context.Request.Host.Host;
        if (host == "127.0.0.1" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return next(context);
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return Task.CompletedTask;
    });
}
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(context.Request.Method))
    {
        try { await context.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>().ValidateRequestAsync(context); }
        catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException) { context.Response.StatusCode = 400; return; }
    }
    await next(context);
});
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/api/session", (HttpContext c, Microsoft.AspNetCore.Antiforgery.IAntiforgery csrf) => Results.Ok(new
{
    authenticated = c.User.Identity?.IsAuthenticated ?? false,
    passwordRequired,
    token = csrf.GetAndStoreTokens(c).RequestToken
}));
var api = app.MapGroup("/api");
if (passwordRequired)
{
    api.RequireAuthorization();
    app.MapPost("/api/login", async (LoginRequest input, AppDb db, HttpContext c) =>
    {
        var admin = await db.Administrators.SingleOrDefaultAsync();
        if (admin is null || input.Username != admin.Username || !Passwords.Verify(input.Password, admin.PasswordHash))
        { await Task.Delay(800); return Results.Unauthorized(); }
        await c.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, admin.Username)], CookieAuthenticationDefaults.AuthenticationScheme)));
        return Results.NoContent();
    });
    api.MapPost("/logout", async (HttpContext c) => { await c.SignOutAsync(); return Results.NoContent(); });
}
api.MapGet("/notifications", async (AppDb db) => await db.Notifications.Select(n => new { n.WebhookEnabled, WebhookConfigured = n.WebhookProtected != "", n.PushDeerEnabled, n.PushDeerEndpoint, PushKeyConfigured = n.PushKeyProtected != "", n.OnlyFailures }).SingleAsync());
api.MapGet("/notifications/deliveries", async (AppDb db) => await db.NotificationDeliveries.OrderByDescending(n => n.Id).Take(30).ToArrayAsync());
api.MapPut("/notifications", async (NotificationInput input, AppDb db, IDataProtectionProvider provider) =>
{
    var settings = await db.Notifications.SingleAsync();
    var protector = provider.CreateProtector("Notifications.v1");
    if ((!string.IsNullOrEmpty(input.WebhookUrl) && !NotificationService.ValidEndpoint(input.WebhookUrl)) || !NotificationService.ValidEndpoint(input.PushDeerEndpoint)) return Results.BadRequest(new { error = "请输入有效的 HTTP/HTTPS 通知地址" });
    var webhook = input.ClearWebhook ? "" : !string.IsNullOrEmpty(input.WebhookUrl) ? protector.Protect(input.WebhookUrl) : settings.WebhookProtected;
    var pushkey = input.ClearPushKey ? "" : !string.IsNullOrEmpty(input.PushKey) ? protector.Protect(input.PushKey) : settings.PushKeyProtected;
    if ((input.WebhookEnabled && webhook == "") || (input.PushDeerEnabled && pushkey == "")) return Results.BadRequest(new { error = "启用通道前请填写地址或 PushKey" });
    settings.WebhookEnabled = input.WebhookEnabled; settings.WebhookProtected = webhook; settings.PushDeerEnabled = input.PushDeerEnabled;
    settings.PushDeerEndpoint = input.PushDeerEndpoint; settings.PushKeyProtected = pushkey; settings.OnlyFailures = input.OnlyFailures;
    await db.SaveChangesAsync(); return Results.NoContent();
});
api.MapPost("/notifications/test", async (AppDb db, NotificationService sender, CancellationToken token) =>
{
    var settings = await db.Notifications.SingleAsync(token);
    if (!settings.WebhookEnabled && !settings.PushDeerEnabled) return Results.BadRequest(new { error = "请先启用并保存通知通道" });
    await sender.Deliver(db, settings, new("test", null, "Completed", 1000, 1, 1, [new("测试站点", "测试 Key", "测试模型", "Success", 1000, "示例归因", .9)]), token);
    return Results.Ok(await db.NotificationDeliveries.OrderByDescending(n => n.Id).Take(2).ToArrayAsync(token));
});
api.MapGet("/sites", async (AppDb db) => await db.Sites.AsNoTracking().Select(s => new
{
    s.Id, s.Name, s.BaseUrl, s.Protocol, s.Enabled,
    Keys = s.Keys.Select(k => new { k.Id, k.Name, k.Enabled, Mask = "********", Models = k.Models.Select(m => new { m.Id, m.Name, m.Protocol, m.Enabled, m.IsFavorite, m.JuiceValue, m.JuiceStatus, m.JuicePrompt, m.JuiceResponse, m.JuiceError, m.JuiceCheckedAt, m.CandyStatus, m.CandyPrompt, m.CandyResponse, m.CandyError, m.CandyReasoningEffort, m.CandyReasoningTokens, m.CandyLatencyMs, m.Candy2Status, m.Candy2Prompt, m.Candy2Response, m.Candy2Error, m.Candy2ReasoningTokens, m.Candy2LatencyMs, m.Candy3Status, m.Candy3Prompt, m.Candy3Response, m.Candy3Error, m.Candy3ReasoningTokens, m.Candy3LatencyMs, m.CandyCheckedAt, m.CandyRefreshStatus, m.CandyRequestedEffort }) })
}).ToListAsync());
api.MapPost("/sites", async (SiteInput input, AppDb db) =>
{
    if (string.IsNullOrWhiteSpace(input.Name) || !Uri.TryCreate(input.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query)) return Results.BadRequest(new { error = "Invalid site name or HTTP URL" });
    if (input.Protocol is not null && !ApiProtocols.IsValid(input.Protocol)) return Results.BadRequest(new { error = "不支持的接口协议" });
    var site = new Site { Name = input.Name.Trim(), BaseUrl = input.BaseUrl.TrimEnd('/'), Protocol = ApiProtocols.Normalize(input.Protocol), Enabled = input.Enabled };
    db.Sites.Add(site); await db.SaveChangesAsync(); return Results.Ok(new { site.Id });
});
api.MapPut("/sites/{id:int}", async (int id, SiteUpdateInput input, AppDb db, CancellationToken token) =>
{
    var name = input.Name?.Trim();
    var baseUrl = input.BaseUrl?.Trim().TrimEnd('/');
    if (string.IsNullOrEmpty(name)) return Results.BadRequest(new { error = "站点名称不能为空" });
    if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
        || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        return Results.BadRequest(new { error = "请输入有效的 HTTP/HTTPS Base URL，不能包含用户名、密码、查询参数或片段" });
    if (input.Protocol is not null && !ApiProtocols.IsValid(input.Protocol))
        return Results.BadRequest(new { error = "不支持的接口协议" });
    var updated = input.Protocol is null
        ? await db.Sites.Where(s => s.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(site => site.Name, name).SetProperty(site => site.BaseUrl, baseUrl!), token)
        : await db.Sites.Where(s => s.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(site => site.Name, name).SetProperty(site => site.BaseUrl, baseUrl!).SetProperty(site => site.Protocol, input.Protocol), token);
    return updated == 0 ? Results.NotFound(new { error = "站点不存在" }) : Results.NoContent();
});
api.MapDelete("/sites/{id:int}", async (int id, AppDb db, DetectionControl control) => { await control.Delete(db, siteId: id); return Results.NoContent(); });
api.MapPost("/sites/{id:int}/keys", async (int id, KeyInput input, AppDb db, IDataProtectionProvider protection) =>
{
    if (!await db.Sites.AnyAsync(s => s.Id == id)) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Value)) return Results.BadRequest();
    var key = new SiteKey { SiteId = id, Name = input.Name.Trim(), ProtectedValue = protection.CreateProtector("ApiKeys.v1").Protect(input.Value.Trim()) };
    db.Keys.Add(key); await db.SaveChangesAsync(); return Results.Ok(new { key.Id });
});
api.MapPost("/keys/{id:int}/models", async (int id, ModelInput input, AppDb db) =>
{
    if (!await db.Keys.AnyAsync(k => k.Id == id)) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(input.Name)) return Results.BadRequest();
    if (!ApiProtocols.IsValidModelOverride(input.Protocol)) return Results.BadRequest(new { error = "不支持的接口协议" });
    if (await db.Models.AnyAsync(m => m.SiteKeyId == id && m.Name == input.Name.Trim())) return Results.Conflict();
    var model = new MonitoredModel { SiteKeyId = id, Name = input.Name.Trim(), Protocol = ApiProtocols.NormalizeModelOverride(input.Protocol) }; db.Models.Add(model); await db.SaveChangesAsync(); return Results.Ok(new { model.Id });
});
api.MapPut("/keys/{id:int}", async (int id, KeyRenameInput input, AppDb db, CancellationToken token) =>
{
    var name = input.Name?.Trim();
    if (string.IsNullOrEmpty(name)) return Results.BadRequest(new { error = "Key 名称不能为空" });
    if (name.Length > 200) return Results.BadRequest(new { error = "Key 名称不能超过 200 个字符" });
    var updated = await db.Keys.Where(k => k.Id == id).ExecuteUpdateAsync(s => s.SetProperty(k => k.Name, name), token);
    return updated == 0 ? Results.NotFound(new { error = "Key 不存在" }) : Results.NoContent();
});
api.MapDelete("/keys/{id:int}", async (int id, AppDb db, DetectionControl control) => { await control.Delete(db, keyId: id); return Results.NoContent(); });
api.MapPost("/keys/{id:int}/discover-models", async (int id, AppDb db, IDataProtectionProvider protection, ModelDiscovery discovery, HttpContext context, CancellationToken token) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var key = await db.Keys.AsNoTracking().SingleOrDefaultAsync(k => k.Id == id, token);
    if (key is null) return Results.NotFound(new { error = "Key 不存在" });
    var site = await db.Sites.AsNoTracking().SingleAsync(s => s.Id == key.SiteId, token);
    try
    {
        var value = protection.CreateProtector("ApiKeys.v1").Unprotect(key.ProtectedValue);
        return Results.Ok(new { models = await discovery.Fetch(site.BaseUrl, value, token, site.Protocol) });
    }
    catch (ModelDiscoveryException e) { return Results.Json(new { error = e.Message }, statusCode: 502); }
    catch (CryptographicException) { return Results.BadRequest(new { error = "无法解密 Key，请重新配置" }); }
});
api.MapPost("/keys/{id:int}/models/batch", async (int id, ModelBatchInput input, AppDb db, CancellationToken token) =>
{
    if (input.Names is null || input.Names.Length is < 1 or > 500 || input.Names.Any(string.IsNullOrWhiteSpace))
        return Results.BadRequest(new { error = "请选择 1–500 个模型" });
    if (!ApiProtocols.IsValidModelOverride(input.Protocol))
        return Results.BadRequest(new { error = "不支持的接口协议" });
    var protocol = ApiProtocols.NormalizeModelOverride(input.Protocol);
    await using var transaction = await db.Database.BeginTransactionAsync(token);
    if (!await db.Keys.AnyAsync(k => k.Id == id, token)) return Results.NotFound(new { error = "Key 不存在" });
    var names = input.Names.Select(n => n.Trim()).Distinct(StringComparer.Ordinal).ToArray();
    var existing = await db.Models.Where(m => m.SiteKeyId == id).Select(m => m.Name).ToArrayAsync(token);
    var additions = names.Except(existing, StringComparer.Ordinal).Select(name => new MonitoredModel { SiteKeyId = id, Name = name, Protocol = protocol }).ToArray();
    db.Models.AddRange(additions);
    await db.SaveChangesAsync(token);
    await transaction.CommitAsync(token);
    return Results.Ok(new { added = additions.Length, skipped = names.Length - additions.Length });
});
api.MapDelete("/models/{id:int}", async (int id, AppDb db, DetectionControl control) => { await control.Delete(db, modelId: id); return Results.NoContent(); });
api.MapModelManagement();
api.MapGet("/juice-methods", () => JuiceProbe.Methods);
api.MapPost("/models/{id:int}/juice", async (int id, string? methodId, AppDb db, ModelTraceClient client, IDataProtectionProvider protection, CancellationToken token) =>
{
    if (methodId is not null && !JuiceProbe.Methods.Any(m => m.Id == methodId))
        return Results.BadRequest(new { error = "未知的 Juice 检测方法" });
    var target = await (from m in db.Models join k in db.Keys on m.SiteKeyId equals k.Id join s in db.Sites on k.SiteId equals s.Id
        where m.Id == id select new { Model = m, k.ProtectedValue, s.BaseUrl, SiteProtocol = s.Protocol, ModelProtocol = m.Protocol }).SingleOrDefaultAsync(token);
    if (target is null) return Results.NotFound();
    if (!JuiceProbe.Supports(target.Model.Name)) return Results.BadRequest(new { error = "仅 GPT 模型支持 Juice 检测" });
    string key;
    try { key = protection.CreateProtector("ApiKeys.v1").Unprotect(target.ProtectedValue); }
    catch (CryptographicException) { return Results.BadRequest(new { error = "无法解密 Key，请重新配置" }); }
    var effort = await db.Settings.Select(s => s.JuiceReasoningEffort).SingleAsync(token);
    var result = await client.ProbeJuice(target.BaseUrl, key, target.Model.Name, token, methodId, effort, ApiProtocols.Effective(target.SiteProtocol, target.ModelProtocol));
    var value = result.GetValueOrDefault("juice_value") as int?;
    var status = result.GetValueOrDefault("juice_status") as string;
    var prompt = result.GetValueOrDefault("juice_prompt") as string;
    var reply = result.GetValueOrDefault("juice_response") as string;
    var error = result.GetValueOrDefault("juice_error") as string;
    var checkedAt = DateTime.UtcNow;
    var updated = await db.Models.Where(m => m.Id == id && m.Name == target.Model.Name).ExecuteUpdateAsync(s => s
        .SetProperty(m => m.JuiceValue, value).SetProperty(m => m.JuicePrompt, prompt).SetProperty(m => m.JuiceResponse, reply).SetProperty(m => m.JuiceError, error).SetProperty(m => m.JuiceStatus, status).SetProperty(m => m.JuiceCheckedAt, checkedAt), token);
    return updated == 0 ? Results.NotFound() : Results.Ok(new { juiceValue = value, juiceStatus = status, juicePrompt = prompt, juiceResponse = reply, juiceError = error, juiceCheckedAt = checkedAt });
});
api.MapPost("/models/{id:int}/candy", async (int id, AppDb db, CancellationToken token) =>
{
    if (!await db.Models.AnyAsync(m => m.Id == id, token)) return Results.NotFound();
    var settings = await db.Settings.AsNoTracking().SingleAsync(token);
    var effort = settings.CandyReasoningEffort;
    var updated = await db.Models.Where(m => m.Id == id && m.CandyRefreshStatus != "Queued" && m.CandyRefreshStatus != "Running")
        .ExecuteUpdateAsync(s => s.SetProperty(m => m.CandyRefreshStatus, "Queued").SetProperty(m => m.CandyRequestedEffort, effort).SetProperty(m => m.CandyRequestedLanguage, settings.CandyLanguage).SetProperty(m => m.Candy2RequestedLanguage, settings.Candy2Language).SetProperty(m => m.Candy3RequestedLanguage, settings.Candy3Language), token);
    if (updated == 0) return Results.Conflict(new { error = "糖果检测已在队列中或运行中，请勿重复提交" });
    return Results.Accepted("/api/sites", new { candyRefreshStatus = "Queued", candyRequestedEffort = effort });
});
api.MapWorldMaps();
api.MapCraneRides();
api.MapFingerprintTasks();
api.MapPost("/candy/refresh-all", async (AppDb db, CancellationToken token) =>
{
    var settings = await db.Settings.AsNoTracking().SingleAsync(token);
    var effort = settings.CandyReasoningEffort;
    var queued = await db.Models.Where(m => m.CandyRefreshStatus != "Queued" && m.CandyRefreshStatus != "Running")
        .ExecuteUpdateAsync(s => s.SetProperty(m => m.CandyRefreshStatus, "Queued").SetProperty(m => m.CandyRequestedEffort, effort).SetProperty(m => m.CandyRequestedLanguage, settings.CandyLanguage).SetProperty(m => m.Candy2RequestedLanguage, settings.Candy2Language).SetProperty(m => m.Candy3RequestedLanguage, settings.Candy3Language), token);
    return Results.Accepted("/api/sites", new { queued });
});
api.MapPost("/detect", async (DetectionScope input, AppDb db, DetectionControl control, HlwyBaselineUpdater baselines) =>
{
    await control.Gate.WaitAsync();
    try { var run = await DetectionJobs.Enqueue(db, input, "Manual", baselines); return Results.Accepted($"/api/runs/{run.Id}", new { run.Id }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
    finally { control.Gate.Release(); }
});
api.MapGet("/runs", async (AppDb db, DetectionControl control, CancellationToken token) =>
{
    (int RunId, int ModelId)[] active;
    await control.Gate.WaitAsync(token);
    try { active = control.Active.Keys.ToArray(); }
    finally { control.Gate.Release(); }
    var runs = await db.Runs.AsNoTracking().OrderByDescending(r => r.Id).Take(100).Select(r => new { r.Id, r.StartedAt, r.CompletedAt, r.Status, r.Source, r.Total, r.Completed, r.BankId, r.BankSelectionJson, r.TargetsJson }).ToArrayAsync(token);
    var ids = runs.Select(r => r.Id).ToArray();
    var completedTargets = await db.Results.AsNoTracking().Where(r => ids.Contains(r.RunId))
        .Select(r => new { r.RunId, r.ModelId }).ToArrayAsync(token);
    var completedLookup = completedTargets.ToLookup(r => r.RunId, r => r.ModelId);
    var failures = await db.Results.AsNoTracking().Where(r => ids.Contains(r.RunId) && (r.Status == "Failed" || r.Status == "Timeout" || r.Status == "Cancelled" || r.Status == "Interrupted"))
        .OrderByDescending(r => r.Id).Select(r => new { r.Id, r.RunId, r.SiteName, r.KeyName, r.ModelName, r.Status, r.StatusCode, r.Error, r.ResponsesJson }).ToArrayAsync(token);
    var lookup = failures.ToLookup(r => r.RunId);
    return Results.Ok(runs.Select(run => new
    {
        run.Id, run.StartedAt, run.CompletedAt, run.Status, run.Source, run.Total, run.Completed, run.BankId,
        BankIds = run.BankSelectionJson is null ? (run.BankId == 0 ? [] : new[] { run.BankId })
            : JsonSerializer.Deserialize<FingerprintBankReference[]>(run.BankSelectionJson)!.Select(b => b.Id).ToArray(),
        CompletedModelIds = completedLookup[run.Id].Distinct(),
        ActiveModelIds = active.Where(t => t.RunId == run.Id).Select(t => t.ModelId),
        Targets = System.Text.Json.JsonSerializer.Deserialize<Target[]>(run.TargetsJson)?.Select(t => new { t.ModelId, t.ModelName, t.KeyName, t.SiteName }),
        Failures = lookup[run.Id].Select(r => new { r.Id, r.SiteName, r.KeyName, r.ModelName, Reason = FailureReasons.Describe(r.Status, r.StatusCode, r.Error, r.ResponsesJson) })
    }));
});
api.MapPost("/runs/{id:int}/cancel", async (int id, AppDb db, DetectionControl control) =>
{
    await control.Gate.WaitAsync();
    try
    {
        await db.Runs.Where(r => r.Id == id && (r.Status == "Running" || r.Status == "Queued")).ExecuteUpdateAsync(s => s.SetProperty(r => r.CancelRequested, true));
        foreach (var entry in control.Active.Where(e => e.Key.RunId == id)) await entry.Value.CancelAsync();
    }
    finally { control.Gate.Release(); }
    return Results.NoContent();
});
api.MapGet("/results", async (int? runId, int? modelId, bool? perModel, AppDb db) =>
{
    var query = db.Results.AsNoTracking().Where(r => (runId == null || r.RunId == runId) && (modelId == null || r.ModelId == modelId));
    if (perModel == true)
        return await query.Where(r => db.Models.Any(m => m.Id == r.ModelId && m.Name == r.ModelName) && db.Results.Count(newer => newer.ModelId == r.ModelId && newer.ModelName == r.ModelName && newer.Id > r.Id) < 10).OrderByDescending(r => r.Id).ToArrayAsync();
    return await query.OrderByDescending(r => r.Id).Take(200).ToArrayAsync();
});
api.MapGet("/banks", async (AppDb db) => await db.Banks.OrderByDescending(b => b.IsDefault).ThenByDescending(b => b.Id)
    .Select(b => new { b.Id, b.Name, b.Sha256, b.ImportedAt, b.IsDefault, Active = b.IsDefault || b.Active }).ToArrayAsync());
api.MapPost("/banks/update-default", async (AppDb db, DefaultBankUpdater updater, CancellationToken token) =>
{
    try { return Results.Ok(await updater.Update(db, token)); }
    catch (OperationCanceledException) when (!token.IsCancellationRequested)
    { return Results.Json(new { error = "连接 GitHub 超时，请稍后重试" }, statusCode: 504); }
    catch (HttpRequestException)
    { return Results.Json(new { error = "无法从 GitHub 下载指纹库（网络异常或请求限流），请稍后重试" }, statusCode: 502); }
    catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
    { return Results.BadRequest(new { error = "GitHub 指纹库格式不兼容或内容无效，未保存更新" }); }
});
api.MapGet("/hlwy/baselines", async (AppDb db, HlwyBaselineUpdater updater) =>
{
    var custom = (await db.Settings.AsNoTracking().SingleAsync()).HlwyBaselinesJson;
    return Results.Ok(new { customJson = custom, custom = !string.IsNullOrWhiteSpace(custom),
        models = updater.Baselines(custom).Select(b => b.GetProperty("name").GetString()),
        defaultCount = updater.Baselines("").Length });
});
api.MapPost("/hlwy/baselines/update", async (HlwyBaselineUpdater updater, CancellationToken token) =>
{
    try { await updater.RefreshAsync(token); return Results.Ok(new { count = updater.Baselines("").Length }); }
    catch (OperationCanceledException) when (!token.IsCancellationRequested)
    { return Results.Json(new { error = "连接 GitHub 超时，已保留原有基准" }, statusCode: 504); }
    catch (HttpRequestException)
    { return Results.Json(new { error = "无法从 GitHub 下载基准，已保留原有基准，请稍后重试" }, statusCode: 502); }
    catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or OverflowException)
    { return Results.BadRequest(new { error = "上游基准格式无效，未保存更新" }); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    { return Results.Json(new { error = "基准缓存写入失败，已保留原有基准" }, statusCode: 500); }
});
api.MapPut("/hlwy/baselines", async (HlwyBaselineInput input, AppDb db) =>
{
    if (input.Json is null) return Results.BadRequest(new { error = "请提供基准 JSON，留空恢复默认" });
    try { HlwyFingerprint.Baselines(input.Json); }
    catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
    { return Results.BadRequest(new { error = "HLWY 基准格式无效，需要名称、355 项分布及 stats.mode。" }); }
    await db.Settings.ExecuteUpdateAsync(s => s.SetProperty(x => x.HlwyBaselinesJson, input.Json));
    return Results.NoContent();
});
api.MapGet("/banks/{id:int}", async (int id, AppDb db) =>
{
    var bank = await db.Banks.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id);
    if (bank is null) return Results.NotFound();
    try
    {
        using var document = JsonDocument.Parse(bank.Json);
        var root = document.RootElement;
        return Results.Ok(new { bank.Id, bank.Name, bank.Sha256, bank.ImportedAt, bank.IsDefault, Active = bank.IsDefault || bank.Active,
            builtAt = root.TryGetProperty("built_at", out var built) ? built.GetString() : null,
            models = root.GetProperty("models").EnumerateArray().Select(m => new { id = m.GetProperty("id").GetString(), displayName = m.GetProperty("display_name").GetString(),
                family = m.TryGetProperty("family", out var f) ? f.GetString() : "models", responseCount = m.TryGetProperty("response_count", out var c) ? c.GetInt32() : 0,
                validNumberCount = m.TryGetProperty("valid_number_count", out var n) ? n.GetInt32() : 0 }).ToArray() });
    }
    catch (JsonException) { return Results.BadRequest(new { error = "指纹库内容损坏" }); }
});
api.MapDelete("/banks/{id:int}", async (int id, AppDb db) =>
{
    var bank = await db.Banks.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id);
    if (bank is null) return Results.NotFound();
    if (bank.IsDefault) return Results.Conflict(new { error = "默认指纹库由上游维护" });
    await db.Banks.Where(b => b.Id == id).ExecuteDeleteAsync();
    return Results.NoContent();
});
api.MapPost("/banks/{id:int}/models", async (int id, ManualFingerprintInput input, AppDb db) =>
{
    var bank = await db.Banks.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id);
    if (bank is null) return Results.NotFound();
    if (bank.IsDefault) return Results.Conflict(new { error = "请在自定义库中新增指纹" });
    if (string.IsNullOrWhiteSpace(input.Model) || string.IsNullOrWhiteSpace(input.DisplayName) || string.IsNullOrWhiteSpace(input.Family) || input.Counts is null || input.Counts.Length != 355 || input.Counts.Any(x => x < 0))
        return Results.BadRequest(new { error = "模型信息必填，counts 必须是 355 个非负整数" });
    var totalCount = input.Counts.Sum(x => (long)x);
    if (totalCount is < 80 or > 1_000_000) return Results.BadRequest(new { error = "counts 总数必须在 80 到 1000000 之间" });
    var total = (int)totalCount;
    try
    {
        var text = string.Join(',', input.Counts.SelectMany((count, i) => Enumerable.Repeat(i + 1, count)));
        var json = Attribution.Enroll(bank.Json, input.Model.Trim(), input.DisplayName.Trim(), input.Family.Trim(), [new(text, total), new(text, total), new(text, total)]);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        var updated = await db.Banks.Where(b => b.Id == id && b.Sha256 == bank.Sha256)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Json, json).SetProperty(b => b.Sha256, hash));
        return updated == 1 ? Results.Ok(new { bank.Id }) : Results.Conflict(new { error = "指纹库已变更，请刷新后重试" });
    }
    catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException) { return Results.BadRequest(new { error = "无法生成指纹，请检查基础库或 counts" }); }
});
api.MapDelete("/banks/{id:int}/models/{modelId}", async (int id, string modelId, AppDb db) =>
{
    var bank = await db.Banks.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id);
    if (bank is null) return Results.NotFound();
    if (bank.IsDefault) return Results.Conflict(new { error = "默认指纹库由上游维护" });
    try
    {
        var root = JsonNode.Parse(bank.Json)!;
        var models = root["models"]!.AsArray();
        var match = models.Select((m, i) => (m, i)).SingleOrDefault(x => x.m?["id"]?.GetValue<string>() == modelId);
        var index = match.m is null ? -1 : match.i;
        if (index < 0) return Results.NotFound();
        models.RemoveAt(index); root["robust"]!["model_order"]!.AsArray().RemoveAt(index);
        foreach (var name in new[] { "hellinger", "ordered_blocks" })
        {
            var artifact = root["robust"]![name]!;
            artifact["centroids"]!.AsArray().RemoveAt(index);
            if (name == "ordered_blocks") foreach (var environment in artifact["environment_centroids"]!.AsArray()) environment!.AsArray().RemoveAt(index);
        }
        var json = root.ToJsonString();
        Attribution.Validate(json, allowIncomplete: true);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        var hasModels = models.Count > 0;
        var updated = await db.Banks.Where(b => b.Id == id && b.Sha256 == bank.Sha256).ExecuteUpdateAsync(s => s
            .SetProperty(b => b.Json, json).SetProperty(b => b.Sha256, hash).SetProperty(b => b.Active, b => hasModels && b.Active));
        return updated == 1 ? Results.NoContent() : Results.Conflict(new { error = "指纹库已变更，请刷新后重试" });
    }
    catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException) { return Results.BadRequest(new { error = "指纹库内容损坏，无法删除" }); }
});
api.MapGet("/banks/{id:int}/export", async (int id, AppDb db) => { var bank = await db.Banks.FindAsync(id); return bank is null ? Results.NotFound() : Results.File(Encoding.UTF8.GetBytes(bank.Json), "application/json", $"bank-{id}.json"); });
api.MapPost("/banks/empty", async (EmptyBankInput input, AppDb db, CancellationToken token) =>
{
    if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 200)
        return Results.BadRequest(new { error = "请填写指纹库名称（最多 200 字符）" });
    // Custom banks use the fixed legacy feature space (the v6 default bank cannot be extended without retraining).
    var json = Attribution.CreateEmptyBank(Attribution.LegacyBank);
    var bank = new FingerprintBank { Name = input.Name.Trim(), Json = json,
        Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))) };
    db.Banks.Add(bank);
    await db.SaveChangesAsync(token);
    return Results.Ok(new { bank.Id });
});
api.MapPost("/banks", async (BankInput input, AppDb db) =>
{
    if (string.IsNullOrWhiteSpace(input.Name) || input.Json.Length > 10_000_000) return Results.BadRequest();
    try
    {
        if (Attribution.IsV6(input.Json))
            return Results.BadRequest(new { error = "v6 指纹库只能作为默认库使用；请在指纹库页面点击“从上游更新默认库”" });
        Attribution.Validate(input.Json, allowIncomplete: true);
    }
    catch (Exception e) when (e is System.Text.Json.JsonException or FormatException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException) { return Results.BadRequest(new { error = "Invalid ModelTrace bank" }); }
    var bank = new FingerprintBank { Name = input.Name, Json = input.Json, Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.Json))) };
    db.Banks.Add(bank); await db.SaveChangesAsync(); return Results.Ok(new { bank.Id });
});
api.MapPost("/banks/{id:int}/activate", async (int id, AppDb db) =>
{
    var bank = await db.Banks.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id);
    if (bank is null) return Results.NotFound();
    if (bank.IsDefault) return Results.NoContent();
    using var document = JsonDocument.Parse(bank.Json);
    if (document.RootElement.GetProperty("models").GetArrayLength() == 0)
        return Results.Conflict(new { error = "添加至少一个模型指纹后即可启用联合匹配" });
    var updated = await db.Banks.Where(b => b.Id == id && b.Sha256 == bank.Sha256).ExecuteUpdateAsync(s => s.SetProperty(b => b.Active, true));
    return updated == 1 ? Results.NoContent() : Results.Conflict(new { error = "指纹库已变更，请刷新后重试" });
});
api.MapPost("/banks/{id:int}/deactivate", async (int id, AppDb db) =>
{
    var updated = await db.Banks.Where(b => b.Id == id && !b.IsDefault).ExecuteUpdateAsync(s => s.SetProperty(b => b.Active, false));
    if (updated == 1) return Results.NoContent();
    return await db.Banks.AnyAsync(b => b.Id == id) ? Results.Conflict(new { error = "默认指纹库始终参与匹配" }) : Results.NotFound();
});
api.MapGet("/settings", async (AppDb db) => await db.Settings.SingleAsync());
api.MapPut("/settings", async (JsonElement payload, AppDb db) =>
{
    AppSettings? input;
    try { input = payload.Deserialize<AppSettings>(new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
    catch (JsonException) { return Results.BadRequest(); }
    if (input is null) return Results.BadRequest();
    if (input.IntervalMinutes < 0 || input.IntervalMinutes > 525600 || input.MaxConcurrency is < 1 or > 16 || input.TimeoutSeconds is < 5 or > 600 || input.ChallengeCount is < 3 or > 6) return Results.BadRequest();
    if (input.ChallengeConcurrency is < 1 or > 6) return Results.BadRequest(new { error = "挑战并发数需在 1–6 之间" });
    if (!CandyProbe.ValidReasoningEffort(input.CandyReasoningEffort)) return Results.BadRequest(new { error = "不支持的糖果思考等级" });
    if (!CandyProbe.ValidReasoningEffort(input.JuiceReasoningEffort)) return Results.BadRequest(new { error = "不支持的 Juice 思考等级" });
    if (!CandyProbe.ValidReasoningEffort(input.CraneRidingReasoningEffort)) return Results.BadRequest(new { error = "不支持的丹顶鹤骑行思考等级" });
    if (new[] { input.AttributionLanguage, input.CandyLanguage, input.Candy2Language, input.Candy3Language, input.WorldMapLanguage, input.CraneRidingLanguage }.Any(l => !PromptLanguages.IsValid(l)))
        return Results.BadRequest(new { error = "不支持的题目语言" });
    var settings = await db.Settings.SingleAsync();
    if (input.DetectionMethod is not ("modeltrace" or "hlwy") || input.HlwySampleCount is < 40 or > 1000 || input.HlwyConcurrency is < 1 or > 50 || input.HlwyBaselinesJson is null)
        return Results.BadRequest(new { error = "检测方式无效，或 HLWY 采样次数不在 40–1000、采样并发不在 1–50 之间。" });
    try { HlwyFingerprint.Baselines(input.HlwyBaselinesJson); }
    catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
    { return Results.BadRequest(new { error = "HLWY 基准格式无效，需要名称、355 项分布及 stats.mode。" }); }
    settings.DetectionMethod = input.DetectionMethod;
    settings.HlwySampleCount = input.HlwySampleCount;
    settings.HlwyConcurrency = input.HlwyConcurrency;
    settings.HlwyAntiTarget = input.HlwyAntiTarget;
    if (payload.EnumerateObject().Any(p => p.Name.Equals("hlwyBaselinesJson", StringComparison.OrdinalIgnoreCase)))
        settings.HlwyBaselinesJson = input.HlwyBaselinesJson;
    settings.CandyReasoningEffort = input.CandyReasoningEffort;
    settings.JuiceReasoningEffort = input.JuiceReasoningEffort;
    if (payload.EnumerateObject().Any(p => p.Name.Equals("attributionLanguage", StringComparison.OrdinalIgnoreCase))) settings.AttributionLanguage = input.AttributionLanguage;
    if (payload.EnumerateObject().Any(p => p.Name.Equals("candyLanguage", StringComparison.OrdinalIgnoreCase))) settings.CandyLanguage = input.CandyLanguage;
    if (payload.EnumerateObject().Any(p => p.Name.Equals("candy2Language", StringComparison.OrdinalIgnoreCase))) settings.Candy2Language = input.Candy2Language;
    if (payload.EnumerateObject().Any(p => p.Name.Equals("candy3Language", StringComparison.OrdinalIgnoreCase))) settings.Candy3Language = input.Candy3Language;
    if (payload.EnumerateObject().Any(p => p.Name.Equals("worldMapLanguage", StringComparison.OrdinalIgnoreCase))) settings.WorldMapLanguage = input.WorldMapLanguage;
    if (payload.EnumerateObject().Any(p => p.Name.Equals("craneRidingLanguage", StringComparison.OrdinalIgnoreCase))) settings.CraneRidingLanguage = input.CraneRidingLanguage;
    if (payload.EnumerateObject().Any(p => p.Name.Equals("craneRidingReasoningEffort", StringComparison.OrdinalIgnoreCase))) settings.CraneRidingReasoningEffort = input.CraneRidingReasoningEffort;
    settings.IntervalMinutes = input.IntervalMinutes; settings.MaxConcurrency = input.MaxConcurrency; settings.TimeoutSeconds = 240; settings.ChallengeCount = input.ChallengeCount;
    if (payload.EnumerateObject().Any(p => p.Name.Equals("challengeConcurrency", StringComparison.OrdinalIgnoreCase))) settings.ChallengeConcurrency = input.ChallengeConcurrency;
    settings.NextRunAt = input.IntervalMinutes > 0 ? DateTime.UtcNow.AddMinutes(input.IntervalMinutes) : null;
    await db.SaveChangesAsync(); return Results.NoContent();
});
if (desktop) app.Lifetime.ApplicationStarted.Register(() =>
{
    var url = app.Urls.First();
    app.Logger.LogInformation("TrueModel: {Url}; local data: {Directory}", url, data);
    var openBrowser = builder.Configuration.GetValue("Desktop:OpenBrowser", true);
    if (tray is not null)
    {
        try { tray.Start(url, app.Lifetime, app.Logger, openBrowser); }
        catch (Exception error)
        {
            app.Logger.LogError(error, "Windows desktop tray startup failed.");
            WindowsDesktopTray.ShowStartupError(error);
            Environment.ExitCode = 1;
            app.Lifetime.StopApplication();
        }
        return;
    }
    if (!openBrowser) return;
    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
    catch { app.Logger.LogWarning("Open {Url} in a browser to continue.", url); }
});
app.Run();
record BankInput(string Name, string Json);
record EmptyBankInput(string Name);
record ManualFingerprintInput(string Model, string DisplayName, string Family, int[]? Counts);
record LoginRequest(string Username, string Password);
record SiteInput(string Name, string BaseUrl, bool Enabled = true, string? Protocol = null);
record SiteUpdateInput(string? Name, string? BaseUrl, string? Protocol = null);
record KeyInput(string Name, string Value);
record KeyRenameInput(string? Name);
record ModelInput(string Name, string? Protocol = null);
record ModelBatchInput(string[]? Names, string? Protocol = null);
public partial class Program { }


record HlwyBaselineInput(string? Json);
