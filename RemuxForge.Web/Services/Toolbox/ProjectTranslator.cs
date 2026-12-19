using RemuxForge.Core.Localization;
using RemuxForge.Core.Toolbox.Projects;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Lavori di traduzione del giro di un Project nella card Traduzione: li crea con il Project come proprietario, li apre quando la
    /// card è libera, ne aspetta analisi e traduzione e riporta lo stato di ogni sottotitolo estratto
    /// </summary>
    public sealed class ProjectTranslator : IProjectTranslator
    {
        #region Costanti

        /// <summary>
        /// Prefisso delle chiavi di testo della card Project
        /// </summary>
        private const string TEXT_PREFIX = "web.toolbox.project";

        /// <summary>
        /// Reason of the translation waiting for the approval of the proposed glossary
        /// </summary>
        public const string GLOSSARY_PENDING = TEXT_PREFIX + ".translationGlossaryPending";

        /// <summary>
        /// Reason of the translation waiting for the approval of the review
        /// </summary>
        public const string REVIEW_PENDING = TEXT_PREFIX + ".translationReviewPending";

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Card Traduzione
        /// </summary>
        private readonly SubtitleTranslationOrchestrator _translation;

        /// <summary>
        /// Riga del log del Project
        /// </summary>
        private readonly Action<string> _log;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="translation">Card Traduzione</param>
        /// <param name="log">Riga del log del Project</param>
        public ProjectTranslator(SubtitleTranslationOrchestrator translation, Action<string> log)
        {
            this._translation = translation;
            this._log = log;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Crea il lavoro di una riga con i sottotitoli estratti, con il Project come proprietario, e lo apre
        /// </summary>
        /// <param name="project">Project proprietario</param>
        /// <param name="settings">Impostazione del lavoro</param>
        /// <param name="files">Sottotitoli estratti da tradurre</param>
        /// <param name="error">Motivo per cui il lavoro non nasce</param>
        /// <returns>Identificativo del lavoro, vuoto se non è nato</returns>
        public string CreateTask(Project project, TranslationTaskSettings settings, List<string> files, out string error)
        {
            TranslationTask created = this._translation.CreateTask(settings, files, new TranslationTaskOwner { Id = project.Id, Name = ProjectOrchestrator.DisplayName(project) }, out _);
            error = created == null ? AppText.T(TEXT_PREFIX + ".translationBusy") : "";
            return created?.Id ?? "";
        }

        /// <summary>
        /// Fa l'analisi del lavoro, se manca o si è fermata, e la aspetta; con l'approvazione automatica approva il glossario proposto
        /// </summary>
        /// <param name="taskId">Lavoro</param>
        /// <param name="approveGlossary">True per approvare da sé il glossario proposto</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        /// <returns>Motivo per cui l'analisi o l'approvazione non partono, vuoto se partite o non necessarie</returns>
        public string Analyze(string taskId, bool approveGlossary, CancellationToken cancellationToken)
        {
            if (!this.Open(taskId))
                return "";

            TranslationTask task = this._translation.CurrentTask;
            if ((task.Analysis == null || task.Analysis.Status == TranslationAnalysisStatus.Stopped) && !cancellationToken.IsCancellationRequested)
            {
                TranslationRefusal refusal = this._translation.StartAnalysis();
                if (refusal != null)
                    return AppText.F(TEXT_PREFIX + ".translationRefused", refusal.Title, refusal.Message);
                this.Wait();
                task = this._translation.CurrentTask;
                if (task.Analysis?.Status == TranslationAnalysisStatus.Completed && task.Glossary != null)
                    this._log(AppText.Count(TEXT_PREFIX + ".translationAnalyzed", task.Glossary.Terms.Count));
            }

            if (approveGlossary && !cancellationToken.IsCancellationRequested && this._translation.CanApprove && task.Glossary?.Status == GlossaryStatus.Draft)
            {
                TranslationRefusal refusal = this._translation.ApproveGlossary();
                if (refusal != null)
                    return AppText.F(TEXT_PREFIX + ".translationRefused", refusal.Title, refusal.Message);
                this._log(AppText.T(TEXT_PREFIX + ".translationGlossaryApproved"));
            }
            return "";
        }

        /// <summary>
        /// Con il glossario approvato avvia o riprende la traduzione e la aspetta; con la chiusura automatica approva la revisione se
        /// non restano battute non tradotte; a revisione approvata scrive i tradotti accanto ai sottotitoli estratti
        /// </summary>
        /// <param name="taskId">Lavoro</param>
        /// <param name="closeReview">True per chiudere da sé la revisione senza battute non tradotte</param>
        /// <param name="missing">Sottotitoli estratti il cui tradotto manca nella cartella di lavoro: si riscrivono</param>
        /// <param name="refusal">Motivo per cui la traduzione non parte, vuoto se partita o non necessaria</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        /// <returns>Tradotti scritti</returns>
        public List<ProjectTranslatedFile> Translate(string taskId, bool closeReview, List<string> missing, out string refusal, CancellationToken cancellationToken)
        {
            List<ProjectTranslatedFile> written = new List<ProjectTranslatedFile>();
            refusal = "";
            if (!this.Open(taskId))
                return written;

            TranslationTask task = this._translation.CurrentTask;
            TranslationJob job = this._translation.Job;
            if (task.Glossary?.Status == GlossaryStatus.Approved && this._translation.CanStartJob && job?.Phase != TranslationJobPhase.UserReview)
            {
                TranslationRefusal started = this._translation.StartJob();
                if (started != null)
                    refusal = AppText.F(TEXT_PREFIX + ".translationRefused", started.Title, started.Message);
                else
                    this.Wait();
                if (cancellationToken.IsCancellationRequested)
                    return written;
                job = this._translation.Job;
            }

            if (closeReview && task.ReachedStep < TranslationTaskStep.Export && this._translation.CanEditCues)
            {
                // La revisione si approva da sola solo senza battute non tradotte; quelle da controllare passano e restano segnalate
                int untranslated = this._translation.CountUntranslated();
                if (untranslated == 0)
                    this._translation.ApproveReview();
                this._log(untranslated == 0 ? AppText.T(TEXT_PREFIX + ".translationReviewApproved") : AppText.Count(TEXT_PREFIX + ".translationUntranslated", untranslated));
            }

            List<TranslationExportRow> rows = task.ReachedStep >= TranslationTaskStep.Export && this._translation.CanEditCues && (!job.Exported || missing.Count > 0)
                ? this._translation.ExportSubtitles("") : null;
            foreach (TranslationExportRow row in rows?.Where(item => item.Written) ?? Enumerable.Empty<TranslationExportRow>())
            {
                TranslationTaskFile file = task.Files.Find(item => item.Id == row.FileId);
                written.Add(new ProjectTranslatedFile { SourcePath = file.Path, OutputPath = row.OutputPath, Encoding = file.Encoding });
            }
            return written;
        }

        /// <summary>
        /// Stato del lavoro per ogni sottotitolo estratto che contiene: analisi, glossario, giro, pause, file bloccati o tolti, revisione
        /// ed export
        /// </summary>
        /// <param name="taskId">Lavoro</param>
        /// <returns>Stato, null se il lavoro non si apre</returns>
        public ProjectTranslationStatus StatusOf(string taskId)
        {
            if (!this.Open(taskId))
                return null;

            TranslationTask task = this._translation.CurrentTask;
            TranslationJob job = this._translation.Job;
            List<TranslationJobFileRow> rows = this._translation.GetTranslationRows();
            ProjectTranslationStatus status = new ProjectTranslationStatus
            {
                GlossaryPending = task.Analysis?.Status == TranslationAnalysisStatus.Completed && task.Glossary?.Status == GlossaryStatus.Draft
            };
            TranslationStop stop = job?.Status == TranslationJobStatus.Paused ? job.Pause : task.Analysis?.Stop;
            ProjectReason pause = stop == null ? ProjectReason.Of(TEXT_PREFIX + ".translationPause.Stop") : ProjectReason.Of(TEXT_PREFIX + ".translationPause." + stop.Reason, stop.Message ?? "");
            foreach (TranslationTaskFile file in task.Files)
            {
                TranslationJobFileRow row = rows.Find(item => item.FileId == file.Id);
                status.Files[file.Path] = true switch
                {
                    _ when task.Analysis == null => (ProjectStepStatus.Pending, ProjectReason.None),
                    _ when task.Analysis.Status == TranslationAnalysisStatus.Running => (ProjectStepStatus.Running, ProjectReason.None),
                    _ when task.Analysis.Status == TranslationAnalysisStatus.Stopped => (ProjectStepStatus.WaitingForUser, pause),
                    _ when task.Glossary == null || task.Glossary.Status == GlossaryStatus.Draft => (ProjectStepStatus.WaitingForUser, ProjectReason.Of(GLOSSARY_PENDING)),
                    _ when job == null => (ProjectStepStatus.Pending, ProjectReason.None),
                    _ when row == null => (ProjectStepStatus.Error, ProjectReason.Of(TEXT_PREFIX + ".translationFileExcluded")),
                    _ when row.Status == TranslationFileStatus.Blocked => (ProjectStepStatus.WaitingForUser, ProjectReason.Of("web.toolbox.subtitleTranslation.fileRejected." + row.BlockedReason)),
                    _ when job.Status == TranslationJobStatus.Running => (ProjectStepStatus.Running, ProjectReason.None),
                    _ when job.Status == TranslationJobStatus.Paused => (ProjectStepStatus.WaitingForUser, pause),
                    _ when job.Phase != TranslationJobPhase.UserReview => (ProjectStepStatus.Pending, ProjectReason.None),
                    _ when task.ReachedStep < TranslationTaskStep.Export => (ProjectStepStatus.WaitingForUser, ProjectReason.Of(REVIEW_PENDING)),
                    _ when !job.Exported => (ProjectStepStatus.Pending, ProjectReason.None),
                    _ => (row.ToReview > 0 ? ProjectStepStatus.DoneWithWarnings : ProjectStepStatus.Done, ProjectReason.None)
                };
            }
            return status;
        }

        /// <summary>
        /// Elimina i lavori del Project che le sue righe non usano più; un lavoro che la card Traduzione tiene occupato resta, e si elimina
        /// alla volta successiva
        /// </summary>
        /// <param name="projectId">Project proprietario</param>
        /// <param name="used">Lavori che le righe del Project usano</param>
        /// <returns>True se non resta nessun lavoro del Project fuori da quelli usati</returns>
        public bool DeleteUnusedTasks(string projectId, HashSet<string> used)
        {
            bool deleted = true;
            foreach (TranslationTask task in this._translation.ListTasks().Where(item => item.Owner?.Id == projectId && !used.Contains(item.Id)))
                deleted &= this._translation.DeleteOwnedTask(task.Id, projectId);
            return deleted;
        }

        /// <summary>
        /// File di un lavoro per un sottotitolo estratto, con il lavoro aperto nella card
        /// </summary>
        /// <param name="taskId">Lavoro</param>
        /// <param name="path">Sottotitolo estratto</param>
        /// <returns>Identificativo del file, vuoto se il lavoro non si apre o non lo contiene</returns>
        public string FileIdOf(string taskId, string path)
        {
            if (!this.Open(taskId))
                return "";
            return this._translation.CurrentTask?.Files.Find(file => file.Path == path)?.Id ?? "";
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Apre nella card Traduzione un lavoro, se non è già quello aperto e la card è libera
        /// </summary>
        /// <param name="taskId">Lavoro</param>
        /// <returns>True se il lavoro è aperto nella card</returns>
        private bool Open(string taskId)
        {
            if (this._translation.CurrentTask?.Id != taskId && !this._translation.IsBusy)
            {
                try
                {
                    this._translation.OpenTask(taskId);
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is JsonException))
                        throw;
                    this._log(AppText.F(TEXT_PREFIX + ".translationNotOpened", ex.Message));
                }
            }

            return this._translation.CurrentTask?.Id == taskId;
        }

        /// <summary>
        /// Aspetta che la card Traduzione finisca l'operazione partita per il Project; lo Stop del Project ferma anche lei
        /// </summary>
        private void Wait()
        {
            using ManualResetEventSlim idle = new ManualResetEventSlim(false);
            void Changed()
            {
                if (!this._translation.IsBusy)
                    idle.Set();
            }

            this._translation.OnProgressChanged += Changed;
            try
            {
                while (!idle.Wait(1000))
                    Changed();
            }
            finally
            {
                this._translation.OnProgressChanged -= Changed;
            }
        }

        #endregion
    }
}
