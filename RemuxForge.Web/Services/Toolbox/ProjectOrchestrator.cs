using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Media;
using RemuxForge.Core.MediaCatalog;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using RemuxForge.Core.Toolbox.Projects;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Orchestratore della card Project: elenco dei Project salvati, Project aperto e suo salvataggio, lettura di file e tracce della
    /// Definizione, giro e ospite dell'editor EditMap sui suoi record. Ogni modifica del Project aperto si salva subito
    /// </summary>
    public sealed class ProjectOrchestrator : ToolboxOrchestratorBase, IEditMapEditorHost, IMediaSourceResolver
    {
        #region Costanti

        /// <summary>
        /// Prefisso delle chiavi di testo della card
        /// </summary>
        private const string TEXT_PREFIX = "web.toolbox.project";

        /// <summary>
        /// Chiave del Project nel percorso delle rotte media dell'editor EditMap
        /// </summary>
        private const string EDITOR_HOST_KEY = "project";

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
        /// Scaricamento della copertina del catalogo per la rifinitura
        /// </summary>
        private readonly MediaCatalogImageDownloader _downloader;

        /// <summary>
        /// Log del server, per lo stack degli errori imprevisti del giro
        /// </summary>
        private readonly ILogger<ProjectOrchestrator> _logger;

        /// <summary>
        /// Lavori di traduzione del giro nella card Traduzione
        /// </summary>
        private readonly ProjectTranslator _translator;

        /// <summary>
        /// Project aperto, null con l'elenco
        /// </summary>
        private Project _project;

        /// <summary>
        /// File di ogni Lang fra cui scegliere l'abbinamento a mano, letti alla prima richiesta dopo
        /// una modifica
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

        /// <summary>
        /// Giro del Project aperto, con i record di sincronizzazione; null con l'elenco
        /// </summary>
        private ProjectRun _run;

        /// <summary>
        /// Sessioni aperte dall'editor EditMap sui record del Project
        /// </summary>
        private readonly Dictionary<Guid, EditorMediaSession> _editorSessions;

        #endregion

        #region Eventi

        /// <summary>
        /// Fermata o fine del giro da mostrare all'utente: stato, titolo e dettaglio
        /// </summary>
        public event Action<ProjectRunNotice> RunNotice;

        /// <summary>
        /// Giro interrotto da un errore imprevisto, non dallo stop, in un'operazione sull'intero giro: nome del Project e messaggio dell'errore
        /// </summary>
        public event Action<string, string> RunFailed;

        /// <summary>
        /// Richiesta di aprire l'editor EditMap su un episodio del Project
        /// </summary>
        public event Action<EditMapEditorRequest> EditMapRequested;

        /// <summary>
        /// Richiesta di aprire la card Traduzione sul lavoro di una riga «traduci», sul file di un episodio
        /// </summary>
        public event Action<ProjectTranslationRequest> TranslationRequested;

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
        /// <param name="downloader">Scaricamento della copertina del catalogo</param>
        /// <param name="logger">Log del server</param>
        public ProjectOrchestrator(ProjectStore store, SubtitleTranslationOrchestrator translation, MediaCatalogImageDownloader downloader,
            ILogger<ProjectOrchestrator> logger) : base(TEXT_PREFIX)
        {
            this._store = store;
            this._translation = translation;
            this._downloader = downloader;
            this._logger = logger;
            this._translator = new ProjectTranslator(translation, this.AppendLog);
            this._project = null;
            this._langFiles = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            this._reading = null;
            this._inventory = null;
            this._run = null;
            this._editorSessions = new Dictionary<Guid, EditorMediaSession>();
            this._translation.OnRecordsChanged += this.HandleTranslationChanged;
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
            Project closed;
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return;
                closed = this._project;
                this.ResetOpenState(this._store.Create());
            }
            this.ReleaseTranslationCard(closed);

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

            Project closed;
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return AppText.T(TEXT_PREFIX + ".busy");
                closed = this._project;
                this.ResetOpenState(project);
            }
            this.ReleaseTranslationCard(closed);

            this.AppendLog(AppText.F(TEXT_PREFIX + ".opened", DisplayName(project)));
            this.NotifyRecordsChanged();
            // Un giro avviato riprende alla riapertura: le sincronizzazioni perse con la chiusura si rifanno
            if (project.RunState != ProjectRunState.NotStarted)
            {
                // Solo la ripresa di un giro che era in corso è un'operazione sull'intero giro
                bool running = project.RunState == ProjectRunState.Working;
                this.TryRunExclusive(() => this.RunExclusiveStep(project, running, (projectRun, cancellation) => projectRun.Resume(cancellation)));
            }
            return "";
        }

        /// <summary>
        /// Chiude il Project aperto e torna all'elenco
        /// </summary>
        public void CloseProject()
        {
            Project closed;
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return;
                closed = this._project;
                this.ResetOpenState(null);
            }
            this.ReleaseTranslationCard(closed);

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Cancella un Project con tutto il suo stato su disco, compresi i suoi lavori di traduzione
        /// </summary>
        /// <param name="project">Project dell'elenco</param>
        /// <returns>True se cancellato</returns>
        public bool DeleteProject(Project project)
        {
            if (this.IsBusy || !this._translator.DeleteUnusedTasks(project.Id, new HashSet<string>()))
                return false;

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
        /// un'operazione in corso non cambia nulla. Il lavoro di traduzione di una riga «traduci» tolta si elimina
        /// </summary>
        /// <param name="change">Modifica del Project aperto</param>
        public void Update(Action<Project> change)
        {
            Project project;
            HashSet<string> used;
            bool released;
            lock (this.StateLock)
            {
                project = this._project;
                if (project == null || this.BusyState)
                    return;
                HashSet<string> before = project.TranslationTaskIds();
                change(project);
                // Percorsi e ricorsione cambiano i file fra cui scegliere a mano: si rileggono alla prossima richiesta
                this._langFiles.Clear();
                // Episodi inclusi e abbinamenti cambiano l'inventario
                this.RebuildInventory();
                this._store.Save(project);
                used = project.TranslationTaskIds();
                released = !before.IsSubsetOf(used);
            }

            if (released)
                this._translator.DeleteUnusedTasks(project.Id, used);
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
        /// Cambia il file o la cartella di una Lang e ne riconosce il tipo dai file: di video o di tracce sfuse. Un percorso vuoto, senza
        /// file o con entrambi lascia il tipo com'è
        /// </summary>
        /// <param name="langId">Lang</param>
        /// <param name="path">File o cartella</param>
        public void SetLangPath(string langId, string path)
        {
            string trimmed = (path ?? "").Trim();
            bool recursive;
            lock (this.StateLock)
                recursive = this._project?.Recursive ?? false;
            ProjectLangContent content = ProjectLang.ReadContent(trimmed, recursive);
            this.Update(project =>
            {
                ProjectLang lang = project.Langs.Find(item => item.Id == langId);
                if (lang == null)
                    return;
                lang.Path = trimmed;
                if (content is ProjectLangContent.Video or ProjectLangContent.Tracks)
                    lang.Tracks = content == ProjectLangContent.Tracks;
            });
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
                label = project.InputLabel(langId);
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
        /// Abbina a mano un file di una Lang a un episodio; «Aggiorna» conserva la scelta finché il file esiste. Un episodio che con
        /// quella Lang di video era senza abbinamento entra nel Project; uno escluso dalla Lang di tracce sfuse vi rientra
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <param name="langPath">File scelto</param>
        public void SetManualMatch(string elementId, string langId, string langPath)
        {
            string label = "";
            this.Update(project =>
            {
                ProjectElement element = project.Elements.Find(item => item.Id == elementId);
                ProjectLang lang = project.Langs.Find(item => item.Id == langId);
                if (element == null || string.IsNullOrEmpty(langPath) || lang == null)
                    return;
                ProjectLangMatch match = element.MatchOf(langId);
                if (match == null)
                {
                    match = new ProjectLangMatch { LangId = langId };
                    element.Matches.Add(match);
                }
                if (!lang.Tracks && match.LangPath.Length == 0)
                    element.Included = true;
                match.LangPath = langPath;
                match.Manual = true;
                match.Excluded = false;
                label = project.EpisodeLabel(element);
                if (label.Length == 0)
                    label = Path.GetFileName(element.SourcePath);
            });

            if (label.Length > 0)
                this.AppendLog(AppText.F(TEXT_PREFIX + ".manualMatch", label, Path.GetFileName(langPath)));
        }

        /// <summary>
        /// Esclude un episodio da una Lang di tracce sfuse: prosegue con Source e Lang, senza quelle tracce, finché non gli si
        /// abbina a mano un file
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang di tracce sfuse</param>
        public void ExcludeFromTracksLang(string elementId, string langId)
        {
            string label = "";
            string input = "";
            this.Update(project =>
            {
                ProjectElement element = project.Elements.Find(item => item.Id == elementId);
                if (element == null || !project.IsTracksLang(langId))
                    return;
                element.Matches.RemoveAll(match => match.LangId == langId);
                element.Matches.Add(new ProjectLangMatch { LangId = langId, Excluded = true });
                label = project.EpisodeLabel(element);
                if (label.Length == 0)
                    label = Path.GetFileName(element.SourcePath);
                input = project.InputLabel(langId);
            });

            if (label.Length > 0)
                this.AppendLog(AppText.F(TEXT_PREFIX + ".excludedFromInput", label, input));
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
        /// gli episodi, da cui vengono l'inventario e la lingua di ogni Lang; la tabella del risultato perde le righe dei gruppi che non
        /// sono più in nessun episodio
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
            // Il tipo di ogni Lang si riconosce di nuovo dai file: la cartella può essere cambiata
            Dictionary<string, bool> tracks = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (ProjectLang lang in project.Langs)
            {
                if (!File.Exists(lang.Path) && !Directory.Exists(lang.Path))
                    return AppText.F(TEXT_PREFIX + ".langMissing", project.LangLabel(lang));
                if (sourceFile && !File.Exists(lang.Path))
                    return AppText.F(TEXT_PREFIX + ".langNotFile", project.LangLabel(lang));
                ProjectLangContent content = ProjectLang.ReadContent(lang.Path, project.Recursive);
                if (content == ProjectLangContent.Mixed)
                    return AppText.F(TEXT_PREFIX + ".langMixed", project.LangLabel(lang));
                if (content != ProjectLangContent.Empty && lang.Tracks != (content == ProjectLangContent.Tracks))
                    tracks[lang.Id] = content == ProjectLangContent.Tracks;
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

            if (tracks.Count > 0)
                this.Update(item => item.Langs.Where(lang => tracks.ContainsKey(lang.Id)).ToList().ForEach(lang => lang.Tracks = tracks[lang.Id]));
            bool started = this.TryRunExclusive(() => this.RunRefresh(project));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// File di una Lang fra cui scegliere l'abbinamento a mano
        /// </summary>
        /// <param name="inputId">Lang</param>
        /// <returns>Percorsi per nome, vuoto se l'input non c'è o non si legge</returns>
        public List<string> LangFiles(string inputId)
        {
            lock (this.StateLock)
            {
                ProjectLang lang = this._project?.Langs.Find(item => item.Id == inputId);
                if (lang == null)
                    return new List<string>();
                if (!this._langFiles.TryGetValue(inputId, out List<string> files))
                {
                    files = ProjectFileScan.ListFiles(lang.Path, this._project.Recursive, lang.Tracks ? ProjectLang.TrackExtensions : MediaContainerFormats.Extensions);
                    this._langFiles[inputId] = files;
                }
                return new List<string>(files);
            }
        }

        /// <summary>
        /// «Avvia»: sincronizza tutti gli episodi inclusi, poi si ferma prima dei pezzi o, con AUTO remux, scrive i pezzi, assembla e
        /// rifinisce
        /// </summary>
        /// <returns>Motivo per cui il giro non parte, vuoto se è partito</returns>
        public string StartRun()
        {
            Project project;
            string error;
            lock (this.StateLock)
            {
                project = this._project;
                error = project == null ? AppText.T(TEXT_PREFIX + ".noProject") : ProjectRun.StartError(project, this._inventory);
            }
            if (error.Length > 0)
                return error;
            bool started = this.TryRunExclusive(() => this.RunExclusiveStep(project, true, (projectRun, cancellation) => projectRun.Start(cancellation)));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// «Prosegui»: finisce le sincronizzazioni rimaste, oppure traduce e scrive i pezzi degli episodi sincronizzati; non riparte con
        /// una Definizione che non permetterebbe «Avvia» o con il glossario da approvare
        /// </summary>
        /// <returns>Motivo per cui il giro non riparte, vuoto se è ripartito</returns>
        public string Proceed()
        {
            Project project;
            string error;
            lock (this.StateLock)
            {
                project = this._project;
                error = project == null ? AppText.T(TEXT_PREFIX + ".noProject") : ProjectRun.StartError(project, this._inventory);
            }
            if (error.Length > 0)
                return error;
            if (this.CurrentRun.GlossaryPending)
                return AppText.T(TEXT_PREFIX + ".glossaryFirst");
            bool started = this.TryRunExclusive(() => this.RunExclusiveStep(project, true, (projectRun, cancellation) => projectRun.Proceed(cancellation)));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// «Ripeti» su un episodio
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <returns>Motivo per cui non parte, vuoto se è partito</returns>
        public string Retry(string elementId)
        {
            Project project = this.CurrentProject;
            if (project == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            bool started = this.TryRunExclusive(() => this.RunExclusiveStep(project, false, (projectRun, cancellation) => projectRun.Retry(elementId, cancellation)));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// «Riprova» di una rifinitura ferma su un episodio
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="step">Rifinitura ferma</param>
        /// <returns>Motivo per cui non parte, vuoto se è partita</returns>
        public string RetryFinishing(string elementId, ProjectStepKind step)
        {
            Project project = this.CurrentProject;
            if (project == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            bool started = this.TryRunExclusive(() => this.RunExclusiveStep(project, false, (projectRun, cancellation) => projectRun.RetryFinishing(elementId, step, cancellation)));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// «Riprova estrazione» del sottotitolo di una riga «traduci» su un episodio
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="rowId">Riga «traduci»</param>
        /// <returns>Motivo per cui non parte, vuoto se è partita</returns>
        public string RetryExtraction(string elementId, string rowId)
        {
            Project project = this.CurrentProject;
            if (project == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            bool started = this.TryRunExclusive(() => this.RunExclusiveStep(project, false, (projectRun, cancellation) => projectRun.RetryExtraction(elementId, rowId, cancellation)));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// «Prosegui senza» il tradotto di una riga «traduci» su un episodio
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="rowId">Riga «traduci»</param>
        /// <returns>Motivo per cui non parte, vuoto se è partito</returns>
        public string ProceedWithoutSubtitle(string elementId, string rowId)
        {
            Project project = this.CurrentProject;
            if (project == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            bool started = this.TryRunExclusive(() => this.RunExclusiveStep(project, false, (projectRun, cancellation) => projectRun.ProceedWithoutSubtitle(elementId, rowId, cancellation)));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// Apre la card Traduzione sul lavoro di una riga «traduci», sul file di un episodio
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="rowId">Riga «traduci»</param>
        public void OpenTranslation(string elementId, string rowId)
        {
            string taskId;
            string path;
            lock (this.StateLock)
            {
                ProjectResultRow row = this._project?.Rows.Find(item => item.Id == rowId);
                ProjectElement element = this._project?.Elements.Find(item => item.Id == elementId);
                taskId = row?.Translation?.TaskId ?? "";
                path = element?.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Extracted && piece.RowId == rowId)?.Path ?? "";
            }
            if (taskId.Length == 0 || this.IsBusy)
                return;
            this.TranslationRequested?.Invoke(new ProjectTranslationRequest(taskId, path.Length > 0 ? this._translator.FileIdOf(taskId, path) : ""));
        }

        /// <summary>
        /// Ferma il giro e la traduzione che la card Traduzione fa per il Project
        /// </summary>
        public override void Stop()
        {
            base.Stop();
            if (this._translation.IsBusy && this.OwnsTranslation)
                this._translation.Stop();
        }

        /// <summary>
        /// Esclude un episodio dal giro, conservando lo stato dei suoi passi
        /// </summary>
        /// <param name="elementId">Episodio</param>
        public void ExcludeElement(string elementId)
        {
            if (!this.IsBusy)
                this.CurrentRun?.Exclude(elementId);
        }

        /// <summary>
        /// Riporta nel giro un episodio escluso dal punto in cui era
        /// </summary>
        /// <param name="elementId">Episodio</param>
        public void IncludeElement(string elementId)
        {
            if (!this.IsBusy)
                this.CurrentRun?.Include(elementId);
        }

        /// <summary>
        /// Accende o spegne AUTO remux, anche a giro avviato: vale dalla fermata successiva
        /// </summary>
        /// <param name="value">True per scrivere i pezzi senza fermarsi quando nessuna sincronizzazione è ferma</param>
        public void SetAutoRemux(bool value)
        {
            lock (this.StateLock)
            {
                if (this._project == null)
                    return;
                this._project.AutoRemux = value;
                this._store.Save(this._project);
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Accende o spegne AUTO traduzione, anche a giro avviato: vale dalla fermata successiva
        /// </summary>
        /// <param name="value">True per approvare glossario e revisione senza fermarsi</param>
        public void SetAutoTranslation(bool value)
        {
            lock (this.StateLock)
            {
                if (this._project == null)
                    return;
                this._project.AutoTranslation = value;
                this._store.Save(this._project);
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Corregge i ritardi manuali di un episodio in una Lang; i pezzi già scritti si riscrivono
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <param name="audioDelayMs">Ritardo manuale dell'audio</param>
        /// <param name="subDelayMs">Ritardo manuale dei sottotitoli</param>
        /// <returns>Motivo per cui la correzione non vale, vuoto se applicata</returns>
        public string UpdateDelay(string elementId, string langId, int audioDelayMs, int subDelayMs)
        {
            Project project = this.CurrentProject;
            ProjectRun projectRun = this.CurrentRun;
            if (project == null || projectRun == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            if (this.IsBusy)
                return AppText.T(TEXT_PREFIX + ".busy");
            if (projectRun.UpdateDelay(elementId, langId, audioDelayMs, subDelayMs))
                this.TryRunExclusive(() => this.RunExclusiveStep(project, false, (current, cancellation) => current.RedoPieces(elementId, langId, cancellation)));
            return "";
        }

        /// <summary>
        /// Apre l'editor EditMap sulla sincronizzazione di un episodio con una Lang
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        public void OpenEditMap(string elementId, string langId)
        {
            ProjectRun projectRun = this.CurrentRun;
            int index = projectRun != null ? projectRun.IndexOf(elementId, langId) : -1;
            FileProcessingRecord record = projectRun?.RecordAt(index);
            Options options = projectRun?.OptionsOf(langId);
            if (record == null || options == null || this.IsBusy)
                return;
            // «Applica» salva la mappa nel Project e riscrive i pezzi già scritti
            this.EditMapRequested?.Invoke(new EditMapEditorRequest(this, index, record, options, request =>
            {
                Project project = this.CurrentProject;
                ProjectRun current = this.CurrentRun;
                if (project == null || current != projectRun)
                    return AppText.T("web.editMap.recordChanged");
                if (this.IsBusy)
                    return AppText.T("web.editMap.busyPendingNotEditable");
                string error = projectRun.UpdateEditMap(elementId, langId, request.Map, request.SourceDurationMs, request.LanguageDurationMs, request.SourceTailToleranceMs,
                    out bool redo);
                if (error.Length == 0 && redo)
                    this.TryRunExclusive(() => this.RunExclusiveStep(project, false, (running, cancellation) => running.RedoPieces(elementId, langId, cancellation)));
                return error;
            }));
        }

        /// <summary>
        /// Record della sincronizzazione di un episodio con una Lang
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <returns>Record, null se la Lang non è stata sincronizzata da quando il Project è aperto</returns>
        public FileProcessingRecord RecordOf(string elementId, string langId)
        {
            return this.CurrentRun?.RecordOf(elementId, langId);
        }

        /// <summary>
        /// Cartella con i pezzi di un Project
        /// </summary>
        /// <param name="project">Project</param>
        /// <returns>Percorso completo</returns>
        public string WorkRoot(Project project)
        {
            return ProjectRun.WorkRoot(this._store.GetFolder(project.Id));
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
            return state == ProjectRunState.NotStarted ? "" : AppText.T(RunStateKey(state));
        }

        /// <summary>
        /// Chiave del nome dello stato del giro, tradotta da chi la mostra nella lingua corrente
        /// </summary>
        /// <param name="state">Stato del giro</param>
        /// <returns>Chiave, vuota per un giro non avviato</returns>
        public static string RunStateKey(ProjectRunState state)
        {
            return state == ProjectRunState.NotStarted ? "" : TEXT_PREFIX + ".run." + state;
        }

        /// <summary>
        /// Record di un indice dell'editor EditMap
        /// </summary>
        /// <param name="index">Indice stabile finché il Project resta aperto</param>
        /// <returns>Record, null se l'indice non esiste</returns>
        public FileProcessingRecord GetRecord(int index)
        {
            return this.CurrentRun?.RecordAt(index);
        }

        /// <summary>
        /// Firma dell'anteprima dell'editor EditMap su un record, con le opzioni con cui la sua Lang è stata sincronizzata
        /// </summary>
        /// <param name="record">Record dell'editor</param>
        /// <returns>Firma di valore</returns>
        public string GetEditorPreviewSignature(FileProcessingRecord record)
        {
            // Le opzioni sono quelle della Lang del record
            ProjectRun projectRun = this.CurrentRun;
            string langId = "";
            for (int index = 0; projectRun != null && projectRun.KeyAt(index, out _, out string key); index++)
            {
                if (object.ReferenceEquals(projectRun.RecordAt(index), record))
                    langId = key;
            }
            return MergeOrchestrator.GetEditMapPreviewSignature(record, projectRun?.OptionsOf(langId));
        }

        /// <summary>
        /// Apre la sessione dei Matroska letti dall'editor EditMap di un record
        /// </summary>
        /// <param name="recordIndex">Indice del record</param>
        /// <param name="cancellation">Annullamento dell'apertura</param>
        /// <param name="sessionId">Identificativo della sessione aperta, Guid.Empty senza sessione</param>
        /// <returns>Con errore il messaggio, altrimenti stringa vuota</returns>
        public string OpenEditorMedia(int recordIndex, CancellationToken cancellation, out Guid sessionId)
        {
            FileProcessingRecord record = this.GetRecord(recordIndex);
            sessionId = Guid.Empty;
            if (record == null)
                return "";
            EditorMediaSession session = new EditorMediaSession(NormalizedMediaStore.Instance.AcquirePair(record.SourceFilePath, record.LangFilePath, false), "source", "language");
            Guid opened = Guid.NewGuid();
            lock (this._editorSessions)
                this._editorSessions[opened] = session;
            string error = session.Open(cancellation);
            if (error.Length > 0 || cancellation.IsCancellationRequested)
            {
                this.CloseEditorMedia(opened);
                return error;
            }
            sessionId = opened;
            return "";
        }

        /// <summary>
        /// Chiude una sessione dell'editor EditMap
        /// </summary>
        /// <param name="sessionId">Identificativo della sessione</param>
        public void CloseEditorMedia(Guid sessionId)
        {
            EditorMediaSession session;
            lock (this._editorSessions)
            {
                if (!this._editorSessions.Remove(sessionId, out session))
                    return;
            }
            session.Dispose();
        }

        /// <summary>
        /// Risolutore per una richiesta di anteprima o audio vincolata a una sessione dell'editor EditMap
        /// </summary>
        /// <param name="sessionId">Identificativo della sessione</param>
        /// <param name="recordIndex">Indice del record della richiesta</param>
        /// <returns>Risolutore della sessione; l'orchestratore, che legge i Matroska originali, se la sessione è chiusa o su altri file;
        /// null se il record non esiste</returns>
        public IMediaSourceResolver ResolveEditorMedia(Guid sessionId, int recordIndex)
        {
            FileProcessingRecord record = this.GetRecord(recordIndex);
            EditorMediaSession session;
            if (record == null)
                return null;
            lock (this._editorSessions)
                this._editorSessions.TryGetValue(sessionId, out session);
            if (session == null || session.GetOriginalPath("source") != record.SourceFilePath || session.GetOriginalPath("language") != record.LangFilePath)
                return this;
            return new EditorMediaSessionResolver(session, (index, side) => PipelineTrackSelectionResolver.ResolveDisplayAudio(record, string.Equals(side, "source", StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Indica se lo scope espone il lato richiesto: il Source o la Lang di un record
        /// </summary>
        /// <param name="side">Nome del lato</param>
        /// <returns>True per source e language</returns>
        public bool SupportsSide(string side)
        {
            return string.Equals(side, "source", StringComparison.OrdinalIgnoreCase) || string.Equals(side, "language", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Risolve il file Source o Lang di un record
        /// </summary>
        /// <param name="recordIndex">Indice del record</param>
        /// <param name="side">Nome del lato</param>
        /// <returns>Sorgente multimediale, null se il record non esiste</returns>
        public MediaSource ResolveMediaSource(int recordIndex, string side)
        {
            FileProcessingRecord record = this.GetRecord(recordIndex);
            if (record == null || !this.SupportsSide(side))
                return null;
            bool source = string.Equals(side, "source", StringComparison.OrdinalIgnoreCase);
            return new MediaSource(EditorMediaSession.RequireMatroska(source ? record.SourceFilePath : record.LangFilePath), PipelineTrackSelectionResolver.ResolveDisplayAudio(record, source));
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
            this.Section = "";
            this._langFiles.Clear();
            this._reading = null;
            this._inventory = null;
            this._run = null;
            if (project != null)
            {
                // Ogni cambio del giro si salva e aggiorna la vista
                this._run = new ProjectRun(project, this._store.GetFolder(project.Id), this.StateLock, this.AppendLog, () =>
                {
                    lock (this.StateLock)
                    {
                        if (this._project != project)
                            return;
                        this.ProgressState.IdleStatusKey = RunStateKey(project.RunState);
                        this._store.Save(project);
                    }
                    this.NotifyRecordsChanged();
                }, ex => this._logger.LogError(ex, "Project step failed"), this._translator, this._downloader);
                this._run.Notice += notice => this.RunNotice?.Invoke(notice);
            }
            lock (this._editorSessions)
            {
                foreach (EditorMediaSession session in this._editorSessions.Values)
                    session.Dispose();
                this._editorSessions.Clear();
            }
            this.ProgressState.IdleStatusKey = project != null ? RunStateKey(project.RunState) : "";
        }

        /// <summary>
        /// Inventario degli episodi inclusi dall'ultima lettura delle tracce, tabella del risultato e lingua delle Lang allineate a lui; a
        /// giro avviato i passi a valle di ciò che è cambiato diventano da rifare. Da chiamare sotto StateLock
        /// </summary>
        private void RebuildInventory()
        {
            this._inventory = this._reading != null ? ProjectInventory.Build(this._project, this._reading) : null;
            this._project.SyncRows(this._inventory);
            foreach (ProjectLang lang in this._inventory != null ? this._project.Langs : new List<ProjectLang>())
            {
                string language = this._inventory.LanguageOf(lang.Id, this._project.Rows);
                if (language.Length > 0)
                    lang.Language = language;
            }
            this._run.Inventory = this._inventory;
            if (this._run.ApplyDefinition())
                this.ProgressState.IdleStatusKey = RunStateKey(this._project.RunState);
        }

        /// <summary>
        /// Legge le tracce dei file degli episodi con l'avanzamento file per file; i file che non si leggono vanno nel log. Finita la
        /// lettura l'avanzamento torna quello dell'operazione, senza conteggio
        /// </summary>
        /// <param name="files">File da leggere</param>
        /// <returns>Tracce lette</returns>
        private ProjectTrackReading ReadTracks(List<string> files)
        {
            // Il file in lettura è quello dopo i letti: l'ultimo avviso, a lettura finita, non conta un file in più
            SynchronousProgress<RemuxPreviewProgress> progress = new SynchronousProgress<RemuxPreviewProgress>(value =>
            {
                if (value.CompletedFiles < value.TotalFiles)
                    this.ReportProgress(value.CompletedFiles, value.TotalFiles, "");
            });
            ProjectTrackReading reading = ProjectTrackReading.Read(files, AppSettingsService.Instance.Settings.Tools.MkvMergePath, progress, this.OperationCancellationToken);
            foreach (RemuxPreviewError error in reading.Errors)
                this.AppendLog(Path.GetFileName(error.FilePath) + ": " + error.Message);
            lock (this.StateLock)
            {
                this.ProgressState.Total = 0;
                this.ProgressState.CurrentIndex = 0;
                this.ProgressState.GlobalPercent = 0;
                this.ProgressState.GlobalIndeterminate = true;
            }
            this.NotifyProgressChanged();
            return reading;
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

                ProjectTrackReading reading = this.ReadTracks(files);

                int matched;
                HashSet<string> used;
                bool released;
                lock (this.StateLock)
                {
                    this._reading = reading;
                    HashSet<string> before = project.TranslationTaskIds();
                    project.RemoveVanishedRows(reading);
                    this.RebuildInventory();
                    this._store.Save(project);
                    used = project.TranslationTaskIds();
                    released = !before.IsSubsetOf(used);
                    matched = project.Elements.Count(project.IsMatched);
                }
                // Il lavoro di traduzione di una riga tolta con il suo gruppo si elimina
                if (released)
                    this._translator.DeleteUnusedTasks(project.Id, used);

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

        /// <summary>
        /// Corpo di un'operazione del giro, nel thread dell'operazione: rilegge le tracce se il Project è stato appena aperto, poi lascia
        /// lavorare il giro
        /// </summary>
        /// <param name="project">Project aperto alla partenza</param>
        /// <param name="wholeRun">True per un'operazione sull'intero giro, che notifica l'errore imprevisto; false per un comando sul singolo
        /// episodio</param>
        /// <param name="body">Lavoro del giro</param>
        private void RunExclusiveStep(Project project, bool wholeRun, Action<ProjectRun, CancellationToken> body)
        {
            this.SetBusy(true, AppText.T(TEXT_PREFIX + ".running"));
            try
            {
                ProjectRun projectRun;
                List<string> files = null;
                lock (this.StateLock)
                {
                    if (this._project != project)
                        return;
                    projectRun = this._run;
                    if (this._reading == null)
                        files = ProjectTrackReading.FilesOf(project.Elements);
                }
                // Dopo la riapertura le tracce non sono lette: il giro le legge come «Aggiorna», senza toccare gli abbinamenti
                if (files != null)
                {
                    ProjectTrackReading reading = this.ReadTracks(files);
                    lock (this.StateLock)
                    {
                        this._reading = reading;
                        this.RebuildInventory();
                        this._store.Save(project);
                    }
                    this.NotifyRecordsChanged();
                }
                body(projectRun, this.OperationCancellationToken);
            }
            catch (Exception ex)
            {
                bool stopped = this.IsOperationStopped(ex);
                if (!stopped)
                    this._logger.LogError(ex, "Project run failed");
                this.AppendLog(stopped ? AppText.T("toolbox.project.runStopped") : AppText.F(TEXT_PREFIX + ".runFailed", ex.Message));
                lock (this.StateLock)
                {
                    if (this._project == project)
                    {
                        project.RunState = ProjectRunState.Stopped;
                        this._store.Save(project);
                    }
                }
                if (!stopped && wholeRun)
                    this.RunFailed?.Invoke(project.Name, ex.Message);
            }
            finally
            {
                lock (this.StateLock)
                {
                    if (this._project == project)
                        this.ProgressState.IdleStatusKey = RunStateKey(project.RunState);
                }
                this.SetBusy(false, "");
                this.NotifyRecordsChanged();
            }
        }

        /// <summary>
        /// Chiude nella card Traduzione il lavoro del Project chiuso: senza il Project quel lavoro non ha più chi lo segue
        /// </summary>
        /// <param name="closed">Project chiuso, null se nessuno</param>
        private void ReleaseTranslationCard(Project closed)
        {
            if (closed != null && this._translation.CurrentTask?.Owner?.Id == closed.Id)
                this._translation.CloseTask();
        }

        /// <summary>
        /// Riporta nel Project lo stato del suo lavoro di traduzione aperto nella card Traduzione, anche quando l'utente lavora nella card:
        /// glossario, revisione, file ricominciati o tolti, pause
        /// </summary>
        private void HandleTranslationChanged()
        {
            TranslationTask task = this._translation.CurrentTask;
            ProjectRun projectRun = this.CurrentRun;
            if (task != null && projectRun != null && this.OwnsTranslation)
                projectRun.RefreshTranslation(task.Id);
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Section shown by the page of the open project, empty for the first one; it outlives the page, which the EditMap editor replaces
        /// </summary>
        public string Section { get; set; } = "";

        /// <summary>
        /// True se la card Traduzione ha aperto un lavoro di traduzione del Project aperto
        /// </summary>
        public bool OwnsTranslation
        {
            get
            {
                string owner = this._translation.CurrentTask?.Owner?.Id;
                return owner != null && owner == this.CurrentProject?.Id;
            }
        }

        /// <summary>
        /// True se il lavoro di traduzione del Project aperto nella card Traduzione è in pausa o ha l'analisi fermata: «Prosegui» lo riprende
        /// </summary>
        public bool TranslationPaused
        {
            get
            {
                TranslationTask task = this._translation.CurrentTask;
                return this.OwnsTranslation && (this._translation.Job?.Status == TranslationJobStatus.Paused || task?.Analysis?.Status == TranslationAnalysisStatus.Stopped);
            }
        }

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
        /// Giro del Project aperto, null con l'elenco
        /// </summary>
        public ProjectRun CurrentRun
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._run;
                }
            }
        }

        /// <summary>
        /// Chiave del Project nel percorso delle rotte media dell'editor EditMap
        /// </summary>
        public string EditorHostKey
        {
            get
            {
                return EDITOR_HOST_KEY;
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
