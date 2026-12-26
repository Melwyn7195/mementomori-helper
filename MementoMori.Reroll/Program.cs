using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using MementoMori.Api.Reroll;
using MementoMori.Api.Services;
using MementoMori.Ortega.Share;
using MementoMori.Ortega.Share.Enums;
using Microsoft.Extensions.FileProviders;
using static MementoMori.Ortega.Share.Masters;

namespace MementoMori.Reroll;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var isCliMode = args.Contains("--reroll") || args.Contains("--cli") || args.Contains("--help") || args.Contains("-h");
        RerollOptions? cliOptions = null;

        if (isCliMode)
        {
            try
            {
                cliOptions = RerollOptions.Parse(args.Where(a => a != "--cli").ToArray());
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                Console.Error.WriteLine(GetCliUsageText());
                return 1;
            }

            if (cliOptions.ShowHelp)
            {
                Console.WriteLine(GetCliUsageText());
                return 0;
            }
        }

        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en");
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en");
        TextResourceTable.SetLanguageType(LanguageType.enUS);

        var port = ParsePort(args, defaultPort: 5291);
        var noBrowser = args.Contains("--no-browser");

        var builder = WebApplication.CreateBuilder(isCliMode ? Array.Empty<string>() : args);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        if (!isCliMode && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
        {
            builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        }

        builder.Services.AddHttpClient();
        builder.Services.AddMementoMoriCore();
        builder.Services.AddSingleton<RerollManager>();

        var app = builder.Build();

        var rerollManager = app.Services.GetRequiredService<RerollManager>();
        var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        loggerFactory.AddProvider(new RerollUiLoggerProvider(rerollManager));

        if (isCliMode && cliOptions != null)
        {
            await SyncMasterDataAsync(app.Services, rerollManager);
            if (!rerollManager.MasterReady) return 1;

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };

            var runner = app.Services.GetRequiredService<RerollRunner>();
            return await runner.RunAsync(cliOptions, cts.Token);
        }

        // Serve embedded WebUI from wwwroot/ inside the single-file executable
        var embeddedProvider = new ManifestEmbeddedFileProvider(Assembly.GetExecutingAssembly(), "wwwroot");
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = embeddedProvider });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = embeddedProvider });

        app.MapGet("/api/status", () => Results.Ok(rerollManager.GetStatusSnapshot()));
        app.MapGet("/api/metadata", () => Results.Ok(rerollManager.GetMetadata()));
        app.MapPost("/api/start", (StartRerollRequest request) =>
        {
            var (started, error) = rerollManager.Start(request);
            return started ? Results.Ok(new { started = true }) : Results.BadRequest(new { error });
        });
        app.MapPost("/api/stop", () =>
        {
            var stopped = rerollManager.Stop();
            return Results.Ok(new { stopped });
        });
        app.MapPost("/api/accounts/clear", () =>
        {
            rerollManager.ClearMatchedAccounts();
            return Results.Ok(new { cleared = true });
        });
        app.MapGet("/api/accounts/export", () =>
        {
            var content = rerollManager.ExportMatchedAccountsJsonl();
            return Results.File(Encoding.UTF8.GetBytes(content), "application/x-ndjson", "reroll-hits.jsonl");
        });
        app.MapPost("/api/master/retry", () =>
        {
            if (rerollManager.IsRunning)
            {
                return Results.BadRequest(new { error = "Cannot retry Master sync while a reroll run is in progress." });
            }

            if (!rerollManager.TryBeginMasterSync())
            {
                return Results.Ok(new { started = false, syncing = true });
            }

            _ = Task.Run(() => SyncMasterDataAsync(app.Services, rerollManager, alreadyMarkedSyncing: true));
            return Results.Ok(new { started = true });
        });

        // Start master data sync in background so WebUI opens immediately
        rerollManager.TryBeginMasterSync();
        _ = Task.Run(() => SyncMasterDataAsync(app.Services, rerollManager, alreadyMarkedSyncing: true));

        var uiUrl = $"http://127.0.0.1:{port}";
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            Console.WriteLine($"MementoMori Reroll WebUI is running at {uiUrl}");
            Console.WriteLine("Close this window or press Ctrl+C to stop.");
            if (!noBrowser)
            {
                TryOpenBrowser(uiUrl);
            }
        });

        await app.RunAsync();
        return 0;
    }

    private static async Task SyncMasterDataAsync(IServiceProvider services, RerollManager manager, bool alreadyMarkedSyncing = false)
    {
        if (!alreadyMarkedSyncing && !manager.TryBeginMasterSync())
        {
            return;
        }

        try
        {
            using var scope = services.CreateScope();
            var masterDataService = scope.ServiceProvider.GetRequiredService<MasterDataService>();
            await masterDataService.SyncMasterDataAsync(throwOnError: true);

            if ((CharacterTable.GetArray()?.Length ?? 0) > 0 && (TimeServerTable.GetArray()?.Length ?? 0) > 0)
            {
                manager.SetMasterSyncState(syncing: false, ready: true);
            }
            else
            {
                manager.SetMasterSyncState(
                    syncing: false,
                    ready: false,
                    error: masterDataService.LastSyncError ?? "Master data loaded empty (CharacterTable or TimeServerTable has 0 entries).");
            }
        }
        catch (Exception ex)
        {
            var logger = services.GetService<ILoggerFactory>()?.CreateLogger("MementoMori.Reroll.Program");
            logger?.LogError(ex, "Master data startup sync failed");
            manager.SetMasterSyncState(syncing: false, ready: false, error: FormatExceptionMessage(ex));
        }
    }

    private static string FormatExceptionMessage(Exception ex)
    {
        var messages = new List<string>();
        for (var current = ex; current != null; current = current.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(current.Message) &&
                !messages.Contains(current.Message, StringComparer.Ordinal))
            {
                messages.Add(current.Message);
            }
        }

        return messages.Count > 0 ? string.Join(" -> ", messages) : ex.GetType().Name;
    }

    private static int ParsePort(string[] args, int defaultPort)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out var p) && p is > 0 and <= 65535)
                return p;
            if (args[i].StartsWith("--port=") && int.TryParse(args[i]["--port=".Length..], out var p2) && p2 is > 0 and <= 65535)
                return p2;
        }
        return defaultPort;
    }

    private static void TryOpenBrowser(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start("open", url);
            }
            else if (OperatingSystem.IsLinux())
            {
                Process.Start("xdg-open", url);
            }
        }
        catch
        {
            // Ignore browser launch failures (headless environments, etc.)
        }
    }

    private static string GetCliUsageText() =>
        RerollOptions.GetUsageText().Replace("MementoMori.Api --reroll", "MementoMori.Reroll --cli");
}
