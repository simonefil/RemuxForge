using RemuxForge.Core.Ai;
using RemuxForge.Core.Analysis.Edit.Extraction;
using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.MediaCatalog;
using RemuxForge.Core.Media;
using RemuxForge.Core.Notifications;
using RemuxForge.Core.Toolbox.Projects;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using RemuxForge.Core.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Radzen;
using RemuxForge.Web.Components;
using RemuxForge.Web.Services;
using RemuxForge.Web.Services.Notifications;
using RemuxForge.Web.Services.Toolbox;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;

namespace RemuxForge.Web
{
    /// <summary>
    /// Entry point della WebUI RemuxForge
    /// </summary>
    public class Program
    {
        /// <summary>
        /// Avvia l'applicazione WebUI
        /// </summary>
        /// <param name="args">Argomenti riga di comando</param>
        public static void Main(string[] args)
        {
            int port = 5000;
            string envPort = Environment.GetEnvironmentVariable("REMUXFORGE_PORT");
            bool desktopMode = false;

            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--desktop", StringComparison.Ordinal))
                {
                    desktopMode = true;
                    break;
                }
            }

            ConsoleHelper.SetRuntimeMode(LogRuntimeMode.WebUi);

            if (envPort != null)
            {
                int parsedPort;
                if (int.TryParse(envPort, out parsedPort) && parsedPort >= (desktopMode ? 0 : 1) && parsedPort <= 65535)
                {
                    port = parsedPort;
                }
            }
            else
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--port" && i + 1 < args.Length)
                    {
                        int parsedPort;
                        if (int.TryParse(args[i + 1], out parsedPort) && parsedPort >= (desktopMode ? 0 : 1) && parsedPort <= 65535)
                        {
                            port = parsedPort;
                        }
                    }
                }
            }

            List<string> hostArgs = new List<string>();
            string desktopWebRoot = Environment.GetEnvironmentVariable("REMUXFORGE_WEB_ROOT");
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--desktop", StringComparison.Ordinal))
                    continue;

                if (string.Equals(args[i], "--port", StringComparison.Ordinal) && i + 1 < args.Length)
                {
                    i++;
                    continue;
                }

                hostArgs.Add(args[i]);
            }

            WebApplicationOptions webApplicationOptions = new WebApplicationOptions
            {
                Args = hostArgs.ToArray(),
                ContentRootPath = desktopMode ? AppContext.BaseDirectory : null,
                WebRootPath = !string.IsNullOrEmpty(desktopWebRoot) ? desktopWebRoot : null
            };
            WebApplicationBuilder builder = WebApplication.CreateBuilder(webApplicationOptions);
            builder.WebHost.UseUrls((desktopMode ? "http://127.0.0.1:" : "http://0.0.0.0:") + port);

            // Inizializza impostazioni applicazione
            AppSettingsService.Instance.Initialize();
            AppText.Initialize("", AppSettingsService.Instance.Settings.Ui.Language);
            ToolPathResolverService toolPathResolver = new ToolPathResolverService(AppSettingsService.Instance.ConfigFolder);
            string mkvMergePath;
            string mkvExtractPath;
            string mkvPropEditPath;
            string ffmpegPath;
            string ffprobePath;
            string mediaInfoPath;

            // Auto-find tool (mkvmerge, ffmpeg, mediainfo)
            bool toolsChanged = false;
            mkvMergePath = toolPathResolver.ResolveMkvMergePath(false);
            if (!string.IsNullOrEmpty(mkvMergePath))
            {
                if (!string.Equals(AppSettingsService.Instance.Settings.Tools.MkvMergePath, mkvMergePath, System.StringComparison.Ordinal))
                {
                    AppSettingsService.Instance.Settings.Tools.MkvMergePath = mkvMergePath;
                    toolsChanged = true;
                }
            }

            mkvExtractPath = toolPathResolver.ResolveMkvExtractPath(mkvMergePath, false);
            if (!string.IsNullOrEmpty(mkvExtractPath) && !string.Equals(AppSettingsService.Instance.Settings.Tools.MkvExtractPath, mkvExtractPath, System.StringComparison.Ordinal))
            {
                AppSettingsService.Instance.Settings.Tools.MkvExtractPath = mkvExtractPath;
                toolsChanged = true;
            }

            mkvPropEditPath = toolPathResolver.ResolveMkvPropEditPath(mkvMergePath, false);
            if (!string.IsNullOrEmpty(mkvPropEditPath) && !string.Equals(AppSettingsService.Instance.Settings.Tools.MkvPropEditPath, mkvPropEditPath, System.StringComparison.Ordinal))
            {
                AppSettingsService.Instance.Settings.Tools.MkvPropEditPath = mkvPropEditPath;
                toolsChanged = true;
            }

            ffmpegPath = toolPathResolver.ResolveFfmpegPath(false, false);
            if (!string.IsNullOrEmpty(ffmpegPath) && !string.Equals(AppSettingsService.Instance.Settings.Tools.FfmpegPath, ffmpegPath, System.StringComparison.Ordinal))
            {
                AppSettingsService.Instance.Settings.Tools.FfmpegPath = ffmpegPath;
                toolsChanged = true;
            }

            ffprobePath = toolPathResolver.ResolveFfprobePath(ffmpegPath, false);
            if (!string.IsNullOrEmpty(ffprobePath) && !string.Equals(AppSettingsService.Instance.Settings.Tools.FfprobePath, ffprobePath, System.StringComparison.Ordinal))
            {
                AppSettingsService.Instance.Settings.Tools.FfprobePath = ffprobePath;
                toolsChanged = true;
            }

            mediaInfoPath = toolPathResolver.ResolveMediaInfoPath(false);
            if (!string.IsNullOrEmpty(mediaInfoPath) && !string.Equals(AppSettingsService.Instance.Settings.Tools.MediaInfoPath, mediaInfoPath, System.StringComparison.Ordinal))
            {
                AppSettingsService.Instance.Settings.Tools.MediaInfoPath = mediaInfoPath;
                toolsChanged = true;
            }

            if (toolsChanged)
            {
                AppSettingsService.Instance.Save();
            }

            // Registra servizi
            builder.Services.AddSingleton(new VideoFrameAccessService(ffprobePath, mkvMergePath, mkvExtractPath, ffmpegPath, AppSettingsService.Instance.Settings.Advanced.Ffmpeg));
            builder.Services.AddSingleton(new AudioEnvelopeExtractor(ffmpegPath, ffprobePath));
            builder.Services.AddSingleton<StaticAssetVersionService>();
            builder.Services.AddSingleton<MergeOrchestrator>();
            builder.Services.AddSingleton<IEditMapEditorHost>(provider => provider.GetRequiredService<MergeOrchestrator>());
            builder.Services.AddSingleton<SplitOrchestrator>();
            builder.Services.AddSingleton<MetadataOrchestrator>();
            builder.Services.AddSingleton<VideoToMkvOrchestrator>();
            builder.Services.AddSingleton<TrackExtractionOrchestrator>();
            builder.Services.AddSingleton<AddTracksOrchestrator>();
            builder.Services.AddSingleton<RenameOrchestrator>();
            builder.Services.AddSingleton<ToolboxCatalog>();
            builder.Services.AddSingleton<UpdateCheckService>();
            builder.Services.AddSingleton(new AiCredentialService(AppSettingsService.Instance.ConfigFolder));
            builder.Services.AddSingleton<AiOAuthFlow>();
            builder.Services.AddSingleton<OpenAiResponsesClient>();
            builder.Services.AddSingleton<AiAuthService>();
            builder.Services.AddSingleton(new MediaCatalogSettingsService(AppSettingsService.Instance.ConfigFolder));
            builder.Services.AddSingleton(new NotificationSettingsService(AppSettingsService.Instance.ConfigFolder));
            builder.Services.AddSingleton<AppriseClient>();
            builder.Services.AddSingleton<MediaCatalogSourceProvider>();
            builder.Services.AddSingleton<MediaCatalogImageDownloader>();
            builder.Services.AddSingleton<TranslationModelProviderFactory>();
            builder.Services.AddSingleton(new TranslationTaskStore(AppSettingsService.Instance.ConfigFolder));
            builder.Services.AddSingleton(new TranslationJobStore(AppSettingsService.Instance.ConfigFolder));
            builder.Services.AddSingleton<SubtitleTranslationOrchestrator>();
            builder.Services.AddSingleton(new ProjectStore(AppSettingsService.Instance.ConfigFolder));
            builder.Services.AddSingleton<ProjectOrchestrator>();
            builder.Services.AddSingleton<IEditMapEditorHost>(provider => provider.GetRequiredService<ProjectOrchestrator>());
            builder.Services.AddSingleton<JobNotificationService>();
            builder.Services.AddHostedService(provider => provider.GetRequiredService<UpdateCheckService>());
            builder.Services.AddHostedService(provider => provider.GetRequiredService<JobNotificationService>());
            builder.Services.AddSingleton<CircuitHandler, MemoryReleaseScheduler>();
            builder.Services.AddRadzenComponents();
            builder.Services.AddRazorComponents().AddInteractiveServerComponents();

            WebApplication app = builder.Build();

            if (!app.Environment.IsDevelopment())
            {
                app.UseExceptionHandler("/Error", createScopeForErrors: true);
            }

            app.UseAntiforgery();
            app.UseStaticFiles();
            // Le richieste di anteprime, audio e allegati contano come lavoro fino a risposta scritta: il payload diventa libero solo allora
            app.Use(async (context, next) =>
            {
                if (!context.Request.Path.StartsWithSegments("/api"))
                {
                    await next(context);
                    return;
                }

                MemoryReleaseScheduler.EnterWork();
                try
                {
                    await next(context);
                }
                finally
                {
                    MemoryReleaseScheduler.ExitWork();
                }
            });
            app.MapGet("/api/edit-map-preview/{host}/{recordIndex:int}/{side}/{frameIndex:int}", (string host, int recordIndex, string side, int frameIndex, int width, int height, int? count, Guid? sessionId, HttpContext context, [FromServices] IEnumerable<IEditMapEditorHost> hosts, VideoFrameAccessService frameAccess) =>
            {
                IMediaSourceResolver resolver = MediaEndpoints.ResolveEditMapMedia(hosts, host, sessionId, recordIndex);
                return resolver == null ? Task.FromResult<IResult>(Results.NotFound()) : MediaEndpoints.ServePreview(resolver, recordIndex, side, frameIndex, width, height, count, context, frameAccess);
            });
            app.MapGet("/api/edit-map-audio/{host}/{recordIndex:int}/{side}", (string host, int recordIndex, string side, int trackId, double durationMs, string mode, string quality, Guid? sessionId, HttpContext context, [FromServices] IEnumerable<IEditMapEditorHost> hosts, AudioEnvelopeExtractor audioExtractor, VideoFrameAccessService frameAccess) =>
            {
                IMediaSourceResolver resolver = MediaEndpoints.ResolveEditMapMedia(hosts, host, sessionId, recordIndex);
                return resolver == null ? Task.FromResult<IResult>(Results.NotFound()) : MediaEndpoints.ServeAudioTimeline(resolver, recordIndex, side, trackId, durationMs, mode, quality, context, audioExtractor, frameAccess);
            });
            app.MapGet("/api/split-preview/{recordIndex:int}/{side}/{frameIndex:int}", (int recordIndex, string side, int frameIndex, int width, int height, int? count, Guid? sessionId, HttpContext context, SplitOrchestrator orchestrator, VideoFrameAccessService frameAccess) =>
            {
                IMediaSourceResolver resolver = sessionId.HasValue ? orchestrator.ResolveEditorMedia(sessionId.Value) : orchestrator;
                return resolver == null ? Task.FromResult<IResult>(Results.NotFound()) : MediaEndpoints.ServePreview(resolver, recordIndex, side, frameIndex, width, height, count, context, frameAccess);
            });
            app.MapGet("/api/split-audio/{recordIndex:int}/{side}", (int recordIndex, string side, int trackId, double durationMs, string mode, string quality, Guid? sessionId, HttpContext context, SplitOrchestrator orchestrator, AudioEnvelopeExtractor audioExtractor, VideoFrameAccessService frameAccess) =>
            {
                IMediaSourceResolver resolver = sessionId.HasValue ? orchestrator.ResolveEditorMedia(sessionId.Value) : orchestrator;
                return resolver == null ? Task.FromResult<IResult>(Results.NotFound()) : MediaEndpoints.ServeAudioTimeline(resolver, recordIndex, side, trackId, durationMs, mode, quality, context, audioExtractor, frameAccess);
            });
            app.MapGet("/api/metadata-attachment/{recordIndex:int}/{attachmentId:int}", (int recordIndex, int attachmentId, HttpContext context, MetadataOrchestrator orchestrator) =>
                MediaEndpoints.ServeMetadataAttachment(orchestrator, recordIndex, attachmentId, context));
            app.MapGet("/api/deep-analysis-diagnostics/{recordIndex:int}", (int recordIndex, HttpContext context, MergeOrchestrator orchestrator) =>
                MediaEndpoints.ServeDeepAnalysisDiagnostics(orchestrator, recordIndex, context));
            app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

            if (!desktopMode)
            {
                app.Run();
                return;
            }

            ToolboxCatalog toolboxCatalog = app.Services.GetRequiredService<ToolboxCatalog>();
            app.Lifetime.ApplicationStopping.Register(() =>
            {
                foreach (ToolboxCard card in toolboxCatalog.Cards)
                    toolboxCatalog.GetOrchestrator(card).Stop();
            });

            app.Start();

            IServer server = app.Services.GetRequiredService<IServer>();
            IServerAddressesFeature addressesFeature = server.Features.Get<IServerAddressesFeature>();
            string readyUrl = "";
            if (addressesFeature != null)
            {
                foreach (string address in addressesFeature.Addresses)
                {
                    readyUrl = address;
                    break;
                }
            }

            if (string.IsNullOrEmpty(readyUrl))
                throw new InvalidOperationException(AppText.T("web.desktop.noLocalAddress"));

            Console.Out.WriteLine("REMUXFORGE_READY " + JsonSerializer.Serialize(new { url = readyUrl }));
            Console.Out.Flush();

            _ = Task.Run(() =>
            {
                string command = Console.In.ReadLine();
                if (command == null || string.Equals(command, "SHUTDOWN", StringComparison.Ordinal))
                    app.Lifetime.StopApplication();
            });

            app.WaitForShutdown();
        }
    }
}
