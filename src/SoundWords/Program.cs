using Autofac;
using Autofac.Extensions.DependencyInjection;
using FluentValidation;
using FluentValidation.AspNetCore;
using LinqToDB;
using LinqToDB.Extensions.DependencyInjection;
using LinqToDB.Extensions.Logging;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Serilog;
using Serilog.Events;
using SoundWords.Auth;
using SoundWords.Data;
using SoundWords.Hubs;
using SoundWords.Tools;
using WebOptimizer;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Docker secrets land at /run/secrets/<NAME>; read each as a config key so
// production deployments can pass CONNECTION_STRING / S3_SECRET_KEY / … without
// leaking them into env vars (and `docker inspect`). Added after the default
// sources so it overrides them.
builder.Configuration.AddDockerSecrets();

// Surface Serilog's own diagnostics on stderr so misconfigured sinks
// (bad SEQ_URL, 401, network errors) don't fail silently.
Serilog.Debugging.SelfLog.Enable(Console.Error);

builder.Host.UseSerilog((context, loggerConfiguration) =>
                        {
                            loggerConfiguration.MinimumLevel.Debug()
                                               .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
                                               .Enrich.FromLogContext()
                                               .Enrich.WithProperty("Application", "SoundWords")
                                               // The hosting panel asks every few seconds. Only problems are worth a line.
                                               .Filter.ByExcluding(logEvent => logEvent.Level < LogEventLevel.Warning
                                                                               && logEvent.Properties.TryGetValue("RequestPath", out LogEventPropertyValue? path)
                                                                               && path is ScalarValue { Value: string value }
                                                                               && value.StartsWith("/health/", StringComparison.OrdinalIgnoreCase))
                                               .WriteTo.Console(
                                                   outputTemplate:
                                                   "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level}] {SourceContext} {Message}{NewLine}{Exception}");

                            string? seqUrl = context.Configuration["SEQ_URL"];
                            if (!string.IsNullOrEmpty(seqUrl))
                            {
                                string? seqApiKey = context.Configuration["SEQ_API_KEY"];
                                loggerConfiguration.WriteTo.Seq(seqUrl, apiKey: seqApiKey);
                                Console.WriteLine($"[Serilog] Seq sink enabled → {seqUrl}");
                            }
                            else
                            {
                                Console.WriteLine("[Serilog] SEQ_URL not set; Seq sink disabled.");
                            }
                        });

string dbType = Require("DB_TYPE");
string mainConnectionString = Require("CONNECTION_STRING");
string usersConnectionString = builder.Configuration["CONNECTION_STRING_USERS"] is { Length: > 0 } users
                                   ? users
                                   : mainConnectionString;

string Require(string key) =>
    builder.Configuration[key] is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"{key} not configured");

builder.Services.AddLinqToDBContext<SoundWordsDb>((provider, options) =>
                                                     options.UseConnectionString(
                                                         SoundWordsDb.GetProvider(dbType),
                                                         mainConnectionString)
                                                            .UseDefaultLogging(provider),
                                                 ServiceLifetime.Transient);

builder.Services.AddDbContext<AuthDbContext>(options =>
                                             {
                                                 switch (dbType)
                                                 {
                                                     case "PostgreSQL":
                                                         options.UseNpgsql(usersConnectionString);
                                                         break;
                                                     case "MySQL":
                                                         options.UseMySQL(usersConnectionString);
                                                         break;
                                                     case "SQLServer":
                                                         options.UseSqlServer(usersConnectionString);
                                                         break;
                                                     case "SQLite":
                                                         options.UseSqlite(usersConnectionString);
                                                         break;
                                                     default:
                                                         throw new InvalidOperationException(
                                                             $"DB_TYPE '{dbType}' is not supported. Use PostgreSQL, MySQL, SQLServer, or SQLite.");
                                                 }
                                             });

builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
                                                            {
                                                                options.User.RequireUniqueEmail = true;
                                                                options.Password.RequiredLength = 8;
                                                            })
       .AddEntityFrameworkStores<AuthDbContext>()
       .AddDefaultTokenProviders();

builder.Services.AddScoped<IPasswordHasher<ApplicationUser>, LegacyAwarePasswordHasher>();

builder.Services.ConfigureApplicationCookie(o =>
                                            {
                                                o.LoginPath = "/Account/Login";
                                                o.LogoutPath = "/Account/Logout";
                                                o.AccessDeniedPath = "/Account/Login";
                                            });

builder.Services.AddFluentValidationAutoValidation();
builder.Services.AddValidatorsFromAssembly(typeof(Program).Assembly);

builder.Services.AddMemoryCache();
builder.Services.AddSignalR();

bool minify = !builder.Environment.IsDevelopment();
builder.Services.AddWebOptimizer((IAssetPipeline pipeline) =>
                                 {
                                     AddCss("/css/site.min.css", "css/site.css");
                                     AddCss("/css/vendor.min.css",
                                            "lib/roboto-fontface/css/roboto/roboto-fontface.css",
                                            "lib/@fontsource/open-sans/300.css");
                                     AddCss("/css/bootstrap-day.min.css", "css/bootstrap-day.css");
                                     AddCss("/css/bootstrap-night.min.css", "css/bootstrap-night.css");
                                     AddJs("/js/site.min.js", "js/site.js");
                                     AddJs("/js/vendor.min.js", "lib/js-cookie/dist/js.cookie.js");

                                     void AddCss(string route, params string[] sources)
                                     {
                                         IAsset asset = pipeline.AddBundle(route, "text/css; charset=UTF-8", sources)
                                                                .EnforceFileExtensions(".css")
                                                                .AdjustRelativePaths()
                                                                .Concatenate()
                                                                .FingerprintUrls();
                                         if (minify) asset.MinifyCss();
                                     }

                                     void AddJs(string route, params string[] sources)
                                     {
                                         IAsset asset = pipeline.AddBundle(route, "text/javascript; charset=UTF-8",
                                                                           sources)
                                                                .EnforceFileExtensions(".js")
                                                                .Concatenate();
                                         if (minify) asset.MinifyJavaScript();
                                     }
                                 });

builder.Services.AddMvc();

builder.Services.AddHealthChecks()
       .AddCheck<DatabaseHealthCheck>("database", timeout: TimeSpan.FromSeconds(5));

builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
builder.Host.ConfigureContainer<ContainerBuilder>((context, containerBuilder) =>
                                                  {
                                                      containerBuilder.RegisterModule(
                                                          new SoundWordsModule(context.Configuration));
                                                  });

WebApplication app = builder.Build();

using (IServiceScope scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<IDbMigrator>().Migrate();
    await scope.ServiceProvider.GetRequiredService<ILegacyUserSync>().SyncAsync();
}

// Trust X-Forwarded-* headers BEFORE any other middleware so Request.Scheme,
// Request.Host, and connection IP reflect the original client request. Behind
// Cloudflare + Traefik these arrive from non-loopback addresses, so the
// default KnownNetworks/KnownProxies allowlist (loopback only) drops them —
// clear it and rely on the edge proxies to strip client-supplied values.
ForwardedHeadersOptions forwardedHeaders = new()
                                           {
                                               ForwardedHeaders = ForwardedHeaders.XForwardedFor
                                                                  | ForwardedHeaders.XForwardedProto
                                                                  | ForwardedHeaders.XForwardedHost
                                           };
forwardedHeaders.KnownIPNetworks.Clear();
forwardedHeaders.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeaders);

if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Home/Error");
}

app.UseSerilogRequestLogging();
app.UseWebOptimizer();
app.UseStaticFiles();

// Mount {CUSTOM_FOLDER}/content at /content — mirrors the FileSystemMapping
// the old AppHost used so site-specific images, logos, RSS artwork, etc.
// can live outside the deployed wwwroot.
ISoundWordsConfiguration soundWordsConfiguration =
    app.Services.GetRequiredService<ISoundWordsConfiguration>();
string contentRoot = Path.Combine(soundWordsConfiguration.CustomFolder, "content");
if (Directory.Exists(contentRoot))
{
    app.UseStaticFiles(new StaticFileOptions
                       {
                           FileProvider = new PhysicalFileProvider(contentRoot),
                           RequestPath = "/content"
                       });
}

string? pathBase = builder.Configuration["PATH_BASE"];
if (pathBase != null)
{
    app.UsePathBase(pathBase);
}

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");
app.MapHub<RebuildHub>("/hubs/rebuild");

// "live" says only that the app runs, so that a database that is down does not
// restart the app. "ready" also asks the database.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready");

app.Run();
