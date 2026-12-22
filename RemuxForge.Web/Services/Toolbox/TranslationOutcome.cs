using Radzen;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Toolbox.SubtitleTranslation;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Esito di un'analisi o di una fase della Traduzione AI
    /// </summary>
    public enum TranslationOutcomeKind
    {
        /// <summary>Glossario proposto, da approvare</summary>
        Proposed,

        /// <summary>Fermata dallo Stop dell'utente</summary>
        Stopped,

        /// <summary>In pausa per il limite d'uso</summary>
        Paused,

        /// <summary>Fermata da un errore dell'accesso o del servizio</summary>
        Failed,

        /// <summary>File bloccati: il giro si ferma senza fermata</summary>
        Blocked,

        /// <summary>Traduzione conclusa, con la revisione AI che segue nello stesso giro</summary>
        Translated,

        /// <summary>Revisione AI conclusa: tocca alla revisione dell'utente</summary>
        Reviewed
    }

    /// <summary>
    /// Esito di un'analisi o di una fase della Traduzione AI, con la gravità e i testi dell'avviso nella pagina
    /// </summary>
    public sealed class TranslationOutcome
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="kind">Esito</param>
        /// <param name="severity">Gravità dell'avviso</param>
        /// <param name="title">Titolo dell'avviso</param>
        /// <param name="detail">Testo dell'avviso</param>
        private TranslationOutcome(TranslationOutcomeKind kind, NotificationSeverity severity, string title, string detail)
        {
            this.Kind = kind;
            this.Severity = severity;
            this.Title = title;
            this.Detail = detail;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Esito
        /// </summary>
        public TranslationOutcomeKind Kind { get; }

        /// <summary>
        /// Gravità dell'avviso
        /// </summary>
        public NotificationSeverity Severity { get; }

        /// <summary>
        /// Titolo dell'avviso
        /// </summary>
        public string Title { get; }

        /// <summary>
        /// Testo dell'avviso
        /// </summary>
        public string Detail { get; }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Esito dell'analisi: glossario proposto, fermata, pausa per il limite d'uso o errore
        /// </summary>
        /// <param name="analysis">Analisi conclusa o fermata</param>
        /// <param name="task">Lavoro dell'analisi</param>
        /// <returns>Esito, null se l'analisi non ne ha uno da avvisare</returns>
        public static TranslationOutcome FromAnalysis(TranslationAnalysis analysis, TranslationTask task)
        {
            if (analysis.Status == TranslationAnalysisStatus.Completed && task != null && task.Glossary != null)
                return new TranslationOutcome(TranslationOutcomeKind.Proposed, NotificationSeverity.Success, AppText.T("web.toolbox.subtitleTranslation.notifyProposed"),
                    AppText.Count("web.toolbox.subtitleTranslation.termsCount", task.Glossary.Terms.Count) + " · " + AppText.Count("web.toolbox.subtitleTranslation.charactersCount", task.Glossary.Characters.Count));
            if (analysis.Stop != null && analysis.Stop.Reason == TranslationStopReason.Stop)
                return new TranslationOutcome(TranslationOutcomeKind.Stopped, NotificationSeverity.Warning, AppText.T("web.toolbox.subtitleTranslation.notifyStopped"),
                    AppText.T("web.toolbox.subtitleTranslation.notifyResumable"));
            if (analysis.Stop != null && analysis.Stop.Reason == TranslationStopReason.UsageLimit)
                return new TranslationOutcome(TranslationOutcomeKind.Paused, NotificationSeverity.Warning, AppText.T("web.toolbox.subtitleTranslation.analysisPaused"), analysis.Stop.Message);
            if (analysis.Stop != null)
                return new TranslationOutcome(TranslationOutcomeKind.Failed, NotificationSeverity.Error, AppText.T("web.toolbox.subtitleTranslation.notifyFailed"), analysis.Stop.Message);
            return null;
        }

        /// <summary>
        /// Esito di una fase del giro: traduzione conclusa o con file bloccati, revisione AI conclusa o senza blocchi da rivedere,
        /// fermata, pausa per il limite d'uso o errore
        /// </summary>
        /// <param name="result">Fase conclusa o fermata</param>
        /// <returns>Esito, null se la fase non ne ha uno da avvisare</returns>
        public static TranslationOutcome FromPhase(TranslationPhaseResult result)
        {
            TranslationJob job = result.Job;
            TranslationStop stop = result.Stop;
            string name = result.Phase == TranslationJobPhase.Review ? "Review" : "Translation";

            if (stop != null && stop.Reason == TranslationStopReason.Stop)
                return new TranslationOutcome(TranslationOutcomeKind.Stopped, NotificationSeverity.Warning, AppText.T("web.toolbox.subtitleTranslation.notify" + name + "Stopped"),
                    AppText.T("web.toolbox.subtitleTranslation.notifyJobResumable"));
            if (stop != null && stop.Reason == TranslationStopReason.UsageLimit)
                return new TranslationOutcome(TranslationOutcomeKind.Paused, NotificationSeverity.Warning, AppText.T("web.toolbox.subtitleTranslation.notify" + name + "Paused"), stop.Message);
            if (stop != null)
                return new TranslationOutcome(TranslationOutcomeKind.Failed, NotificationSeverity.Error, AppText.T("web.toolbox.subtitleTranslation.notify" + name + "Failed"), stop.Message);
            if (result.Phase == TranslationJobPhase.Translation && job.Phase == TranslationJobPhase.Translation)
                return new TranslationOutcome(TranslationOutcomeKind.Blocked, NotificationSeverity.Warning, AppText.T("web.toolbox.subtitleTranslation.notifyBlocked"),
                    AppText.T("web.toolbox.subtitleTranslation.notifyBlockedDetail"));
            // Fase non passata oltre senza fermata: file bloccati, che dopo la traduzione non si ricominciano
            if (job.Phase == result.Phase)
                return new TranslationOutcome(TranslationOutcomeKind.Blocked, NotificationSeverity.Warning, AppText.T("web.toolbox.subtitleTranslation.notify" + name + "Blocked"),
                    AppText.T("web.toolbox.subtitleTranslation.notifyBlockedAfterDetail"));
            if (result.Phase == TranslationJobPhase.Translation)
                return new TranslationOutcome(TranslationOutcomeKind.Translated, NotificationSeverity.Success, AppText.T("web.toolbox.subtitleTranslation.notifyTranslated"),
                    AppText.Count("web.toolbox.subtitleTranslation.filesCount", job.FileIds.Count));
            if (result.Phase != TranslationJobPhase.Review)
                return null;
            if (result.NotReviewed > 0)
                return new TranslationOutcome(TranslationOutcomeKind.Reviewed, NotificationSeverity.Warning, AppText.T("web.toolbox.subtitleTranslation.notifyReviewedPartial"),
                    AppText.Count("web.toolbox.subtitleTranslation.notReviewedCount", result.NotReviewed, AppText.Count("web.toolbox.subtitleTranslation.correctedCount", result.Corrected)));
            if (result.ReviewBlocks > 0)
                return new TranslationOutcome(TranslationOutcomeKind.Reviewed, NotificationSeverity.Success, AppText.T("web.toolbox.subtitleTranslation.notifyReviewed"),
                    AppText.Count("web.toolbox.subtitleTranslation.correctedCount", result.Corrected));
            return new TranslationOutcome(TranslationOutcomeKind.Reviewed, NotificationSeverity.Info, AppText.T("web.toolbox.subtitleTranslation.notifyReviewed"),
                AppText.T("web.toolbox.subtitleTranslation.notifyNothingToReview"));
        }

        #endregion
    }
}
