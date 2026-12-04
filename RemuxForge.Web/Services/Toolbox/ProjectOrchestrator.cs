using RemuxForge.Core.Configuration;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using RemuxForge.Core.Toolbox.Projects;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Orchestratore della card Project: elenco dei Project salvati, Project aperto e suo salvataggio, lettura di file e tracce della
    /// Definizione. Ogni modifica del Project aperto si salva subito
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

        /// <summary>
        /// File di ogni Lang fra cui scegliere l'abbinamento a mano, letti alla prima richiesta dopo una modifica
        /// </summary>
        private readonly Dictionary<string, List<string>> _langFiles;

        /// <summary>
        /// Tracce lette dall'ultimo «Aggiorna» del Project aperto, null prima
        /// </summary>
        private ProjectTrackReading _reading;

        /// <summary>
        /// Inventario degli episodi inclusi dalle tracce lette, null prima del primo «Aggiorna»
        /// </summary>
        private ProjectInventory _inventory;

        #endregion

        #region Eventi

        /// <summary>
        /// Fine della lettura di file e tracce: true se tutti i file si sono letti, con il riepilogo o il motivo
        /// </summary>
        public event Action<bool, string> OnRefreshCompleted;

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
            this._langFiles = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            this._reading = null;
            this._inventory = null;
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
        /// Applica una modifica al Project aperto, ricalcola l'inventario con la tabella del risultato, salva e avvisa la pagina; con
        /// un'operazione in corso non cambia nulla
        /// </summary>
        /// <param name="change">Modifica del Project aperto</param>
        public void Update(Action<Project> change)
        {
            lock (this.StateLock)
            {
                if (this._project == null || this.BusyState)
                    return;
                change(this._project);
                // Percorsi e ricorsione cambiano i file fra cui scegliere a mano: si rileggono alla prossima richiesta
                this._langFiles.Clear();
                // Episodi inclusi e abbinamenti cambiano l'inventario
                this.RebuildInventory();
                this._store.Save(this._project);
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Aggiunge una Lang senza file
        /// </summary>
        public void AddLang()
        {
            this.Update(project => project.AddLang());
        }

        /// <summary>
        /// Toglie una Lang con i suoi abbinamenti e quanto il Project ha di suo
        /// </summary>
        /// <param name="langId">Lang</param>
        public void RemoveLang(string langId)
        {
            string label = "";
            this.Update(project =>
            {
                ProjectLang lang = project.Langs.Find(item => item.Id == langId);
                if (lang == null)
                    return;
                label = LangLabel(project, lang);
                project.RemoveLang(langId);
            });

            if (label.Length > 0)
                this.AppendLog(AppText.F(TEXT_PREFIX + ".langRemoved", label));
        }

        /// <summary>
        /// Include o esclude un episodio
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="included">True se l'episodio è del Project</param>
        public void SetIncluded(string elementId, bool included)
        {
            this.Update(project =>
            {
                ProjectElement element = project.Elements.Find(item => item.Id == elementId);
                if (element != null)
                    element.Included = included;
            });
        }

        /// <summary>
        /// Include o esclude tutti gli episodi
        /// </summary>
        /// <param name="included">True se gli episodi sono del Project</param>
        public void SetAllIncluded(bool included)
        {
            this.Update(project =>
            {
                foreach (ProjectElement element in project.Elements)
                    element.Included = included;
            });
        }

        /// <summary>
        /// Abbina a mano un file Lang a un episodio; «Aggiorna» conserva la scelta finché il file esiste. Un episodio che con quella Lang
        /// era senza abbinamento entra nel Project
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <param name="langPath">File Lang scelto</param>
        public void SetManualMatch(string elementId, string langId, string langPath)
        {
            string label = "";
            this.Update(project =>
            {
                ProjectElement element = project.Elements.Find(item => item.Id == elementId);
                if (element == null || string.IsNullOrEmpty(langPath) || !project.Langs.Exists(lang => lang.Id == langId))
                    return;
                ProjectLangMatch match = element.MatchOf(langId);
                if (match == null)
                {
                    match = new ProjectLangMatch { LangId = langId };
                    element.Matches.Add(match);
                }
                if (match.LangPath.Length == 0)
                    element.Included = true;
                match.LangPath = langPath;
                match.Manual = true;
                label = project.EpisodeLabel(element);
                if (label.Length == 0)
                    label = Path.GetFileName(element.SourcePath);
            });

            if (label.Length > 0)
                this.AppendLog(AppText.F(TEXT_PREFIX + ".manualMatch", label, Path.GetFileName(langPath)));
        }

        /// <summary>
        /// Salva l'abbinamento al catalogo
        /// </summary>
        /// <param name="catalog">Titolo con l'abbinamento degli episodi, null per toglierlo</param>
        public void SaveCatalog(ProjectCatalogMatch catalog)
        {
            this.Update(project => project.Catalog = catalog);
        }

        /// <summary>
        /// «Aggiorna»: legge i file Source e Lang, li abbina con il pattern conservando gli abbinamenti a mano e legge le tracce di tutti
        /// gli episodi, da cui vengono l'inventario e la lingua di ogni Lang
        /// </summary>
        /// <returns>Motivo per cui la lettura non parte, vuoto se è partita</returns>
        public string Refresh()
        {
            Project project = this.CurrentProject;
            if (project == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            bool sourceFile = File.Exists(project.SourcePath);
            if (!sourceFile && !Directory.Exists(project.SourcePath))
                return AppText.T(TEXT_PREFIX + ".sourceMissing");
            foreach (ProjectLang lang in project.Langs)
            {
                if (!File.Exists(lang.Path) && !Directory.Exists(lang.Path))
                    return AppText.F(TEXT_PREFIX + ".langMissing", LangLabel(project, lang));
                if (sourceFile && !File.Exists(lang.Path))
                    return AppText.F(TEXT_PREFIX + ".langNotFile", LangLabel(project, lang));
            }
            if (!sourceFile)
            {
                try
                {
                    _ = new Regex(project.MatchPattern);
                }
                catch (ArgumentException)
                {
                    return AppText.T(TEXT_PREFIX + ".patternInvalid");
                }
            }

            bool started = this.TryRunExclusive(() => this.RunRefresh(project));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// File di una Lang fra cui scegliere l'abbinamento a mano
        /// </summary>
        /// <param name="langId">Lang</param>
        /// <returns>Percorsi per nome, vuoto se la Lang non c'è o non si legge</returns>
        public List<string> LangFiles(string langId)
        {
            lock (this.StateLock)
            {
                ProjectLang lang = this._project?.Langs.Find(item => item.Id == langId);
                if (lang == null)
                    return new List<string>();
                if (!this._langFiles.TryGetValue(langId, out List<string> files))
                {
                    files = ProjectFileScan.ListLangFiles(lang, this._project.Recursive);
                    this._langFiles[langId] = files;
                }
                return new List<string>(files);
            }
        }

        /// <summary>
        /// Nome della Lang con il suo numero e la lingua letta, per esempio «Lang 1 · ita»
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lang">Lang</param>
        /// <returns>Nome della Lang</returns>
        public static string LangLabel(Project project, ProjectLang lang)
        {
            string name = AppText.F(TEXT_PREFIX + ".lang", project.Langs.IndexOf(lang) + 1);
            return string.IsNullOrEmpty(lang.Language) ? name : name + " · " + lang.Language;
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
        /// Sostituisce il Project aperto e dimentica quanto letto per il precedente; da chiamare sotto StateLock
        /// </summary>
        /// <param name="project">Project da aprire, null per l'elenco</param>
        private void ResetOpenState(Project project)
        {
            this._project = project;
            this._langFiles.Clear();
            this._reading = null;
            this._inventory = null;
            this.ProgressState.IdleStatus = project != null ? RunStateLabel(project.RunState) : "";
        }

        /// <summary>
        /// Inventario degli episodi inclusi dall'ultima lettura delle tracce e tabella del risultato allineata a lui; da chiamare sotto
        /// StateLock
        /// </summary>
        private void RebuildInventory()
        {
            this._inventory = this._reading != null ? ProjectInventory.Build(this._project, this._reading) : null;
            this._project.SyncRows(this._inventory);
        }

        /// <summary>
        /// Corpo di «Aggiorna», nel thread dell'operazione
        /// </summary>
        /// <param name="project">Project aperto alla partenza</param>
        private void RunRefresh(Project project)
        {
            this.SetBusy(true, AppText.T(TEXT_PREFIX + ".refreshing"));
            bool complete = false;
            string message;
            try
            {
                ProjectFileScan scan = ProjectFileScan.Read(project, this.OperationCancellationToken);
                List<string> files;
                lock (this.StateLock)
                {
                    scan.MergeInto(project);
                    this._langFiles.Clear();
                    foreach (KeyValuePair<string, List<string>> langFiles in scan.LangFiles)
                        this._langFiles[langFiles.Key] = langFiles.Value;
                    files = ProjectTrackReading.FilesOf(project.Elements);
                    this._store.Save(project);
                }
                this.NotifyRecordsChanged();

                Progress<RemuxPreviewProgress> progress = new Progress<RemuxPreviewProgress>(value => this.ReportProgress(value.CompletedFiles, value.TotalFiles, ""));
                ProjectTrackReading reading = ProjectTrackReading.Read(files, AppSettingsService.Instance.Settings.Tools.MkvMergePath, progress, this.OperationCancellationToken);
                foreach (RemuxPreviewError error in reading.Errors)
                    this.AppendLog(Path.GetFileName(error.FilePath) + ": " + error.Message);

                int matched;
                lock (this.StateLock)
                {
                    this._reading = reading;
                    this.RebuildInventory();
                    foreach (ProjectLang lang in project.Langs)
                    {
                        string language = this._inventory.LanguageOf(lang.Id);
                        if (language.Length > 0)
                            lang.Language = language;
                    }
                    this._store.Save(project);
                    // Un episodio è abbinato quando ha il file in ogni Lang
                    matched = project.Elements.Count(element => project.Langs.TrueForAll(lang => element.MatchOf(lang.Id)?.LangPath.Length > 0));
                }

                message = AppText.F(TEXT_PREFIX + ".refreshDone", project.Elements.Count, matched, project.Elements.Count - matched);
                this.AppendLog(message);
                complete = reading.Errors.Count == 0;
                if (!complete)
                    message = AppText.Count(TEXT_PREFIX + ".tracksFailed", reading.Errors.Count);
            }
            catch (Exception ex)
            {
                message = this.IsOperationStopped(ex) ? AppText.T(TEXT_PREFIX + ".refreshStopped") : AppText.F(TEXT_PREFIX + ".refreshFailed", ex.Message);
                this.AppendLog(message);
            }
            finally
            {
                this.SetBusy(false, "");
                this.NotifyRecordsChanged();
            }

            this.OnRefreshCompleted?.Invoke(complete, message);
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Inventario delle tracce degli episodi inclusi dall'ultimo «Aggiorna», null prima del primo «Aggiorna» del Project aperto
        /// </summary>
        public ProjectInventory Inventory
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._inventory;
                }
            }
        }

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
