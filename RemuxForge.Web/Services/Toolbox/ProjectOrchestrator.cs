using RemuxForge.Core.Localization;
using RemuxForge.Core.Toolbox.Projects;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Orchestratore della card Project: elenco dei Project salvati, Project aperto e suo salvataggio. Ogni modifica del Project
    /// aperto si salva subito
    /// </summary>
    public sealed class ProjectOrchestrator : ToolboxOrchestratorBase
    {
        #region Costanti

        /// <summary>
        /// Prefisso delle chiavi di testo della card
        /// </summary>
        private const string TEXT_PREFIX = "web.toolbox.project";

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Project salvati
        /// </summary>
        private readonly ProjectStore _store;

        /// <summary>
        /// Card Traduzione, che tiene i lavori di traduzione dei Project
        /// </summary>
        private readonly SubtitleTranslationOrchestrator _translation;

        /// <summary>
        /// Project aperto, null con l'elenco
        /// </summary>
        private Project _project;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="store">Project salvati</param>
        /// <param name="translation">Card Traduzione</param>
        public ProjectOrchestrator(ProjectStore store, SubtitleTranslationOrchestrator translation) : base(TEXT_PREFIX)
        {
            this._store = store;
            this._translation = translation;
            this._project = null;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Project salvati, dal più recente
        /// </summary>
        /// <returns>Project letti</returns>
        public List<Project> ListProjects()
        {
            return this._store.List();
        }

        /// <summary>
        /// Crea un Project nuovo e lo apre; su disco nasce alla prima modifica
        /// </summary>
        public void NewProject()
        {
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return;
                this.ResetOpenState(this._store.Create());
            }

            this.AppendLog(AppText.T(TEXT_PREFIX + ".created"));
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Apre un Project salvato
        /// </summary>
        /// <param name="id">Identificativo del Project</param>
        /// <returns>Messaggio d'errore, vuoto se il Project è aperto</returns>
        public string OpenProject(string id)
        {
            Project project;
            try
            {
                project = this._store.Load(id);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is JsonException || ex is InvalidDataException || ex is UnauthorizedAccessException))
                    throw;
                return ex.Message;
            }

            lock (this.StateLock)
            {
                if (this.BusyState)
                    return AppText.T(TEXT_PREFIX + ".busy");
                this.ResetOpenState(project);
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".opened", DisplayName(project)));
            this.NotifyRecordsChanged();
            return "";
        }

        /// <summary>
        /// Chiude il Project aperto e torna all'elenco
        /// </summary>
        public void CloseProject()
        {
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return;
                this.ResetOpenState(null);
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Cancella un Project con tutto il suo stato su disco, compresi i suoi lavori di traduzione
        /// </summary>
        /// <param name="project">Project dell'elenco</param>
        /// <returns>True se cancellato</returns>
        public bool DeleteProject(Project project)
        {
            if (this.IsBusy)
                return false;
            foreach (ProjectTranslation translation in project.Rows.Where(row => row.Translation != null && row.Translation.TaskId.Length > 0).Select(row => row.Translation))
            {
                if (!this._translation.DeleteOwnedTask(translation.TaskId, project.Id))
                    return false;
            }

            lock (this.StateLock)
            {
                if (this.BusyState)
                    return false;
                if (this._project != null && this._project.Id == project.Id)
                    this.ResetOpenState(null);
                this._store.Delete(project.Id);
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".deleted", DisplayName(project)));
            this.NotifyRecordsChanged();
            return true;
        }

        /// <summary>
        /// Applica una modifica al Project aperto, la salva e avvisa la pagina; con un'operazione in corso non cambia nulla
        /// </summary>
        /// <param name="change">Modifica del Project aperto</param>
        public void Update(Action<Project> change)
        {
            lock (this.StateLock)
            {
                if (this._project == null || this.BusyState)
                    return;
                change(this._project);
                this._store.Save(this._project);
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Nome del Project per elenco, briciole e log
        /// </summary>
        /// <param name="project">Project</param>
        /// <returns>Nome, o il segnaposto per un Project senza nome</returns>
        public static string DisplayName(Project project)
        {
            return string.IsNullOrWhiteSpace(project.Name) ? AppText.T(TEXT_PREFIX + ".unnamed") : project.Name;
        }

        /// <summary>
        /// Nome dello stato del giro per elenco e barra d'avanzamento
        /// </summary>
        /// <param name="state">Stato del giro</param>
        /// <returns>Nome, vuoto per un giro non avviato</returns>
        public static string RunStateLabel(ProjectRunState state)
        {
            return state == ProjectRunState.NotStarted ? "" : AppText.T(TEXT_PREFIX + ".run." + state);
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Sostituisce il Project aperto; da chiamare sotto StateLock
        /// </summary>
        /// <param name="project">Project da aprire, null per l'elenco</param>
        private void ResetOpenState(Project project)
        {
            this._project = project;
            this.ProgressState.IdleStatus = project != null ? RunStateLabel(project.RunState) : "";
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Project aperto, null con l'elenco
        /// </summary>
        public Project CurrentProject
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._project;
                }
            }
        }

        #endregion
    }
}
