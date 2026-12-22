using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using RemuxForge.Core.Notifications;
using RemuxForge.Core.Toolbox.Projects;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using RemuxForge.Web.Services.Toolbox;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace RemuxForge.Web.Services.Notifications
{
    /// <summary>
    /// Manda ad Apprise una notifica per operazione quando un lavoro di Remux, Traduzione AI o Progetto finisce, finisce con errori o
    /// richiede un intervento; gira lato server e notifica anche senza pagine aperte. Lo Stop dell'utente non notifica
    /// </summary>
    public class JobNotificationService : BackgroundService
    {
        #region Costanti

        /// <summary>
        /// Voci al massimo nominate in un elenco della notifica, poi «e altri M»
        /// </summary>
        private const int MAX_LISTED_ITEMS = 10;

        #endregion

        #region Variabili di classe

        private readonly ProjectOrchestrator _project;
        private readonly SubtitleTranslationOrchestrator _translation;
        private readonly NotificationSettingsService _settings;
        private readonly AppriseClient _client;
        private readonly ILogger<JobNotificationService> _logger;

        /// <summary>
        /// Notifiche da mandare, in ordine: gli eventi accodano dal thread del lavoro senza aspettare l'invio
        /// </summary>
        private readonly Channel<PendingNotification> _queue;

        #endregion

        #region Costruttore

        /// <summary>
        /// Si iscrive agli eventi di esito degli orchestratori
        /// </summary>
        /// <param name="merge">Orchestratore del Remux</param>
        /// <param name="translation">Orchestratore della Traduzione AI</param>
        /// <param name="project">Orchestratore del Progetto</param>
        /// <param name="settings">Impostazioni delle notifiche</param>
        /// <param name="client">Client di Apprise API</param>
        /// <param name="logger">Log del server</param>
        public JobNotificationService(MergeOrchestrator merge, SubtitleTranslationOrchestrator translation, ProjectOrchestrator project,
            NotificationSettingsService settings, AppriseClient client, ILogger<JobNotificationService> logger)
        {
            this._project = project;
            this._translation = translation;
            this._settings = settings;
            this._client = client;
            this._logger = logger;
            this._queue = Channel.CreateUnbounded<PendingNotification>(new UnboundedChannelOptions { SingleReader = true });

            merge.OnOperationFinished += this.HandleRemuxOperation;
            translation.OnAnalysisFinished += this.HandleTranslationAnalysis;
            translation.OnPhaseFinished += this.HandleTranslationPhase;
            project.RunNotice += this.HandleProjectNotice;
            project.RunFailed += this.HandleProjectFailed;
        }

        #endregion

        #region Metodi protetti

        /// <summary>
        /// Manda le notifiche accodate, una alla volta; un invio fallito va nel log del server senza URL né credenziali
        /// </summary>
        /// <param name="stoppingToken">Token di arresto dell'host</param>
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await foreach (PendingNotification pending in this._queue.Reader.ReadAllAsync(stoppingToken))
                {
                    AppriseSendResult result = await this._client.SendAsync(pending.Settings, pending.Title, pending.Body, pending.Type, stoppingToken);
                    if (result.Succeeded)
                        continue;
                    if (result.StatusCode != 0)
                        this._logger.LogWarning("Apprise notification not sent: HTTP {StatusCode}", result.StatusCode);
                    else
                        this._logger.LogWarning("Apprise notification not sent: {ErrorKind}", result.ErrorKind);
                }
            }
            catch (OperationCanceledException)
            {
                // Arresto dell'host: le notifiche ancora in coda si perdono
            }
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Accoda la notifica se le notifiche sono attive, l'URL Apprise c'è e la coppia lavoro × esito è spuntata
        /// </summary>
        /// <param name="job">Lavoro</param>
        /// <param name="outcome">Esito</param>
        /// <param name="title">Titolo</param>
        /// <param name="body">Corpo</param>
        private void Publish(NotificationJob job, NotificationOutcome outcome, string title, string body)
        {
            NotificationSettings settings = this._settings.Load();
            if (!settings.Enabled || settings.AppriseUrl.Length == 0 || !settings.IsSelected(job, outcome))
                return;

            AppriseNotificationType type = outcome switch
            {
                NotificationOutcome.Finished => AppriseNotificationType.Success,
                NotificationOutcome.ActionRequired => AppriseNotificationType.Warning,
                _ => AppriseNotificationType.Failure
            };
            this._queue.Writer.TryWrite(new PendingNotification(settings, title, body, type));
        }

        /// <summary>
        /// Notifica la fine di un'analisi o di un mux del Remux: errori se un episodio è in errore o un'eccezione l'ha interrotta,
        /// intervento richiesto se l'analisi lascia mappe da rivedere nell'editor, altrimenti finito
        /// </summary>
        /// <param name="summary">Esito dell'operazione</param>
        private void HandleRemuxOperation(RemuxOperationSummary summary)
        {
            bool analysis = summary.Kind == RemuxOperationKind.Analysis;
            NotificationJob job = analysis ? NotificationJob.RemuxAnalysis : NotificationJob.RemuxMerge;
            NotificationOutcome outcome = summary.HasErrors ? NotificationOutcome.Errors : summary.Waiting.Count > 0 ? NotificationOutcome.ActionRequired : NotificationOutcome.Finished;
            List<string> lines = new List<string>();
            string title;

            // Un lotto senza episodi da lavorare non ha un esito da notificare
            if (summary.Stopped || (outcome == NotificationOutcome.Finished && summary.Completed == 0))
                return;

            if (analysis)
            {
                title = AppText.T(outcome == NotificationOutcome.Errors ? "notifications.remux.analysisErrors" :
                    outcome == NotificationOutcome.ActionRequired ? "notifications.remux.analysisActionRequired" : "notifications.remux.analysisFinished");
                if (summary.Completed > 0 || outcome == NotificationOutcome.Finished)
                    lines.Add(AppText.Count("notifications.remux.analyzed", summary.Completed));
            }
            else
            {
                title = AppText.T(outcome == NotificationOutcome.Errors ? "notifications.remux.mergeErrors" : "notifications.remux.mergeFinished");
                if (summary.Completed > 0 || outcome == NotificationOutcome.Finished)
                    lines.Add(AppText.Count("notifications.remux.done", summary.Completed, Utils.FormatDuration(summary.ElapsedMs)));
            }
            if (summary.FailureMessage.Length > 0)
                lines.Add(AppText.F("notifications.remux.failed", summary.FailureMessage));
            if (summary.Errors.Count > 0)
                lines.Add(AppText.Count("notifications.remux.errors", summary.Errors.Count) + "\n" + ListItems(summary.Errors));
            if (summary.Waiting.Count > 0)
                lines.Add(AppText.Count("notifications.remux.waiting", summary.Waiting.Count) + "\n" + ListItems(summary.Waiting));
            if (summary.Skipped > 0)
                lines.Add(AppText.Count("notifications.remux.skipped", summary.Skipped));

            this.Publish(job, outcome, title, string.Join("\n", lines));
        }

        /// <summary>
        /// Notifica la fine dell'analisi della Traduzione: glossario da approvare, pausa o errore
        /// </summary>
        /// <param name="analysis">Analisi conclusa o fermata</param>
        private void HandleTranslationAnalysis(TranslationAnalysis analysis)
        {
            TranslationTask task = this._translation.CurrentTask;
            if (task == null || this.IsProjectRunTask(task))
                return;

            this.PublishTranslation(task, TranslationOutcome.FromAnalysis(analysis, task), "");
        }

        /// <summary>
        /// Notifica la fine o la fermata di una fase del giro della Traduzione; l'esito di un lavoro che non è più quello aperto lo
        /// riporta il Progetto che l'ha chiuso
        /// </summary>
        /// <param name="result">Fase conclusa o fermata</param>
        private void HandleTranslationPhase(TranslationPhaseResult result)
        {
            TranslationTask task = this._translation.CurrentTask;
            if (task == null || result.Job.TaskId != task.Id || this.IsProjectRunTask(task))
                return;

            this.PublishTranslation(task, TranslationOutcome.FromPhase(result), AppText.Count("web.toolbox.subtitleTranslation.filesCount", result.Job.FileIds.Count));
        }

        /// <summary>
        /// Notifica un esito della Traduzione: glossario o file bloccati richiedono un intervento, la revisione AI conclusa lascia la
        /// revisione all'utente, pausa ed errore vanno negli errori; lo Stop dell'utente e la traduzione seguita dalla revisione tacciono
        /// </summary>
        /// <param name="task">Lavoro</param>
        /// <param name="outcome">Esito, null senza esito da avvisare</param>
        /// <param name="files">Conteggio dei file della revisione conclusa</param>
        private void PublishTranslation(TranslationTask task, TranslationOutcome outcome, string files)
        {
            if (outcome == null)
                return;

            (NotificationOutcome result, string titleKey) = outcome.Kind switch
            {
                TranslationOutcomeKind.Proposed => (NotificationOutcome.ActionRequired, "notifications.translation.glossary"),
                TranslationOutcomeKind.Blocked => (NotificationOutcome.ActionRequired, "notifications.translation.blocked"),
                TranslationOutcomeKind.Reviewed => (NotificationOutcome.Finished, "notifications.translation.ready"),
                TranslationOutcomeKind.Paused => (NotificationOutcome.Errors, "notifications.translation.paused"),
                TranslationOutcomeKind.Failed => (NotificationOutcome.Errors, "notifications.translation.failed"),
                // Lo Stop dell'utente e la traduzione seguita dalla revisione nello stesso giro non notificano
                _ => (NotificationOutcome.Finished, "")
            };
            if (titleKey.Length == 0)
                return;

            string detail = outcome.Kind == TranslationOutcomeKind.Reviewed ? files + " · " + outcome.Detail : outcome.Detail;
            this.Publish(NotificationJob.Translation, result, AppText.T(titleKey), task.Name + "\n" + outcome.Title + (detail.Length > 0 ? ": " + detail : ""));
        }

        /// <summary>
        /// Indica se il lavoro della Traduzione l'ha avviato il giro del Progetto aperto, che ne riporta l'esito nella sua fermata
        /// </summary>
        /// <param name="task">Lavoro</param>
        /// <returns>True se il giro del Progetto è in corso e il lavoro è suo</returns>
        private bool IsProjectRunTask(TranslationTask task)
        {
            Project project = this._project.CurrentProject;
            return this._project.IsBusy && project != null && task.Owner != null && task.Owner.Id == project.Id;
        }

        /// <summary>
        /// Notifica la fermata o la fine del giro del Progetto
        /// </summary>
        /// <param name="notice">Avviso del giro</param>
        private void HandleProjectNotice(ProjectRunNotice notice)
        {
            NotificationOutcome outcome = notice.State switch
            {
                ProjectRunState.Finished => NotificationOutcome.Finished,
                ProjectRunState.WaitingForUser => NotificationOutcome.ActionRequired,
                _ => NotificationOutcome.Errors
            };
            Project project = this._project.CurrentProject;

            this.Publish(NotificationJob.Project, outcome, AppText.F("notifications.project.title", project != null ? project.Name : "", notice.Title), ListItems(notice.Items));
        }

        /// <summary>
        /// Notifica il giro del Progetto interrotto da un errore imprevisto
        /// </summary>
        /// <param name="projectName">Nome del Progetto</param>
        /// <param name="message">Messaggio dell'errore</param>
        private void HandleProjectFailed(string projectName, string message)
        {
            this.Publish(NotificationJob.Project, NotificationOutcome.Errors, AppText.F("notifications.project.title", projectName, AppText.T("notifications.project.runFailed")), message);
        }

        /// <summary>
        /// Elenco di una voce per riga, con al massimo le prime voci nominate e il numero delle altre
        /// </summary>
        /// <param name="items">Voci</param>
        /// <returns>Elenco</returns>
        private static string ListItems(List<string> items)
        {
            string listed = string.Join("\n", items.Take(MAX_LISTED_ITEMS));
            return items.Count > MAX_LISTED_ITEMS ? listed + "\n" + AppText.F("notifications.moreItems", items.Count - MAX_LISTED_ITEMS) : listed;
        }

        #endregion

        #region Classi annidate

        /// <summary>
        /// Notifica accodata, con le impostazioni del momento in cui è nata
        /// </summary>
        private sealed class PendingNotification
        {
            /// <summary>
            /// Costruttore
            /// </summary>
            /// <param name="settings">Impostazioni con URL e credenziali</param>
            /// <param name="title">Titolo</param>
            /// <param name="body">Corpo</param>
            /// <param name="type">Tipo Apprise</param>
            public PendingNotification(NotificationSettings settings, string title, string body, AppriseNotificationType type)
            {
                this.Settings = settings;
                this.Title = title;
                this.Body = body;
                this.Type = type;
            }

            /// <summary>Impostazioni con URL e credenziali</summary>
            public NotificationSettings Settings { get; }

            /// <summary>Titolo</summary>
            public string Title { get; }

            /// <summary>Corpo</summary>
            public string Body { get; }

            /// <summary>Tipo Apprise</summary>
            public AppriseNotificationType Type { get; }
        }

        #endregion
    }
}
