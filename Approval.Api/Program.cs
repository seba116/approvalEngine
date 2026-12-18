using Approval;
using Approval.Authoring;
using Approval.Application;
using Approval.Application.Security;
using Approval.Infrastructure;
using Approval.Facade;
using Approval.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Npgsql;
using Microsoft.EntityFrameworkCore;

if (args is ["--migrate-tenant-db", var source, var destination])
{
    await TenantBusinessKeyMigration.CreateAsync(source, destination);
    return;
}

if (args is ["--migrate-named-criteria", var connectionString])
{
    await NamedCriteriaMigration.ApplyAsync(connectionString);
    return;
}

if (args is ["--migrate-execution", var executionConnection])
{
    await ExecutionMigration.ApplyAsync(executionConnection);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(new ApprovalEngineSettings(
    builder.Configuration.GetValue<bool>("Approval:AllowApprovalWithoutSignatures")));
builder.Services.AddSingleton(sp => RuntimeSettings.From(sp.GetRequiredService<IConfiguration>()));
static void ConfigureDatabase(IServiceProvider services, DbContextOptionsBuilder options)
{
    var settings = services.GetRequiredService<RuntimeSettings>();
    if (settings.PostgreSql)
        options.UseNpgsql(settings.ConnectionString, pg => pg.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery));
    else
        options.UseSqlite(settings.ConnectionString, sqlite => sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery));
}
builder.Services.AddDbContext<Store>(ConfigureDatabase);
builder.Services.AddDbContext<TenantBusinessStore>(ConfigureDatabase);
builder.Services.AddScoped<ExecutionScopeAccessor>();
builder.Services.AddScoped(sp => sp.GetRequiredService<RuntimeSettings>().Demo
    ? ApprovalExecutionScope.Demo
    : sp.GetRequiredService<ExecutionScopeAccessor>().Current ?? throw new UnauthorizedAccessException("Authenticated tenant required."));
builder.Services.AddScoped<IApprovalRepository>(sp => sp.GetRequiredService<RuntimeSettings>().Demo
    ? new EfApprovalRepository(sp.GetRequiredService<Store>())
    : new TenantApprovalRepository(sp.GetRequiredService<TenantBusinessStore>(), sp.GetRequiredService<ApprovalExecutionScope>()));
builder.Services.AddSingleton(sp =>
{
    var settings = sp.GetRequiredService<RuntimeSettings>();
    return new IdentityDirectory(settings.ConnectionString, settings.PostgreSql);
});
builder.Services.AddSingleton<ITenantMembershipSource>(sp =>
{
    var settings = sp.GetRequiredService<RuntimeSettings>();
    return settings.PostgreSql ? new PostgresTenantMembershipSource(settings.ConnectionString)
        : new SqliteTenantMembershipSource(settings.ConnectionString);
});
builder.Services.AddSingleton(sp =>
{
    var settings = sp.GetRequiredService<RuntimeSettings>();
    return new RefusalAudit(settings.ConnectionString, settings.PostgreSql);
});
builder.Services.AddScoped<ApprovalService>();
builder.Services.AddCriteriaAuthoring(builder.Configuration);
builder.Services.AddScoped<NamedCriteriaService>();
builder.Services.AddScoped<ApprovalRequestService>();
builder.Services.AddScoped<Approval.Contracts.IApprovalController, ApprovalFacade>();
builder.Services.AddControllers(options => options.Filters.Add(new ContractValidationFilter()))
    .AddApplicationPart(typeof(Approval.Contracts.IApprovalController).Assembly)
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new LegacyDraftRequestJsonConverter());
        options.JsonSerializerOptions.Converters.Add(new CriteriaRequestJsonConverter<Approval.Contracts.CriteriaDraftRequest>());
        options.JsonSerializerOptions.Converters.Add(new CriteriaRequestJsonConverter<Approval.Contracts.CriteriaPermissionsRequest>());
        options.JsonSerializerOptions.Converters.Add(new CriteriaRequestJsonConverter<Approval.Contracts.ResolveCriteriaRequest>());
        options.JsonSerializerOptions.Converters.Add(new CriteriaRequestJsonConverter<Approval.Contracts.AnalyzeCriteriaRequest>());
        options.JsonSerializerOptions.Converters.Add(new CriteriaRequestJsonConverter<Approval.Contracts.InspectWorkflowRequest>());
        options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter<Approval.Contracts.FieldKind>(System.Text.Json.JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: false));
    });

builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = "X-Approval-CSRF";
    o.Cookie.Name = "__Host-Approval-CSRF";
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.Path = "/";
});
builder.Services.AddAuthentication("Approval")
    .AddPolicyScheme("Approval", "Approval authentication", o =>
    {
        o.ForwardDefaultSelector = ctx => ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? JwtBearerDefaults.AuthenticationScheme : CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, o =>
    {
        o.Cookie.Name = "__Host-ApprovalSession";
        o.Cookie.Path = "/";
        o.Cookie.HttpOnly = true;
        o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
    })
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, o =>
    {
        o.Authority = builder.Configuration["Approval:Authority"];
        o.Audience = builder.Configuration["Approval:Audience"];
        o.RequireHttpsMetadata = true;
        o.MapInboundClaims = false;
        o.TokenValidationParameters.ValidIssuer = builder.Configuration["Approval:Issuer"];
        o.TokenValidationParameters.ValidateIssuer = true;
        o.TokenValidationParameters.ValidateAudience = true;
        o.TokenValidationParameters.ValidateLifetime = true;
        o.TokenValidationParameters.ValidateIssuerSigningKey = true;
        o.Events.OnTokenValidated = ctx =>
        {
            if (!string.Equals(ctx.SecurityToken.Issuer, builder.Configuration["Approval:Issuer"], StringComparison.Ordinal) ||
                !ApprovalAuthentication.SetIdentity(ctx.Principal, ctx.SecurityToken.Issuer)) ctx.Fail("Missing or untrusted stable identity.");
            return Task.CompletedTask;
        };
    })
    .AddOpenIdConnect(OpenIdConnectDefaults.AuthenticationScheme, o =>
    {
        o.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        // ASP.NET may initialize remote authentication handlers on every request
        // even in demo mode. A static disabled configuration prevents validation
        // of a nonexistent real provider and prohibits all remote callbacks.
        if (builder.Configuration["Approval:Mode"] == "Demo")
        {
            o.ClientId = "disabled-demo";
            o.Configuration = new Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration
                { Issuer = "https://disabled.invalid", AuthorizationEndpoint = "https://disabled.invalid/authorize" };
            o.CallbackPath = "/disabled-demo-oidc";
            o.Events.OnMessageReceived = ctx => { ctx.Fail("OIDC is disabled in isolated demo mode."); return Task.CompletedTask; };
            return;
        }
        o.Authority = builder.Configuration["Approval:Authority"];
        o.ClientId = builder.Configuration["Approval:StudioClientId"];
        o.ClientSecret = builder.Configuration["Approval:StudioClientSecret"];
        o.ResponseType = "code";
        o.UsePkce = true;
        o.RequireHttpsMetadata = true;
        o.MapInboundClaims = false;
        o.SaveTokens = false;
        o.TokenValidationParameters.ValidIssuer = builder.Configuration["Approval:Issuer"];
        o.TokenValidationParameters.ValidateIssuer = true;
        o.Events.OnTokenValidated = ctx =>
        {
            if (!string.Equals(ctx.SecurityToken.Issuer, builder.Configuration["Approval:Issuer"], StringComparison.Ordinal) ||
                !ApprovalAuthentication.SetIdentity(ctx.Principal, ctx.SecurityToken.Issuer)) ctx.Fail("Missing or untrusted stable identity.");
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();

var app = builder.Build();
var runtime = app.Services.GetRequiredService<RuntimeSettings>();
using (var scope = app.Services.CreateScope())
{
    if (runtime.Demo) await DemoData.Initialize(scope.ServiceProvider.GetRequiredService<Store>(), ApprovalJson.CreateOptions());
    else if (runtime.PostgreSql)
        await PostgresDatabase.InitializeAsync(scope.ServiceProvider.GetRequiredService<TenantBusinessStore>());
    else
    {
        var db = scope.ServiceProvider.GetRequiredService<TenantBusinessStore>();
        bool created = await db.Database.EnsureCreatedAsync();
        await db.Database.OpenConnectionAsync();
        await using var check = db.Database.GetDbConnection().CreateCommand();
        check.CommandText = "SELECT sqlite_version()";
        if (!Version.TryParse((string?)await check.ExecuteScalarAsync(), out var sqliteVersion) ||
            sqliteVersion < new Version(3, 50, 2))
            throw new InvalidOperationException("Secure mode requires SQLite 3.50.2 or newer.");
        // Fail closed on a legacy or superseded experimental target; never
        // seed demo data or silently upgrade a production database.
        check.CommandText = """
            SELECT (SELECT COUNT(*) FROM pragma_table_info('Schemas') WHERE name='TenantId' AND pk=1)
                 * (SELECT COUNT(*) FROM pragma_table_info('Rules') WHERE name='MakerPrincipalId')
                 * (SELECT COUNT(*) FROM pragma_table_info('ApprovalRequests') WHERE name='TrustedIdentity');
            """;
        if (Convert.ToInt64(await check.ExecuteScalarAsync()) != 1)
            throw new InvalidOperationException("Run the explicit tenant database migration before starting secure mode.");
        await NamedCriteriaMigration.VerifyAsync((SqliteConnection)db.Database.GetDbConnection());
        if (created) await ExecutionMigration.ApplyAsync(runtime.ConnectionString);
        await ExecutionMigration.VerifyAsync(db);
        check.CommandText = "PRAGMA foreign_key_check";
        await using (var violations = await check.ExecuteReaderAsync())
            if (await violations.ReadAsync()) throw new InvalidOperationException("Tenant database integrity check failed.");
        await new SqliteTenantMembershipSource(runtime.ConnectionString).InitializeAsync();
        await scope.ServiceProvider.GetRequiredService<RefusalAudit>().Initialize();
    }
}

// Keep existing bookmarks on the same host, including the Studio attachment option.
app.MapMethods("/index.html", [HttpMethods.Get, HttpMethods.Head], (HttpRequest request) =>
    Results.LocalRedirect("~/studio.html" + request.QueryString, permanent: true, preserveMethod: true));

var defaultFiles = new DefaultFilesOptions();
defaultFiles.DefaultFileNames.Clear();
defaultFiles.DefaultFileNames.Add("studio.html");
app.UseDefaultFiles(defaultFiles);
app.UseStaticFiles();

if (!runtime.Demo)
{
    app.UseAuthentication();
    app.UseAuthorization();
    app.Use(async (http, next) =>
    {
        if (!http.Request.Path.StartsWithSegments("/api")) { await next(); return; }
        Guid? actor = null;
        Guid? selected = null;
        int? refused = null;
        bool endpointReturned = false;
        try
        {
            if (http.User.Identity?.IsAuthenticated != true) refused = 401;
            else
            {
                var directory = http.RequestServices.GetRequiredService<IdentityDirectory>();
                var principal = await directory.Resolve(http.User, http.RequestAborted);
                actor = principal?.Id;
                var header = http.Request.Headers["X-Approval-Tenant"];
                if (header.Count == 1 && Guid.TryParseExact(header[0], "D", out var id) && id != Guid.Empty)
                    selected = id;
                if (principal is null || selected is null) refused = 403;
                else
                {
                    var memberships = http.RequestServices.GetRequiredService<ITenantMembershipSource>();
                    var context = await TenantContext.ResolveAsync(principal, selected.Value, memberships, http.RequestAborted);
                    if (context is null) refused = 403;
                    else
                    {
                        var isRead = HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method);
                        var bearer = http.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
                        if (!isRead && !bearer)
                        {
                            try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                            catch (AntiforgeryValidationException) { refused = 403; }
                        }
                        if (refused is null)
                        {
                            http.RequestServices.GetRequiredService<ExecutionScopeAccessor>().Current =
                                ApprovalExecutionScope.ForTenant(context, runtime.LegacyDemoAdapter);
                            await next();
                            endpointReturned = true;
                            if (http.Response.StatusCode is >= 400 and < 500) refused = http.Response.StatusCode;
                        }
                    }
                }
            }
        }
        catch (UnauthorizedAccessException) { refused = 403; }
        if (refused.HasValue)
        {
            // Audit safe operation template, never body, token, or resource ID.
            var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "api";
            try { await http.RequestServices.GetRequiredService<RefusalAudit>().Record(actor, selected,
                http.Request.Method + " " + route, refused.Value, http.TraceIdentifier); }
            catch (Exception ex) { app.Logger.LogError(ex, "Security refusal audit failed"); }
            if (!endpointReturned && !http.Response.HasStarted)
            {
                http.Response.StatusCode = refused.Value;
                await http.Response.WriteAsync("Access denied.");
            }
        }
    });
}

app.MapGet("/auth/session", async (HttpContext http) =>
{
    http.Response.Headers.CacheControl = "no-store";
    if (runtime.Demo) return Results.Ok(new { mode = "Demo" });
    if (http.User.Identity?.IsAuthenticated != true) return Results.Unauthorized();
    var directory = http.RequestServices.GetRequiredService<IdentityDirectory>();
    var principal = await directory.Resolve(http.User, http.RequestAborted);
    if (principal is null) return Results.Forbid();
    var csrf = http.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(http);
    return Results.Ok(new { mode = "Secure", principalId = principal.Id.ToString("D"),
        csrf = csrf.RequestToken, tenants = await directory.Tenants(principal, http.RequestAborted) });
});
app.MapGet("/auth/login", (HttpContext http) => runtime.Demo
    ? Results.Redirect("/") : Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [OpenIdConnectDefaults.AuthenticationScheme]));
app.MapPost("/auth/logout", async (HttpContext http) =>
{
    if (!runtime.Demo)
    {
        try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.StatusCode(403); }
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
    return Results.Ok();
});
app.MapControllers();
app.Run();

public partial class Program { }

internal sealed record RuntimeSettings(bool Demo, string ConnectionString, bool LegacyDemoAdapter, bool PostgreSql)
{
    public static RuntimeSettings From(IConfiguration config)
    {
        var mode = config["Approval:Mode"] ?? "Secure";
        var postgres = config["Approval:DatabaseProvider"] switch
        {
            "PostgreSQL" => true,
            "SQLite" or null => false,
            _ => throw new InvalidOperationException("Approval:DatabaseProvider must be SQLite or PostgreSQL.")
        };
        string connection;
        if (mode == "Demo")
        {
            if (!string.IsNullOrEmpty(config.GetConnectionString("Approval")))
                throw new InvalidOperationException("Demo mode requires a separate DemoApproval connection; production Approval is forbidden.");
            connection = config.GetConnectionString("DemoApproval") ?? (postgres
                ? throw new InvalidOperationException("PostgreSQL demo requires a separate DemoApproval connection.")
                : "Data Source=approval-demo.db");
        }
        else if (mode == "Secure")
        {
            connection = config.GetConnectionString("Approval") ?? throw new InvalidOperationException("Secure Approval connection required.");
            var authority = config["Approval:Authority"];
            var issuer = config["Approval:Issuer"];
            var audience = config["Approval:Audience"];
            var client = config["Approval:StudioClientId"];
            if (!Uri.TryCreate(authority, UriKind.Absolute, out var a) || a.Scheme != "https" ||
                !Uri.TryCreate(issuer, UriKind.Absolute, out var i) || i.Scheme != "https" ||
                string.IsNullOrWhiteSpace(audience) || string.IsNullOrWhiteSpace(client) ||
                string.Equals(audience, client, StringComparison.Ordinal))
                throw new InvalidOperationException("Secure OIDC issuer, HTTPS authority, and distinct API audience/Studio client are required.");
        }
        else throw new InvalidOperationException("Unknown Approval mode.");
        if (postgres)
        {
            var pg = new NpgsqlConnectionStringBuilder(connection) { SearchPath = "public" };
            if (string.IsNullOrWhiteSpace(pg.Host) || string.IsNullOrWhiteSpace(pg.Database))
                throw new InvalidOperationException("PostgreSQL requires an explicit host and dedicated database.");
            connection = pg.ToString();
        }
        else connection = new SqliteConnectionStringBuilder(connection) { ForeignKeys = true }.ToString();
        return new(mode == "Demo", connection,
            mode == "Secure" && config.GetValue<bool>("Approval:LegacyDemoAdapter"), postgres);
    }
}
