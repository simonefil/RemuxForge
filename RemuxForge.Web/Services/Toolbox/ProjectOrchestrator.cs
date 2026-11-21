using RemuxForge.Core.Localization;
using RemuxForge.Core.Media;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using RemuxForge.Core.Toolbox.Projects;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Orchestratore della card Project: elenco dei Project salvati, Project aperto con i suoi file e abbinamenti, configurazione
    /// degli step salvata dalle card. Ogni modifica del Project aperto si salva subito
    /// </summary>
    public sealed class ProjectOrchestrator : ToolboxOrchestratorBase
    {
        #region Costanti

        /// <summary>
        /// Prefisso delle chiavi di testo della card
        /// </summary>
        private const string TEXT_PREFIX = "web.toolbox.project";

        #endregion

        #region Tipi

        /// <summary>
        /// Modo in cui parte il giro
        /// </summary>
        private enum GiroMode
        {
            /// <summary>Primo avvio</summary>
            Start,

            /// <summary>«Prosegui» dalla fermata</summary>
            Proceed,

            /// <summary>Riapertura di un Project con un giro</summary>
            Resume
        }

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Project salvati
        /// </summary>
        private readonly ProjectStore _store;

        /// <summary>
        /// Card Remux, di cui il Project riprende strumenti e opzioni correnti alla prima configurazione
        /// </summary>
        private readonly MergeOrchestrator _merge;

        /// <summary>
        /// Project aperto, null con l'elenco
        /// </summary>
        private Project _project;

        /// <summary>
        /// File Lang di ogni corsia, per la scelta a mano
        /// </summary>
        private readonly Dictionary<string, List<string>> _langFiles;

        /// <summary>
        /// Ultima lettura delle tracce di ogni corsia con la sua richiesta, riusata dal wizard finché coppie e cartelle non cambiano
        /// </summary>
        private readonly Dictionary<string, (RemuxPreviewRequest Request, RemuxPreviewSnapshot Snapshot)> _previews;

        /// <summary>
        /// Card Remux presa dal Project aperto: ne mostra il lavoro finché il Project resta aperto
        /// </summary>
        private bool _remuxTaken;

        /// <summary>
        /// Corsia di cui la card Remux mostra il lavoro
        /// </summary>
        private string _remuxLaneId;

        /// <summary>
        /// Episodi il cui lavoro a mano salvato non è ancora stato rimesso nella card Remux: il loro stato nella card non lo sostituisce
        /// </summary>
        private readonly HashSet<string> _unrestored;

        /// <summary>
        /// Episodi interrotti da uno stop: tornano al punto di prima e l'errore che lo stop lascia nella card non li sostituisce
        /// </summary>
        private readonly HashSet<string> _interrupted;

        /// <summary>
        /// Durate lette dall'editor per la mappa corretta di ogni episodio
        /// </summary>
        private readonly Dictionary<string, (double Source, double Language, double Tail)> _editMapDurations;

        #endregion

        #region Eventi

        /// <summary>
        /// Fermata o fine del giro da riassumere in un toast: titolo e testo
        /// </summary>
        public event Action<string, string> RunNotice;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="store">Project salvati</param>
        /// <param name="merge">Card Remux</param>
        public ProjectOrchestrator(ProjectStore store, MergeOrchestrator merge) : base(TEXT_PREFIX)
        {
            this._store = store;
            this._merge = merge;
            this._project = null;
            this._langFiles = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            this._previews = new Dictionary<string, (RemuxPreviewRequest Request, RemuxPreviewSnapshot Snapshot)>(StringComparer.Ordinal);
            this._remuxTaken = false;
            this._remuxLaneId = "";
            this._unrestored = new HashSet<string>(StringComparer.Ordinal);
            this._interrupted = new HashSet<string>(StringComparer.Ordinal);
            this._editMapDurations = new Dictionary<string, (double Source, double Language, double Tail)>(StringComparer.Ordinal);
            this._merge.OnRecordsChanged += this.HandleRemuxRecordsChanged;
            this._merge.OnProgressChanged += this.HandleRemuxProgressChanged;
            this._merge.EditMapApplied += this.HandleEditMapApplied;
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
        /// Crea un Project nuovo con una corsia Lang e lo apre; su disco nasce alla prima modifica
        /// </summary>
        public void NewProject()
        {
            bool release;
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return;
                release = this.ResetOpenState(this._store.Create());
            }

            this.ReleaseRemuxCard(release);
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

            bool release;
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return AppText.T(TEXT_PREFIX + ".busy");
                release = this.ResetOpenState(project);
                foreach (ProjectLane lane in project.Lanes)
                    this.ReadLangFiles(lane);
            }

            this.ReleaseRemuxCard(release);
            this.AppendLog(AppText.F(TEXT_PREFIX + ".opened", DisplayName(project)));
            // Un Project con un giro riprende la card Remux: le analisi non muxate si ricalcolano e il lavoro a mano torna al suo posto
            if (project.RunState != ProjectRunState.NotStarted)
                this.TryRunExclusive(() => this.RunGiro(project, GiroMode.Resume));
            this.NotifyRecordsChanged();
            return "";
        }

        /// <summary>
        /// Chiude il Project aperto e torna all'elenco
        /// </summary>
        public void CloseProject()
        {
            bool release;
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return;
                release = this.ResetOpenState(null);
            }

            this.ReleaseRemuxCard(release);
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Cancella un Project con tutto il suo stato su disco
        /// </summary>
        /// <param name="project">Project dell'elenco</param>
        /// <returns>True se cancellato</returns>
        public bool DeleteProject(Project project)
        {
            bool release = false;
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return false;
                if (this._project != null && this._project.Id == project.Id)
                    release = this.ResetOpenState(null);
                this._store.Delete(project.Id);
            }

            this.ReleaseRemuxCard(release);
            this.AppendLog(AppText.F(TEXT_PREFIX + ".deleted", DisplayName(project)));
            this.NotifyRecordsChanged();
            return true;
        }

        /// <summary>
        /// Cambia i campi del passo File; Source, ricorsione e pattern valgono dalla prossima rilettura dei file
        /// </summary>
        /// <param name="change">Modifica del Project aperto</param>
        public void UpdateSettings(Action<Project> change)
        {
            this.Change(project =>
            {
                change(project);
                foreach (ProjectLane lane in project.Lanes)
                    this.ReadLangFiles(lane);
            });
        }

        /// <summary>
        /// Cambia il file o la cartella Lang di una corsia: abbinamenti e lingua valgono dalla prossima rilettura dei file
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="path">File o cartella Lang</param>
        public void SetLanePath(string laneId, string path)
        {
            this.Change(project =>
            {
                ProjectLane lane = project.Lanes.Find(item => item.Id == laneId);
                if (lane == null || project.RunState != ProjectRunState.NotStarted)
                    return;
                lane.LangPath = (path ?? "").Trim();
                this.ReadLangFiles(lane);
            });
        }

        /// <summary>
        /// Spunta o toglie la spunta di un episodio
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="included">True se entra negli step</param>
        public void SetIncluded(string elementId, bool included)
        {
            this.Change(project =>
            {
                ProjectElement element = project.Elements.Find(item => item.Id == elementId);
                if (element != null && project.RunState == ProjectRunState.NotStarted)
                    element.Included = included;
            });
        }

        /// <summary>
        /// Spunta o toglie la spunta a tutti gli episodi
        /// </summary>
        /// <param name="included">True se entrano negli step</param>
        public void SetAllIncluded(bool included)
        {
            this.Change(project =>
            {
                if (project.RunState != ProjectRunState.NotStarted)
                    return;
                foreach (ProjectElement element in project.Elements)
                    element.Included = included;
            });
        }

        /// <summary>
        /// Abbina a mano un file Lang a un episodio; la rilettura dei file conserva la scelta finché il file esiste. Un episodio rimasto
        /// senza abbinamento entra negli step con la sua prima scelta
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="laneId">Corsia</param>
        /// <param name="langPath">File Lang scelto</param>
        public void SetManualMatch(string elementId, string laneId, string langPath)
        {
            string label = "";
            this.Change(project =>
            {
                ProjectElement element = project.Elements.Find(item => item.Id == elementId);
                if (element == null || string.IsNullOrEmpty(langPath) || project.RunState != ProjectRunState.NotStarted)
                    return;
                ProjectLaneMatch match = MatchOf(element, laneId);
                if (string.IsNullOrEmpty(match.LangPath))
                    element.Included = true;
                match.LangPath = langPath;
                match.Manual = true;
                label = this.EpisodeLabel(element);
            });

            if (label.Length > 0)
                this.AppendLog(AppText.F(TEXT_PREFIX + ".manualMatch", label, Path.GetFileName(langPath)));
        }

        /// <summary>
        /// Rilegge file e tracce: abbina Source e Lang con lo scanner del remux, conserva identità, spunte e abbinamenti a mano degli
        /// episodi che restano, legge le tracce delle coppie spuntate e la lingua della corsia
        /// </summary>
        /// <returns>Messaggio d'errore, vuoto se la lettura è partita</returns>
        public string Reread()
        {
            Project project = this.CurrentProject;
            if (project == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            if (project.RunState != ProjectRunState.NotStarted)
                return AppText.T(TEXT_PREFIX + ".filesLocked");
            if (!File.Exists(project.SourcePath) && !Directory.Exists(project.SourcePath))
                return AppText.T(TEXT_PREFIX + ".sourceMissing");
            foreach (ProjectLane lane in project.Lanes)
            {
                if (!File.Exists(lane.LangPath) && !Directory.Exists(lane.LangPath))
                    return AppText.T(TEXT_PREFIX + ".langMissing");
            }
            if (!File.Exists(project.SourcePath))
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

            bool started = this.TryRunExclusive(() => this.RunReread(project));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// Opzioni con cui il wizard del remux configura una corsia: la configurazione salvata, o le opzioni correnti della card Remux la
        /// prima volta, con file, coppie spuntate e destinazione del Project
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <returns>Opzioni per il wizard, null se la corsia non esiste</returns>
        public Options BuildRemuxOptions(string laneId)
        {
            Project project = this.CurrentProject;
            ProjectLane lane = project?.Lanes.Find(item => item.Id == laneId);
            if (lane == null)
                return null;

            Options current = this._merge.CurrentOptions;
            Options options;
            if (lane.Remux != null)
            {
                options = RemuxPresetUiHelper.CloneOptions(lane.Remux.Options, lane.Remux.MuxKind);
            }
            else
            {
                options = RemuxPresetUiHelper.CloneOptions(current, RemuxPresetUiHelper.MuxKindOf(current));
                options.ExplicitTrackSelection = null;
            }

            options.SourceFolder = project.SourcePath;
            options.LanguageFolder = lane.LangPath;
            options.Recursive = project.Recursive;
            options.MatchPattern = project.MatchPattern;
            options.DestinationFolder = project.DestinationFolder;
            options.Overwrite = false;
            options.ExternalSubtitleFolder = "";
            options.ExplicitPairs = this.PairsOf(project, lane.Id);
            options.MkvMergePath = current.MkvMergePath;
            options.DryRun = current.DryRun;
            options.FrameSyncDiagnostics = current.FrameSyncDiagnostics;
            options.DeepAnalysisDiagnostics = current.DeepAnalysisDiagnostics;
            return options;
        }

        /// <summary>
        /// Ultima lettura delle tracce di una corsia, se vale ancora per le opzioni del wizard
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="options">Opzioni del wizard</param>
        /// <returns>Lettura riusabile, null se manca o non vale più</returns>
        public RemuxPreviewSnapshot PreviewFor(string laneId, Options options)
        {
            RemuxPreviewRequest request = RemuxPreviewRequest.FromOptions(options);
            lock (this.StateLock)
            {
                if (!this._previews.TryGetValue(laneId, out (RemuxPreviewRequest Request, RemuxPreviewSnapshot Snapshot) preview))
                    return null;
                return RemuxConfigurationDraft.SameRequest(preview.Request, request) ? preview.Snapshot : null;
            }
        }

        /// <summary>
        /// Valida e salva nel Project la configurazione del remux costruita dal wizard, senza toccare la card Remux
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="draft">Configurazione del wizard</param>
        /// <returns>Esito per il wizard</returns>
        public async Task<RemuxApplyResult> SaveRemuxConfiguration(string laneId, RemuxConfigurationDraft draft)
        {
            List<PipelineInitializationIssue> errors = draft.Validate();
            if (errors.Count > 0)
                return new RemuxApplyResult(false, errors, Array.Empty<PipelineInitializationIssue>());

            ProjectRemuxConfiguration configuration = new ProjectRemuxConfiguration
            {
                Options = draft.BuildOptions(),
                MuxKind = draft.MuxKind,
                PresetName = draft.PresetName,
                TrackUiState = draft.CaptureTrackUiState()
            };
            string label = "";
            bool apply = false;
            this.Change(project =>
            {
                ProjectLane lane = project.Lanes.Find(item => item.Id == laneId);
                if (lane == null)
                    return;
                lane.Remux = configuration;
                label = this.LaneLabel(lane);
                apply = this._remuxTaken && this._remuxLaneId == lane.Id;
                if (draft.HasCurrentSnapshot)
                    this._previews[lane.Id] = (draft.SnapshotRequest, draft.Snapshot);
            });

            this.AppendLog(AppText.F(TEXT_PREFIX + ".remuxSaved", label));
            // La card Remux che mostra il lavoro del Project lo ricalcola con le classi di cambio di sempre
            if (apply)
                return await this._merge.ApplyConfigurationAsync(draft);
            return new RemuxApplyResult(true, Array.Empty<PipelineInitializationIssue>(), Array.Empty<PipelineInitializationIssue>());
        }

        /// <summary>
        /// File Lang di una corsia, per la scelta a mano
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <returns>Percorsi dei file, vuoto se la cartella non si legge</returns>
        public List<string> LangFiles(string laneId)
        {
            lock (this.StateLock)
            {
                return this._langFiles.TryGetValue(laneId, out List<string> files) ? new List<string>(files) : new List<string>();
            }
        }

        /// <summary>
        /// Codice dell'episodio letto dal nome del Source con il pattern, vuoto se il pattern non trova nulla
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Codice, per esempio S01E01</returns>
        public string EpisodeLabel(ProjectElement element)
        {
            Project project = this.CurrentProject;
            if (project == null || string.IsNullOrEmpty(project.MatchPattern))
                return "";
            try
            {
                return Regex.Match(Path.GetFileName(element.SourcePath), project.MatchPattern, RegexOptions.IgnoreCase).Value;
            }
            catch (ArgumentException)
            {
                return "";
            }
        }

        /// <summary>
        /// Nome della corsia con il suo numero e la lingua letta, per esempio «Lang 1 · ita»
        /// </summary>
        /// <param name="lane">Corsia</param>
        /// <returns>Nome della corsia</returns>
        public string LaneLabel(ProjectLane lane)
        {
            Project project = this.CurrentProject;
            int number = project != null ? project.Lanes.IndexOf(lane) + 1 : 1;
            string name = AppText.F(TEXT_PREFIX + ".lane", number);
            return string.IsNullOrEmpty(lane.Language) ? name : name + " · " + lane.Language;
        }

        /// <summary>
        /// Abbinamento di un episodio in una corsia, creato vuoto se manca
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="laneId">Corsia</param>
        /// <returns>Abbinamento</returns>
        public static ProjectLaneMatch MatchOf(ProjectElement element, string laneId)
        {
            ProjectLaneMatch match = element.Matches.Find(item => item.LaneId == laneId);
            if (match == null)
            {
                match = new ProjectLaneMatch { LaneId = laneId };
                element.Matches.Add(match);
            }

            return match;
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
        /// Avvia il giro: la card Remux prende i file del Project, analizza gli episodi e si ferma dopo l'analisi, o prosegue al mux con
        /// AUTO remux se nessuna analisi è in errore. Gli episodi senza file Lang si fermano e gli altri vanno avanti
        /// </summary>
        /// <returns>Motivo per cui il giro non parte, vuoto se è partito</returns>
        public string StartRun()
        {
            return this.StartGiro(GiroMode.Start);
        }

        /// <summary>
        /// Prosegue dalla fermata: finisce le analisi rimaste, oppure manda al mux gli episodi analizzati; quelli in errore restano fermi
        /// </summary>
        /// <returns>Motivo per cui il giro non riparte, vuoto se è ripartito</returns>
        public string Proceed()
        {
            return this.StartGiro(GiroMode.Proceed);
        }

        /// <summary>
        /// Rifà il remux di un solo episodio fermo: il mux se l'analisi c'è, altrimenti l'analisi
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <returns>Motivo per cui non parte, vuoto se è partito</returns>
        public string RetryRemux(string elementId)
        {
            Project project = this.CurrentProject;
            if (project == null || !this.OwnsRemux)
                return AppText.T(TEXT_PREFIX + ".noProject");
            bool started = this.TryRunExclusive(() => this.RunRetry(project, elementId));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// Esclude un episodio dal giro: i suoi step restano fermi e non contano più per la fine del Project
        /// </summary>
        /// <param name="elementId">Episodio</param>
        public void ExcludeElement(string elementId)
        {
            string label = "";
            lock (this.StateLock)
            {
                ProjectElement element = this._project?.Elements.Find(item => item.Id == elementId);
                if (element == null || this.BusyState)
                    return;
                foreach (ProjectLane lane in this._project.Lanes)
                    SetState(element, lane.Id, ProjectStepStatus.Excluded, "");
                label = this.ElementLabel(element);
                this.SaveRunState(this._project, this.IdleRunState(this._project));
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".excluded", label));
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Accende o spegne AUTO remux, anche a giro avviato: vale dalla fermata successiva
        /// </summary>
        /// <param name="value">True per proseguire al mux senza fermarsi</param>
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
        /// Scrive subito nel Project il lavoro a mano di un episodio fatto nella card Remux: ritardi, mappa corretta, stato
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <returns>Codice dell'episodio, vuoto se l'episodio non è del Project aperto</returns>
        public string SaveEpisodeWork(string elementId)
        {
            this.HandleRemuxRecordsChanged();
            string label;
            lock (this.StateLock)
            {
                ProjectElement element = this._project?.Elements.Find(item => item.Id == elementId);
                if (element == null)
                    return "";
                label = this.ElementLabel(element);
                this._store.Save(this._project);
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".workSaved", label));
            return label;
        }

        /// <summary>
        /// Indice dell'episodio nella card Remux, cercato per identità
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <returns>Indice del record, -1 se la card non lo mostra</returns>
        public int FindRemuxRecordIndex(string elementId)
        {
            ProjectElement element;
            string lang;
            lock (this.StateLock)
            {
                element = this._remuxTaken ? this._project?.Elements.Find(item => item.Id == elementId) : null;
                if (element == null)
                    return -1;
                lang = MatchOf(element, this._remuxLaneId).LangPath;
            }

            return RecordIndexOf(this._merge, element, lang);
        }

        /// <summary>
        /// Ferma il giro: l'operazione della card Remux che sta lavorando per il Project si ferma con lui
        /// </summary>
        public override void Stop()
        {
            base.Stop();
            if (this._merge.IsBusy)
                this._merge.Stop();
        }

        /// <summary>
        /// Stato di un episodio in uno step, creato in attesa se manca
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="laneId">Corsia dello step</param>
        /// <param name="step">Step</param>
        /// <returns>Stato</returns>
        public static ProjectStepState StateOf(ProjectElement element, string laneId, ProjectStepKind step)
        {
            ProjectStepState state = element.States.Find(item => item.LaneId == laneId && item.Step == step);
            if (state == null)
            {
                state = new ProjectStepState { LaneId = laneId, Step = step, Status = ProjectStepStatus.Pending, UpdatedAt = DateTimeOffset.Now };
                element.States.Add(state);
            }

            return state;
        }

        /// <summary>
        /// Nome del file che il remux scrive per un episodio, relativo alla destinazione: quello già scritto se c'è
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <returns>Percorso relativo alla destinazione</returns>
        public string FinalName(ProjectElement element, ProjectLane lane)
        {
            Project project = this.CurrentProject;
            ProjectArtifact result = element.Artifacts.Find(item => item.Role == ProjectArtifactRole.Result && item.LaneId == lane.Id);
            string path = result != null ? result.Path : new PipelineOutputManager().ComputeFinalOutputPath(element.SourcePath, new Options
            {
                SourceFolder = project.SourcePath,
                DestinationFolder = project.DestinationFolder
            });
            return Path.GetRelativePath(project.DestinationFolder, path);
        }

        /// <summary>
        /// Codice dell'episodio, o il nome del Source quando il pattern non lo trova
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Codice per tabella, log e toast</returns>
        public string ElementLabel(ProjectElement element)
        {
            string episode = this.EpisodeLabel(element);
            return episode.Length > 0 ? episode : Path.GetFileName(element.SourcePath);
        }

        /// <summary>
        /// Scrive nel log il riepilogo del piano: episodi del giro e quanti hanno un ingresso mancante
        /// </summary>
        public void LogPlan()
        {
            Project project = this.CurrentProject;
            if (project == null || project.Lanes.Count == 0)
                return;
            List<ProjectElement> included = project.Elements.FindAll(element => element.Included);
            int missing = included.Count(element => MatchOf(element, project.Lanes[0].Id).LangPath.Length == 0);
            this.AppendLog(AppText.F(TEXT_PREFIX + ".planLog", included.Count, missing));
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
        /// Applica una modifica al Project aperto, la salva e avvisa la pagina; con un'operazione in corso non cambia nulla
        /// </summary>
        /// <param name="change">Modifica</param>
        private void Change(Action<Project> change)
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
        /// Sostituisce il Project aperto e svuota quanto letto per il precedente
        /// </summary>
        /// <param name="project">Project da aprire, null per l'elenco</param>
        /// <returns>True se la card Remux era del Project chiuso e va liberata</returns>
        private bool ResetOpenState(Project project)
        {
            bool release = this._remuxTaken;
            this._project = project;
            this._langFiles.Clear();
            this._previews.Clear();
            this._remuxTaken = false;
            this._remuxLaneId = "";
            this._unrestored.Clear();
            this._interrupted.Clear();
            this._editMapDurations.Clear();
            this.ProgressState.IdleStatus = project != null ? RunStateLabel(project.RunState) : "";
            return release;
        }

        /// <summary>
        /// Svuota la card Remux che mostrava il lavoro del Project chiuso: senza il Project quel lavoro non ha più chi lo segue
        /// </summary>
        /// <param name="release">True se la card era del Project</param>
        private void ReleaseRemuxCard(bool release)
        {
            if (release)
                this._merge.Clear();
            this.NotifyProgressChanged();
        }

        /// <summary>
        /// Legge i file Lang della corsia per la scelta a mano; un file Lang singolo è l'unica scelta
        /// </summary>
        /// <param name="lane">Corsia</param>
        private void ReadLangFiles(ProjectLane lane)
        {
            List<string> files = new List<string>();
            try
            {
                if (File.Exists(lane.LangPath))
                    files.Add(lane.LangPath);
                else if (Directory.Exists(lane.LangPath))
                    files.AddRange(MediaContainerFormats.EnumerateSupported(lane.LangPath, this._project.Recursive));
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException))
                    throw;
            }

            files.Sort((a, b) => string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase));
            this._langFiles[lane.Id] = files;
        }

        /// <summary>
        /// Coppie spuntate di una corsia per lo scanner del remux, nell'ordine dell'elenco
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="laneId">Corsia</param>
        /// <returns>Coppie, con il Lang vuoto per un episodio senza abbinamento</returns>
        private List<RemuxExplicitPair> PairsOf(Project project, string laneId)
        {
            List<RemuxExplicitPair> pairs = new List<RemuxExplicitPair>();
            foreach (ProjectElement element in project.Elements)
            {
                if (!element.Included)
                    continue;
                ProjectLaneMatch match = element.Matches.Find(item => item.LaneId == laneId);
                pairs.Add(new RemuxExplicitPair { SourceFilePath = element.SourcePath, LangFilePath = match?.LangPath ?? "", EpisodeId = element.EpisodeId });
            }

            return pairs;
        }

        /// <summary>
        /// Corpo della rilettura, nel thread dell'operazione
        /// </summary>
        /// <param name="project">Project aperto alla partenza</param>
        private void RunReread(Project project)
        {
            this.SetBusy(true, AppText.T(TEXT_PREFIX + ".rereading"));
            try
            {
                foreach (ProjectLane lane in project.Lanes)
                {
                    this.MatchLane(project, lane);
                    this.ReadTracks(project, lane);
                }

                lock (this.StateLock)
                {
                    this._store.Save(project);
                }

                int matched = project.Elements.Count(element => element.Matches.Any(match => match.LangPath.Length > 0));
                this.AppendLog(AppText.F(TEXT_PREFIX + ".rereadDone", project.Elements.Count, matched, project.Elements.Count - matched));
            }
            catch (Exception ex)
            {
                this.AppendLog(this.IsOperationStopped(ex) ? AppText.T(TEXT_PREFIX + ".rereadStopped") : AppText.F(TEXT_PREFIX + ".rereadFailed", ex.Message));
            }
            finally
            {
                this.SetBusy(false, "");
                this.NotifyRecordsChanged();
            }
        }

        /// <summary>
        /// Abbina per pattern i Source ai file Lang di una corsia e fonde il risultato con gli episodi già presenti
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        private void MatchLane(Project project, ProjectLane lane)
        {
            Options scan = new Options()
            {
                SourceFolder = project.SourcePath,
                LanguageFolder = lane.LangPath,
                MatchPattern = project.MatchPattern,
                Recursive = project.Recursive
            };
            PipelineFileScanner scanner = new PipelineFileScanner((section, level, text) => { });
            List<FileProcessingRecord> records = scanner.Scan(scan, true, this.OperationCancellationToken);
            Dictionary<string, ProjectElement> previous = new Dictionary<string, ProjectElement>(StringComparer.Ordinal);
            List<ProjectElement> elements = new List<ProjectElement>();

            lock (this.StateLock)
            {
                foreach (ProjectElement element in project.Elements)
                    previous[element.SourcePath] = element;

                foreach (FileProcessingRecord record in records)
                {
                    bool known = previous.TryGetValue(record.SourceFilePath, out ProjectElement element);
                    if (!known)
                        element = new ProjectElement { Id = Guid.NewGuid().ToString("N"), SourcePath = record.SourceFilePath };
                    element.EpisodeId = PipelineFileScanner.GetEpisodeIdentifier(Path.GetFileName(record.SourceFilePath), project.MatchPattern);

                    ProjectLaneMatch match = MatchOf(element, lane.Id);
                    bool wasMatched = match.LangPath.Length > 0;
                    if (!match.Manual || !File.Exists(match.LangPath))
                    {
                        match.LangPath = record.LangFilePath ?? "";
                        match.Manual = false;
                        bool matched = match.LangPath.Length > 0;
                        if (!known || wasMatched != matched)
                            element.Included = matched;
                    }

                    elements.Add(element);
                }

                elements.Sort((a, b) =>
                {
                    int byEpisode = string.Compare(this.EpisodeLabel(a), this.EpisodeLabel(b), StringComparison.OrdinalIgnoreCase);
                    return byEpisode != 0 ? byEpisode : string.Compare(Path.GetFileName(a.SourcePath), Path.GetFileName(b.SourcePath), StringComparison.OrdinalIgnoreCase);
                });
                project.Elements = elements;
                this.ReadLangFiles(lane);
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Legge le tracce delle coppie spuntate di una corsia, la tiene per il wizard e ne ricava la lingua: quella dell'audio presente
        /// nel maggior numero di file Lang
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        private void ReadTracks(Project project, ProjectLane lane)
        {
            Options options;
            lock (this.StateLock)
            {
                options = new Options()
                {
                    SourceFolder = project.SourcePath,
                    LanguageFolder = lane.LangPath,
                    MatchPattern = project.MatchPattern,
                    Recursive = project.Recursive,
                    ExplicitPairs = this.PairsOf(project, lane.Id)
                };
            }

            RemuxPreviewRequest request = RemuxPreviewRequest.FromOptions(options);
            Progress<RemuxPreviewProgress> progress = new Progress<RemuxPreviewProgress>(value => this.ReportProgress(value.CompletedFiles, value.TotalFiles, ""));
            RemuxPreviewSnapshot snapshot = new RemuxConfigurationPreviewService(this._merge.CurrentOptions.MkvMergePath)
                .PreviewAsync(request, progress, this.OperationCancellationToken).GetAwaiter().GetResult();

            foreach (RemuxPreviewError error in snapshot.Errors)
                this.AppendLog(string.IsNullOrEmpty(error.FilePath) ? error.Message : Path.GetFileName(error.FilePath) + ": " + error.Message);

            RemuxTrackGroup audio = snapshot.Groups.Where(group => group.Side == RemuxTrackSide.Lang && group.Type == "audio" && !string.IsNullOrEmpty(group.Language))
                .OrderByDescending(group => group.CoveredPairs).FirstOrDefault();
            int files = snapshot.Pairs.Where(pair => pair.IsMatched).SelectMany(pair => new[] { pair.SourceFilePath, pair.LangFilePath }).Distinct(StringComparer.Ordinal).Count();

            lock (this.StateLock)
            {
                if (audio != null)
                    lane.Language = audio.Language;
                this._previews[lane.Id] = (request, snapshot);
            }

            this.AppendLog(AppText.Count(TEXT_PREFIX + ".tracksRead", files));
        }

        /// <summary>
        /// Controlla che il giro possa partire e lo avvia nel thread dell'operazione
        /// </summary>
        /// <param name="mode">Avvio o prosecuzione</param>
        /// <returns>Motivo per cui il giro non parte, vuoto se è partito</returns>
        private string StartGiro(GiroMode mode)
        {
            Project project = this.CurrentProject;
            if (project == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            if (string.IsNullOrWhiteSpace(project.DestinationFolder))
                return AppText.T(TEXT_PREFIX + ".destinationRequired");
            ProjectLane lane = project.Lanes[0];
            if (lane.Remux == null)
                return AppText.F(TEXT_PREFIX + ".remuxNotConfigured", this.LaneLabel(lane));
            if (!project.Elements.Exists(element => element.Included))
                return AppText.T(TEXT_PREFIX + ".noEpisodes");

            bool started = this.TryRunExclusive(() => this.RunGiro(project, mode));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// Corpo del giro, nel thread dell'operazione: prende la card Remux se non è già del Project, analizza, si ferma o prosegue
        /// al mux. Alla riapertura ricalcola le analisi degli episodi non muxati e rimette il lavoro a mano
        /// </summary>
        /// <param name="project">Project aperto alla partenza</param>
        /// <param name="mode">Avvio, prosecuzione o riapertura</param>
        private void RunGiro(Project project, GiroMode mode)
        {
            ProjectLane lane = project.Lanes[0];
            ProjectRunState prior = project.RunState;
            bool approved = prior == ProjectRunState.Working && project.RunPhase == ProjectRunPhase.Mux;
            ProjectRunState final = ProjectRunState.Stopped;
            this.SetBusy(true, AppText.T(TEXT_PREFIX + ".running"));
            try
            {
                List<ProjectElement> recompute = new List<ProjectElement>();
                lock (this.StateLock)
                {
                    if (mode == GiroMode.Start)
                        this.PrepareStart(project, lane);
                    else if (!this._remuxTaken)
                        recompute = this.PrepareRecompute(project, lane);
                    this.SaveRunState(project, ProjectRunState.Working);
                }

                if (mode == GiroMode.Start)
                    this.AppendLog(AppText.Count(TEXT_PREFIX + ".runStarted", project.Elements.Count(element => element.Included && !IsExcluded(element, lane))));

                if (!this.OwnsRemux)
                {
                    string reason = this.TakeRemuxCard(project, lane);
                    if (reason.Length > 0)
                    {
                        this.AppendLog(AppText.F(TEXT_PREFIX + ".laneStopped", this.LaneLabel(lane), reason));
                        this.RunNotice?.Invoke(AppText.T(TEXT_PREFIX + ".run.Stopped"), reason);
                        return;
                    }
                }

                // Alla riapertura di un giro fermo si ricalcolano solo le analisi che c'erano: gli altri episodi aspettano «Prosegui»
                bool resumeIdle = mode == GiroMode.Resume && prior != ProjectRunState.Working;
                List<ProjectElement> analyze = new List<ProjectElement>(recompute);
                if (!resumeIdle)
                    analyze.AddRange(this.ElementsIn(project, lane, ProjectStepStatus.Pending).Where(element => !analyze.Contains(element)));

                bool mux;
                if (analyze.Count > 0)
                {
                    if (!approved)
                        this.SavePhase(project, ProjectRunPhase.Analysis);
                    RemuxOperationOutcome outcome = this.RunRemuxOperation(project, lane, analyze, RemuxOperationKind.Analysis);
                    this.RestoreWork(project, lane);
                    if (outcome == null || outcome.Stopped || this.IsStopRequested())
                    {
                        this.AppendLog(AppText.T(TEXT_PREFIX + ".runStopped"));
                        return;
                    }

                    List<ProjectElement> stuck = this.StuckElements(project, lane);
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".analysisDone", this.LaneLabel(lane), analyze.Count - analyze.Count(stuck.Contains), analyze.Count(stuck.Contains)));
                    // Fermata dopo l'analisi: con AUTO remux si prosegue solo se nessuna analisi è in errore
                    bool autoRemux;
                    lock (this.StateLock)
                    {
                        autoRemux = project.AutoRemux;
                    }
                    mux = !resumeIdle && (approved || (autoRemux && !stuck.Exists(element => RecordIndexOf(this._merge, element, MatchOf(element, lane.Id).LangPath) >= 0)));
                    if (!mux && !resumeIdle)
                        this.NotifyWaiting(project, lane, stuck);
                }
                else
                {
                    mux = !resumeIdle && mode != GiroMode.Start;
                }

                if (mux)
                {
                    List<ProjectElement> analyzed = this.ElementsIn(project, lane, ProjectStepStatus.Analyzed);
                    this.SavePhase(project, ProjectRunPhase.Mux);
                    RemuxOperationOutcome outcome = this.RunRemuxOperation(project, lane, analyzed, RemuxOperationKind.Merge);
                    if (outcome == null || outcome.Stopped || this.IsStopRequested())
                    {
                        this.AppendLog(AppText.T(TEXT_PREFIX + ".runStopped"));
                        return;
                    }

                    List<ProjectElement> stuck = this.StuckElements(project, lane);
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".muxDone", this.LaneLabel(lane), analyzed.Count - analyzed.Count(stuck.Contains), analyzed.Count(stuck.Contains)));
                }

                lock (this.StateLock)
                {
                    final = resumeIdle && prior == ProjectRunState.Stopped ? ProjectRunState.Stopped : this.IdleRunState(project);
                }
                if (mux)
                    this.NotifyEnd(project, lane, final);
            }
            catch (Exception ex)
            {
                this.AppendLog(this.IsOperationStopped(ex) ? AppText.T(TEXT_PREFIX + ".runStopped") : AppText.F(TEXT_PREFIX + ".runFailed", ex.Message));
            }
            finally
            {
                lock (this.StateLock)
                {
                    if (this._project == project)
                        this.SaveRunState(project, final);
                }
                this.SetBusy(false, "");
                this.NotifyRecordsChanged();
            }
        }

        /// <summary>
        /// Corpo della ripetizione del remux di un episodio, nel thread dell'operazione
        /// </summary>
        /// <param name="project">Project aperto alla partenza</param>
        /// <param name="elementId">Episodio</param>
        private void RunRetry(Project project, string elementId)
        {
            ProjectLane lane = project.Lanes[0];
            ProjectRunState final = ProjectRunState.Stopped;
            this.SetBusy(true, AppText.T(TEXT_PREFIX + ".running"));
            try
            {
                ProjectElement element;
                lock (this.StateLock)
                {
                    element = project.Elements.Find(item => item.Id == elementId);
                    this.SaveRunState(project, ProjectRunState.Working);
                }
                FileProcessingRecord record = this._merge.GetRecord(element == null ? -1 : RecordIndexOf(this._merge, element, MatchOf(element, lane.Id).LangPath));
                if (record == null)
                    return;

                // Con l'analisi valida si rifà solo il mux, altrimenti si rianalizza e l'episodio aspetta «Prosegui» come gli altri
                bool mux = record.Status == FileStatus.MuxError || record.Status == FileStatus.Analyzed;
                if (!mux)
                    this.SavePhase(project, ProjectRunPhase.Analysis);
                this.AppendLog(AppText.F(TEXT_PREFIX + ".retry", this.ElementLabel(element)));
                RemuxOperationOutcome outcome = this.RunRemuxOperation(project, lane, new List<ProjectElement> { element }, mux ? RemuxOperationKind.Merge : RemuxOperationKind.Analysis);
                this.RestoreWork(project, lane);
                if (outcome == null || outcome.Stopped || this.IsStopRequested())
                {
                    this.AppendLog(AppText.T(TEXT_PREFIX + ".runStopped"));
                    return;
                }

                lock (this.StateLock)
                {
                    final = this.IdleRunState(project);
                }
                if (final == ProjectRunState.Finished || final == ProjectRunState.FinishedWithStuck)
                    this.NotifyEnd(project, lane, final);
            }
            catch (Exception ex)
            {
                this.AppendLog(this.IsOperationStopped(ex) ? AppText.T(TEXT_PREFIX + ".runStopped") : AppText.F(TEXT_PREFIX + ".runFailed", ex.Message));
            }
            finally
            {
                lock (this.StateLock)
                {
                    if (this._project == project)
                        this.SaveRunState(project, final);
                }
                this.SetBusy(false, "");
                this.NotifyRecordsChanged();
            }
        }

        /// <summary>
        /// Stati del primo avvio: gli episodi spuntati in attesa, quelli senza file Lang fermi con il motivo; da chiamare sotto StateLock
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        private void PrepareStart(Project project, ProjectLane lane)
        {
            foreach (ProjectElement element in project.Elements.Where(item => item.Included && !IsExcluded(item, lane)))
            {
                element.RemuxWork.RemoveAll(work => work.LaneId == lane.Id);
                element.Artifacts.RemoveAll(artifact => artifact.LaneId == lane.Id && artifact.ProducedBy == ProjectStepKind.Remux);
                if (MatchOf(element, lane.Id).LangPath.Length == 0)
                    SetState(element, lane.Id, ProjectStepStatus.WaitingForUser, AppText.T(TEXT_PREFIX + ".missingLang"));
                else
                    SetState(element, lane.Id, ProjectStepStatus.Pending, "");
            }
            this._unrestored.Clear();
            this._interrupted.Clear();
            project.RunPhase = ProjectRunPhase.Analysis;
        }

        /// <summary>
        /// Prima di riprendere la card Remux: gli episodi muxati il cui risultato è ancora quello restano fatti, gli altri già toccati
        /// tornano in attesa e la loro analisi si ricalcola; il lavoro a mano salvato aspetta di essere rimesso. Da chiamare sotto StateLock
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <returns>Episodi da rianalizzare</returns>
        private List<ProjectElement> PrepareRecompute(Project project, ProjectLane lane)
        {
            List<ProjectElement> recompute = new List<ProjectElement>();
            foreach (ProjectElement element in project.Elements.Where(item => item.Included && !IsExcluded(item, lane)))
            {
                if (MatchOf(element, lane.Id).LangPath.Length == 0)
                    continue;
                ProjectStepState state = StateOf(element, lane.Id, ProjectStepKind.Remux);
                if (state.Status == ProjectStepStatus.Done && ResultUnchanged(element, lane))
                    continue;
                if (state.Status != ProjectStepStatus.Pending)
                    recompute.Add(element);
                SetState(element, lane.Id, ProjectStepStatus.Pending, "");
                ProjectRemuxWork work = element.RemuxWork.Find(item => item.LaneId == lane.Id);
                if (work != null && (work.ManualMap != null || work.ManualAudioDelayMs != 0 || work.ManualSubDelayMs != 0))
                    this._unrestored.Add(element.Id);
            }

            return recompute;
        }

        /// <summary>
        /// Prende la card Remux: ricostruisce la configurazione salvata sui file del Project, rilegge l'inventario e la applica.
        /// L'inventario che non torna più con la configurazione salvata ferma lo step con il motivo
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <returns>Motivo per cui la card non si prende, vuoto se presa</returns>
        private string TakeRemuxCard(Project project, ProjectLane lane)
        {
            ProjectRemuxConfiguration saved = lane.Remux;
            Options options = this.BuildRemuxOptions(lane.Id);

            RemuxConfigurationDraft draft = new RemuxConfigurationDraft(options, saved.MuxKind, saved.PresetName, saved.TrackUiState);
            RemuxPreviewRequest request = draft.PreviewRequest();
            long revision = draft.BeginPreview();
            Progress<RemuxPreviewProgress> progress = new Progress<RemuxPreviewProgress>(value => this.ReportProgress(value.CompletedFiles, value.TotalFiles, ""));
            RemuxPreviewSnapshot snapshot = new RemuxConfigurationPreviewService(options.MkvMergePath)
                .PreviewAsync(request, progress, this.OperationCancellationToken).GetAwaiter().GetResult();
            draft.AcceptPreview(revision, request, snapshot);
            if (!snapshot.InventoryComplete)
                return snapshot.Errors.Count > 0 ? string.Join(" · ", snapshot.Errors.Select(error => string.IsNullOrEmpty(error.FilePath) ? error.Message :
                    Path.GetFileName(error.FilePath) + ": " + error.Message)) : AppText.T("web.remux.refreshRequired");
            // Una selezione avanzata vale per i file e le tracce lette quando è stata salvata
            if (saved.TrackUiState != null && (!saved.TrackUiState.Matches(request) ||
                !saved.TrackUiState.ResultGroups.IsSubsetOf(snapshot.Groups.Select(group => group.Key))))
                return AppText.T(TEXT_PREFIX + ".inventoryChanged");

            List<PipelineInitializationIssue> errors = draft.Validate();
            if (errors.Count > 0)
                return string.Join(" · ", errors.Select(error => error.Message));
            RemuxApplyResult result = this._merge.ApplyConfigurationAsync(draft).GetAwaiter().GetResult();
            if (!result.Success)
                return string.Join(" · ", result.Errors.Select(error => error.Message));

            lock (this.StateLock)
            {
                this._remuxTaken = true;
                this._remuxLaneId = lane.Id;
                if (draft.HasCurrentSnapshot)
                    this._previews[lane.Id] = (draft.SnapshotRequest, draft.Snapshot);
            }
            this.HandleRemuxRecordsChanged();
            return "";
        }

        /// <summary>
        /// Analizza o muxa nella card Remux gli episodi dati, cercati per identità, e aspetta la fine
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <param name="elements">Episodi</param>
        /// <param name="kind">Analisi o mux</param>
        /// <returns>Esito, null se lo stop è arrivato prima o l'operazione non è partita</returns>
        private RemuxOperationOutcome RunRemuxOperation(Project project, ProjectLane lane, List<ProjectElement> elements, RemuxOperationKind kind)
        {
            List<int> indices = elements.Select(element => RecordIndexOf(this._merge, element, MatchOf(element, lane.Id).LangPath))
                .Where(index => index >= 0).ToList();
            if (this.IsStopRequested())
                return null;
            if (indices.Count == 0)
                return new RemuxOperationOutcome(kind, true, false);
            lock (this.StateLock)
            {
                this._interrupted.ExceptWith(elements.Select(element => element.Id));
            }

            RemuxOperationOutcome outcome = null;
            using ManualResetEventSlim done = new ManualResetEventSlim(false);
            void Completed(RemuxOperationOutcome value)
            {
                outcome = value;
                done.Set();
            }

            this._merge.OperationCompleted += Completed;
            try
            {
                bool started = kind == RemuxOperationKind.Analysis ? this._merge.AnalyzeFiles(indices) : this._merge.MergeFiles(indices);
                if (!started)
                    return null;
                done.Wait();
            }
            finally
            {
                this._merge.OperationCompleted -= Completed;
            }

            this.HandleRemuxRecordsChanged();
            if (outcome != null && outcome.Stopped)
            {
                // Lo stop lascia in errore l'episodio interrotto: torna da analizzare, o da muxare con l'analisi fatta, e «Prosegui» lo riprende
                ProjectStepStatus resume = kind == RemuxOperationKind.Analysis ? ProjectStepStatus.Pending : ProjectStepStatus.Analyzed;
                lock (this.StateLock)
                {
                    foreach (ProjectElement element in elements)
                    {
                        ProjectStepStatus status = StateOf(element, lane.Id, ProjectStepKind.Remux).Status;
                        if (status == ProjectStepStatus.Done || status == ProjectStepStatus.Excluded || (kind == RemuxOperationKind.Analysis && status == ProjectStepStatus.Analyzed))
                            continue;
                        SetState(element, lane.Id, resume, "");
                        this._interrupted.Add(element.Id);
                    }
                    this._store.Save(project);
                }
                this.NotifyRecordsChanged();
            }

            return outcome;
        }

        /// <summary>
        /// Rimette nella card Remux ritardi e mappe corrette salvati, sugli episodi la cui analisi è pronta
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        private void RestoreWork(Project project, ProjectLane lane)
        {
            List<(ProjectElement Element, ProjectRemuxWork Work)> pending;
            lock (this.StateLock)
            {
                pending = project.Elements.Where(element => this._unrestored.Contains(element.Id))
                    .Select(element => (element, element.RemuxWork.Find(work => work.LaneId == lane.Id))).ToList();
            }

            foreach ((ProjectElement element, ProjectRemuxWork work) in pending)
            {
                string lang = MatchOf(element, lane.Id).LangPath;
                int index = RecordIndexOf(this._merge, element, lang);
                FileProcessingRecord record = this._merge.GetRecord(index);
                if (record == null || (record.Status != FileStatus.Analyzed && record.Status != FileStatus.Error && record.Status != FileStatus.MuxError))
                    continue;
                if (work != null && (work.ManualAudioDelayMs != 0 || work.ManualSubDelayMs != 0))
                    this._merge.UpdateDelay(index, work.ManualAudioDelayMs, work.ManualSubDelayMs);
                if (work?.ManualMap != null && !this._merge.UpdateEditMap(index, record.EpisodeId, record.SourceFilePath, record.LangFilePath, work.ManualMap,
                    work.SourceDurationMs, work.LanguageDurationMs, work.SourceTailToleranceMs, out string error))
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".mapNotRestored", this.ElementLabel(element), error));
                lock (this.StateLock)
                {
                    this._unrestored.Remove(element.Id);
                    if (work?.ManualMap != null)
                        this._editMapDurations[element.Id] = (work.SourceDurationMs, work.LanguageDurationMs, work.SourceTailToleranceMs);
                }
            }

            this.HandleRemuxRecordsChanged();
        }

        /// <summary>
        /// Riporta nel Project lo stato dei record della card Remux, comprese le azioni fatte a mano nella card, e il lavoro a mano
        /// </summary>
        private void HandleRemuxRecordsChanged()
        {
            if (!this.OwnsRemux)
                return;
            List<FileProcessingRecord> records = this._merge.GetRecords();
            Options options = this._merge.CurrentOptions;
            bool changed = false;
            lock (this.StateLock)
            {
                Project project = this._project;
                ProjectLane lane = project?.Lanes.Find(item => item.Id == this._remuxLaneId);
                if (lane == null)
                    return;

                foreach (ProjectElement element in project.Elements.Where(item => item.Included))
                {
                    string lang = MatchOf(element, lane.Id).LangPath;
                    FileProcessingRecord record = lang.Length == 0 ? null : records.Find(item =>
                        string.Equals(item.SourceFilePath, element.SourcePath, StringComparison.Ordinal) && string.Equals(item.LangFilePath, lang, StringComparison.Ordinal));
                    ProjectStepState state = StateOf(element, lane.Id, ProjectStepKind.Remux);
                    if (record == null || state.Status == ProjectStepStatus.Excluded || this._interrupted.Contains(element.Id))
                        continue;

                    (ProjectStepStatus status, string reason) = MapRecord(record, options);
                    // Un episodio muxato prima della riapertura resta fatto: la card lo ha ricaricato in attesa
                    if (!(state.Status == ProjectStepStatus.Done && status == ProjectStepStatus.Pending) && (state.Status != status || state.Reason != reason))
                    {
                        SetState(element, lane.Id, status, reason);
                        changed = true;
                    }
                    if (record.Status == FileStatus.Done && !string.IsNullOrEmpty(record.ResultFilePath))
                        changed |= RegisterResult(element, lane, record.ResultFilePath);
                    if (!this._unrestored.Contains(element.Id))
                        changed |= this.CaptureWork(element, lane, record);
                }

                if (changed)
                {
                    if (!this.BusyState && project.RunState != ProjectRunState.NotStarted && project.RunState != ProjectRunState.Stopped)
                        project.RunState = this.IdleRunState(project);
                    this.ProgressState.IdleStatus = RunStateLabel(project.RunState);
                    this._store.Save(project);
                }
            }

            if (changed)
                this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Stato di uno step dal record della card Remux. Un'analisi rifiutata con la mappa candidata, o un frame-sync riuscito sotto
        /// soglia, attende l'utente nell'editor EditMap; gli altri errori sono errori
        /// </summary>
        /// <param name="record">Record della card</param>
        /// <param name="options">Opzioni della card</param>
        /// <returns>Stato e motivo</returns>
        private static (ProjectStepStatus Status, string Reason) MapRecord(FileProcessingRecord record, Options options)
        {
            switch (record.Status)
            {
                case FileStatus.Pending:
                    return (ProjectStepStatus.Pending, "");
                case FileStatus.Analyzing:
                case FileStatus.Processing:
                case FileStatus.Encoding:
                    return (ProjectStepStatus.Running, "");
                case FileStatus.Analyzed:
                    return (ProjectStepStatus.Analyzed, "");
                case FileStatus.Done:
                    return (ProjectStepStatus.Done, "");
                case FileStatus.Skipped:
                    return (ProjectStepStatus.Error, record.SkipReason ?? "");
                case FileStatus.Error:
                    bool editable = options.FrameSync && !options.DeepAnalysis ? record.FrameSyncResult != null && record.FrameSyncResult.Success : record.DeepAnalysisMap != null;
                    return (editable ? ProjectStepStatus.WaitingForUser : ProjectStepStatus.Error, record.ErrorMessage ?? "");
                default:
                    return (ProjectStepStatus.Error, record.ErrorMessage ?? "");
            }
        }

        /// <summary>
        /// Copia nel Project ritardi e mappa corretta di un episodio; la mappa di un'analisi rifatta senza correzioni prende il posto
        /// di quella salvata. Da chiamare sotto StateLock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <param name="record">Record della card</param>
        /// <returns>True se il lavoro salvato è cambiato</returns>
        private bool CaptureWork(ProjectElement element, ProjectLane lane, FileProcessingRecord record)
        {
            ProjectRemuxWork work = element.RemuxWork.Find(item => item.LaneId == lane.Id);
            string before = work == null ? "" : JsonSerializer.Serialize(work);
            ProjectRemuxWork next = work == null ? new ProjectRemuxWork { LaneId = lane.Id } : JsonSerializer.Deserialize<ProjectRemuxWork>(before);
            next.ManualAudioDelayMs = record.ManualAudioDelayMs;
            next.ManualSubDelayMs = record.ManualSubDelayMs;
            if (record.DeepAnalysisMapManuallyEdited && record.DeepAnalysisMap != null)
            {
                if (this._editMapDurations.TryGetValue(element.Id, out (double Source, double Language, double Tail) durations))
                {
                    next.ManualMap = record.DeepAnalysisMap;
                    next.SourceDurationMs = durations.Source;
                    next.LanguageDurationMs = durations.Language;
                    next.SourceTailToleranceMs = durations.Tail;
                }
            }
            else if (record.Status != FileStatus.Pending && record.Status != FileStatus.Analyzing)
            {
                next.ManualMap = null;
            }

            bool empty = next.ManualMap == null && next.ManualAudioDelayMs == 0 && next.ManualSubDelayMs == 0;
            string after = empty ? "" : JsonSerializer.Serialize(next);
            if (after == before)
                return false;
            element.RemuxWork.RemoveAll(item => item.LaneId == lane.Id);
            if (!empty)
                element.RemuxWork.Add(next);
            return true;
        }

        /// <summary>
        /// Registra il file scritto dal remux di un episodio con dimensione e data, per riconoscerlo alla riapertura. Da chiamare sotto
        /// StateLock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <param name="path">File scritto</param>
        /// <returns>True se la registrazione è cambiata</returns>
        private static bool RegisterResult(ProjectElement element, ProjectLane lane, string path)
        {
            FileInfo file = new FileInfo(path);
            if (!file.Exists)
                return false;
            ProjectArtifact result = element.Artifacts.Find(item => item.Role == ProjectArtifactRole.Result && item.LaneId == lane.Id);
            DateTimeOffset modified = new DateTimeOffset(file.LastWriteTimeUtc);
            if (result != null && result.Path == path && result.Size == file.Length && result.ModifiedAt == modified)
                return false;

            element.Artifacts.RemoveAll(item => item.Role == ProjectArtifactRole.Result && item.LaneId == lane.Id);
            element.Artifacts.Add(new ProjectArtifact
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = ProjectArtifactKind.Video,
                Role = ProjectArtifactRole.Result,
                Format = MediaContainerFormats.OUTPUT_EXTENSION.TrimStart('.'),
                LaneId = lane.Id,
                ProducedBy = ProjectStepKind.Remux,
                Path = path,
                Size = file.Length,
                ModifiedAt = modified,
                State = ProjectArtifactState.Valid
            });
            return true;
        }

        /// <summary>
        /// True se il file scritto dal remux di un episodio è ancora quello registrato: stesso percorso, dimensione e data
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <returns>True se il risultato non è cambiato</returns>
        private static bool ResultUnchanged(ProjectElement element, ProjectLane lane)
        {
            ProjectArtifact result = element.Artifacts.Find(item => item.Role == ProjectArtifactRole.Result && item.LaneId == lane.Id);
            if (result == null)
                return false;
            FileInfo file = new FileInfo(result.Path);
            return file.Exists && file.Length == result.Size && new DateTimeOffset(file.LastWriteTimeUtc) == result.ModifiedAt;
        }

        /// <summary>
        /// Durante il giro la barra d'avanzamento del Project mostra quella della card Remux che lavora
        /// </summary>
        private void HandleRemuxProgressChanged()
        {
            if (!this.IsBusy || !this.OwnsRemux)
                return;
            ProcessingProgressState progress = this._merge.Progress;
            lock (this.StateLock)
            {
                if (!this.BusyState)
                    return;
                if (progress.IsActive)
                {
                    this.ProgressState.CopyFrom(progress);
                }
                else
                {
                    this.ProgressState.IsActive = true;
                    this.ProgressState.CurrentEpisode = "";
                    this.ProgressState.CurrentIndeterminate = true;
                }
            }

            this.NotifyProgressChanged();
        }

        /// <summary>
        /// Tiene le durate lette dall'editor per la mappa corretta di un episodio del Project
        /// </summary>
        /// <param name="record">Record aggiornato</param>
        /// <param name="sourceDurationMs">Durata del Source</param>
        /// <param name="languageDurationMs">Durata del Lang</param>
        /// <param name="sourceTailToleranceMs">Durata dell'ultimo fotogramma del Source</param>
        private void HandleEditMapApplied(FileProcessingRecord record, double sourceDurationMs, double languageDurationMs, double sourceTailToleranceMs)
        {
            lock (this.StateLock)
            {
                if (!this._remuxTaken || this._project == null)
                    return;
                ProjectElement element = this._project.Elements.Find(item => string.Equals(item.SourcePath, record.SourceFilePath, StringComparison.Ordinal) &&
                    string.Equals(MatchOf(item, this._remuxLaneId).LangPath, record.LangFilePath, StringComparison.Ordinal));
                if (element != null)
                    this._editMapDurations[element.Id] = (sourceDurationMs, languageDurationMs, sourceTailToleranceMs);
            }
        }

        /// <summary>
        /// Stato del giro a riposo dagli stati degli episodi: attende l'utente finché c'è da analizzare o da muxare e alla fermata dopo
        /// l'analisi, poi finito, con episodi fermi se ne restano. Da chiamare sotto StateLock
        /// </summary>
        /// <param name="project">Project</param>
        /// <returns>Stato del giro</returns>
        private ProjectRunState IdleRunState(Project project)
        {
            if (project.RunState == ProjectRunState.NotStarted)
                return ProjectRunState.NotStarted;
            ProjectLane lane = project.Lanes[0];
            bool work = false;
            bool stuck = false;
            foreach (ProjectElement element in project.Elements.Where(item => item.Included))
            {
                ProjectStepStatus status = StateOf(element, lane.Id, ProjectStepKind.Remux).Status;
                work |= status == ProjectStepStatus.Pending || status == ProjectStepStatus.Running || status == ProjectStepStatus.Analyzed;
                stuck |= status == ProjectStepStatus.Error || status == ProjectStepStatus.WaitingForUser;
            }

            // Prima del mux la fermata dopo l'analisi attende sempre «Prosegui», anche con tutti gli episodi fermi
            return work || (stuck && project.RunPhase == ProjectRunPhase.Analysis) ? ProjectRunState.WaitingForUser
                : stuck ? ProjectRunState.FinishedWithStuck : ProjectRunState.Finished;
        }

        /// <summary>
        /// Salva lo stato del giro e lo mostra nella barra d'avanzamento; da chiamare sotto StateLock
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="state">Stato del giro</param>
        private void SaveRunState(Project project, ProjectRunState state)
        {
            project.RunState = state;
            this.ProgressState.IdleStatus = RunStateLabel(state);
            this._store.Save(project);
        }

        /// <summary>
        /// Salva la fase del giro
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="phase">Fase</param>
        private void SavePhase(Project project, ProjectRunPhase phase)
        {
            lock (this.StateLock)
            {
                project.RunPhase = phase;
                this._store.Save(project);
            }
        }

        /// <summary>
        /// Episodi spuntati e non esclusi con il file Lang, in uno stato del remux
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <param name="status">Stato</param>
        /// <returns>Episodi nell'ordine dell'elenco</returns>
        private List<ProjectElement> ElementsIn(Project project, ProjectLane lane, ProjectStepStatus status)
        {
            lock (this.StateLock)
            {
                return project.Elements.Where(element => element.Included && MatchOf(element, lane.Id).LangPath.Length > 0 &&
                    StateOf(element, lane.Id, ProjectStepKind.Remux).Status == status).ToList();
            }
        }

        /// <summary>
        /// Episodi fermi nel remux: in errore o in attesa dell'utente
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <returns>Episodi nell'ordine dell'elenco</returns>
        private List<ProjectElement> StuckElements(Project project, ProjectLane lane)
        {
            lock (this.StateLock)
            {
                return project.Elements.Where(element => element.Included && StateOf(element, lane.Id, ProjectStepKind.Remux).Status is
                    ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser).ToList();
            }
        }

        /// <summary>
        /// Fermata dopo l'analisi: log e toast con gli episodi che attendono e il loro motivo
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <param name="stuck">Episodi fermi</param>
        private void NotifyWaiting(Project project, ProjectLane lane, List<ProjectElement> stuck)
        {
            string detail;
            lock (this.StateLock)
            {
                detail = stuck.Count == 0
                    ? AppText.Count(TEXT_PREFIX + ".waitingAnalyzed", this.ElementsIn(project, lane, ProjectStepStatus.Analyzed).Count)
                    : string.Join(" · ", stuck.Select(element => AppText.F(StateOf(element, lane.Id, ProjectStepKind.Remux).Status == ProjectStepStatus.WaitingForUser &&
                        MatchOf(element, lane.Id).LangPath.Length > 0 ? TEXT_PREFIX + ".waitingEditMap" : TEXT_PREFIX + ".waitingReason",
                        this.ElementLabel(element), StateOf(element, lane.Id, ProjectStepKind.Remux).Reason)));
            }

            this.AppendLog(AppText.T(TEXT_PREFIX + ".run.WaitingForUser"));
            this.RunNotice?.Invoke(AppText.T(TEXT_PREFIX + ".run.WaitingForUser"), detail);
        }

        /// <summary>
        /// Fine del giro: log e, con episodi fermi, toast che li elenca
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <param name="state">Stato del giro alla fine</param>
        private void NotifyEnd(Project project, ProjectLane lane, ProjectRunState state)
        {
            string stuck;
            int done;
            int excluded;
            lock (this.StateLock)
            {
                stuck = string.Join(", ", this.StuckElements(project, lane).Select(this.ElementLabel));
                done = this.ElementsIn(project, lane, ProjectStepStatus.Done).Count;
                excluded = project.Elements.Count(element => element.Included && IsExcluded(element, lane));
            }

            if (state == ProjectRunState.FinishedWithStuck)
            {
                this.AppendLog(AppText.F(TEXT_PREFIX + ".finishedStuck", stuck));
                this.RunNotice?.Invoke(AppText.T(TEXT_PREFIX + ".finishedStuckTitle"), stuck);
            }
            else if (state == ProjectRunState.Finished)
            {
                this.AppendLog(AppText.F(TEXT_PREFIX + ".finished", done, excluded));
            }
            else
            {
                this.NotifyWaiting(project, lane, this.StuckElements(project, lane));
            }
        }

        /// <summary>
        /// Cambia lo stato di un episodio in uno step della corsia; da chiamare sotto StateLock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="laneId">Corsia</param>
        /// <param name="status">Stato</param>
        /// <param name="reason">Motivo</param>
        private static void SetState(ProjectElement element, string laneId, ProjectStepStatus status, string reason)
        {
            ProjectStepState state = StateOf(element, laneId, ProjectStepKind.Remux);
            state.Status = status;
            state.Reason = reason;
            state.UpdatedAt = DateTimeOffset.Now;
        }

        /// <summary>
        /// True se l'episodio è escluso dal giro
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <returns>True se escluso</returns>
        private static bool IsExcluded(ProjectElement element, ProjectLane lane)
        {
            return StateOf(element, lane.Id, ProjectStepKind.Remux).Status == ProjectStepStatus.Excluded;
        }

        /// <summary>
        /// Indice del record di un episodio nella card Remux, per identità: episodio, Source e Lang
        /// </summary>
        /// <param name="merge">Card Remux</param>
        /// <param name="element">Episodio</param>
        /// <param name="langPath">File Lang dell'episodio</param>
        /// <returns>Indice del record, -1 se non c'è</returns>
        private static int RecordIndexOf(MergeOrchestrator merge, ProjectElement element, string langPath)
        {
            string episode = string.IsNullOrEmpty(element.EpisodeId) ? Path.GetFileName(element.SourcePath) : element.EpisodeId;
            return langPath.Length == 0 ? -1 : merge.FindRecordIndex(episode, element.SourcePath, langPath);
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// True se la card Remux mostra il lavoro del Project aperto: Scansiona, Svuota e il passo File del wizard restano spenti
        /// </summary>
        public bool OwnsRemux
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._project != null && this._remuxTaken;
                }
            }
        }

        /// <summary>
        /// Corsia di cui la card Remux mostra il lavoro, vuota se la card non è del Project
        /// </summary>
        public string RemuxLaneId
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._remuxTaken ? this._remuxLaneId : "";
                }
            }
        }

        /// <summary>
        /// True se la card Remux ha episodi caricati che non sono del Project: il giro li sostituisce
        /// </summary>
        public bool RemuxCardInUse
        {
            get { return !this.OwnsRemux && this._merge.ScannedFileCount > 0; }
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
