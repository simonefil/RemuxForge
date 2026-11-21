using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Media;
using RemuxForge.Core.Media.Mkv;
using RemuxForge.Core.MediaCatalog;
using RemuxForge.Core.Metadata;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using RemuxForge.Core.Rename;
using RemuxForge.Core.Toolbox.Common;
using RemuxForge.Core.Toolbox.Projects;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using RemuxForge.Core.Toolbox.TrackExtraction;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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

        /// <summary>
        /// Corsia degli stati degli step in fondo, che lavorano sul risultato e non su una corsia
        /// </summary>
        private const string FINAL_LANE_ID = "";

        /// <summary>
        /// Cartella di lavoro dentro la cartella del Project, con una sottocartella per episodio per i file intermedi
        /// </summary>
        private const string WORK_FOLDER = "work";

        /// <summary>
        /// Prefisso della cartella dentro la destinazione con i video intermedi delle corsie prima dell'ultima, seguito
        /// dall'identificativo del Project
        /// </summary>
        private const string INTERMEDIATE_FOLDER_PREFIX = "remuxforge-";

        #endregion

        #region Tipi

        /// <summary>
        /// Modo in cui parte il giro
        /// </summary>
        private enum RunMode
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
        /// Scaricatore delle copertine del catalogo
        /// </summary>
        private readonly MediaCatalogImageDownloader _downloader;

        /// <summary>
        /// Card Rinomina, che il Project apre sui nomi dei suoi file
        /// </summary>
        private readonly RenameOrchestrator _rename;

        /// <summary>
        /// Card Estrazione, che il Project apre sui video di una corsia
        /// </summary>
        private readonly TrackExtractionOrchestrator _extraction;

        /// <summary>
        /// Card Traduzione
        /// </summary>
        private readonly SubtitleTranslationOrchestrator _translation;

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
        /// Lavoro del remux delle altre corsie, staccato dalla card con le sue analisi finché la corsia non torna nella card
        /// </summary>
        private readonly Dictionary<string, RemuxWork> _remuxWorks;

        /// <summary>
        /// Episodi di una corsia (chiave di WorkKey) il cui lavoro a mano salvato non è ancora stato rimesso nella card Remux: il loro
        /// stato nella card non lo sostituisce
        /// </summary>
        private readonly HashSet<string> _unrestored;

        /// <summary>
        /// Episodi di una corsia (chiave di WorkKey) interrotti da uno stop: tornano al punto di prima e l'errore che lo stop lascia
        /// nella card non li sostituisce finché un'azione li riprende
        /// </summary>
        private readonly HashSet<string> _interrupted;

        /// <summary>
        /// Durate lette dall'editor per la mappa corretta di ogni episodio di una corsia (chiave di WorkKey)
        /// </summary>
        private readonly Dictionary<string, (double Source, double Language, double Tail)> _editMapDurations;

        /// <summary>
        /// Corsie il cui lavoro di traduzione ha il glossario da approvare: «Prosegui» resta spento finché ce n'è una
        /// </summary>
        private readonly HashSet<string> _pendingGlossaries;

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
        /// <param name="downloader">Scaricatore delle copertine del catalogo</param>
        /// <param name="rename">Card Rinomina</param>
        /// <param name="extraction">Card Estrazione</param>
        /// <param name="translation">Card Traduzione</param>
        public ProjectOrchestrator(ProjectStore store, MergeOrchestrator merge, MediaCatalogImageDownloader downloader, RenameOrchestrator rename,
            TrackExtractionOrchestrator extraction, SubtitleTranslationOrchestrator translation) : base(TEXT_PREFIX)
        {
            this._store = store;
            this._merge = merge;
            this._downloader = downloader;
            this._rename = rename;
            this._extraction = extraction;
            this._translation = translation;
            this._pendingGlossaries = new HashSet<string>(StringComparer.Ordinal);
            this._project = null;
            this._langFiles = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            this._previews = new Dictionary<string, (RemuxPreviewRequest Request, RemuxPreviewSnapshot Snapshot)>(StringComparer.Ordinal);
            this._remuxTaken = false;
            this._remuxLaneId = "";
            this._remuxWorks = new Dictionary<string, RemuxWork>(StringComparer.Ordinal);
            this._unrestored = new HashSet<string>(StringComparer.Ordinal);
            this._interrupted = new HashSet<string>(StringComparer.Ordinal);
            this._editMapDurations = new Dictionary<string, (double Source, double Language, double Tail)>(StringComparer.Ordinal);
            this._merge.OnRecordsChanged += this.HandleRemuxRecordsChanged;
            this._merge.OnProgressChanged += this.HandleRemuxProgressChanged;
            this._merge.EditMapApplied += this.HandleEditMapApplied;
            this._translation.OnRecordsChanged += this.SyncTranslation;
            this._translation.OnProgressChanged += this.HandleTranslationProgressChanged;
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
            Project closed;
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return;
                closed = this._project;
                release = this.ResetOpenState(this._store.Create());
            }

            this.ReleaseRemuxCard(release);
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

            bool release;
            Project closed;
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return AppText.T(TEXT_PREFIX + ".busy");
                closed = this._project;
                release = this.ResetOpenState(project);
                foreach (ProjectLane lane in project.Lanes)
                    this.ReadLangFiles(lane);
            }

            this.ReleaseRemuxCard(release);
            this.ReleaseTranslationCard(closed);
            this.AppendLog(AppText.F(TEXT_PREFIX + ".opened", DisplayName(project)));
            // Un Project con un giro riprende la card Remux: le analisi non muxate si ricalcolano e il lavoro a mano torna al suo posto
            if (project.RunState != ProjectRunState.NotStarted)
                this.TryRunExclusive(() => this.ExecuteRun(project, RunMode.Resume));
            this.NotifyRecordsChanged();
            return "";
        }

        /// <summary>
        /// Chiude il Project aperto e torna all'elenco
        /// </summary>
        public void CloseProject()
        {
            bool release;
            Project closed;
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return;
                closed = this._project;
                release = this.ResetOpenState(null);
            }

            this.ReleaseRemuxCard(release);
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
            if (this.IsBusy)
                return false;
            foreach (ProjectTranslationConfiguration translation in StepLanes(project).SelectMany(lane => lane.Translations).Where(item => item.TaskId.Length > 0))
            {
                if (!this._translation.DeleteOwnedTask(translation.TaskId, project.Id))
                    return false;
            }

            bool release = false;
            Project closed = null;
            lock (this.StateLock)
            {
                if (this.BusyState)
                    return false;
                if (this._project != null && this._project.Id == project.Id)
                {
                    closed = this._project;
                    release = this.ResetOpenState(null);
                }
                this._store.Delete(project.Id);
            }

            // I video intermedi delle corsie stanno nella destinazione, nella cartella del Project e in nient'altro
            string intermediates = IntermediateRoot(project);
            try
            {
                if (intermediates.Length > 0 && Directory.Exists(intermediates))
                    Directory.Delete(intermediates, true);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException))
                    throw;
                this.AppendLog(AppText.F(TEXT_PREFIX + ".intermediatesKept", intermediates, ex.Message));
            }

            this.ReleaseRemuxCard(release);
            this.ReleaseTranslationCard(closed);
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
                ProjectLane lane = StepLanes(project).Find(item => item.Id == laneId);
                if (lane == null || project.RunState != ProjectRunState.NotStarted)
                    return;
                lane.LangPath = (path ?? "").Trim();
                this.ReadLangFiles(lane);
            });
        }

        /// <summary>
        /// Aggiunge una corsia Lang in fondo alla catena, prima dell'avvio del giro
        /// </summary>
        public void AddLane()
        {
            this.Change(project =>
            {
                if (project.RunState == ProjectRunState.NotStarted)
                    project.Lanes.Add(new ProjectLane { Id = Guid.NewGuid().ToString("N") });
            });
        }

        /// <summary>
        /// Sposta una corsia Lang di un posto nella catena, prima dell'avvio del giro
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="offset">-1 per salire, 1 per scendere</param>
        public void MoveLane(string laneId, int offset)
        {
            this.Change(project =>
            {
                int index = project.Lanes.FindIndex(item => item.Id == laneId);
                int target = index + offset;
                if (index < 0 || target < 0 || target >= project.Lanes.Count || project.RunState != ProjectRunState.NotStarted)
                    return;
                (project.Lanes[index], project.Lanes[target]) = (project.Lanes[target], project.Lanes[index]);
            });
        }

        /// <summary>
        /// Toglie una corsia Lang con i suoi abbinamenti e i suoi step, prima dell'avvio del giro; senza corsie Lang il remux è quello del
        /// solo Source
        /// </summary>
        /// <param name="laneId">Corsia</param>
        public void RemoveLane(string laneId)
        {
            string label = "";
            this.Change(project =>
            {
                ProjectLane lane = StepLanes(project).Find(item => item.Id == laneId);
                if (lane == null || project.RunState != ProjectRunState.NotStarted)
                    return;
                label = this.LaneLabel(lane);
                project.Lanes.Remove(lane);
                foreach (ProjectElement element in project.Elements)
                {
                    element.Matches.RemoveAll(match => match.LaneId == laneId);
                    element.States.RemoveAll(state => state.LaneId == laneId);
                    element.Artifacts.RemoveAll(artifact => artifact.LaneId == laneId);
                    element.RemuxWork.RemoveAll(work => work.LaneId == laneId);
                }
                this._langFiles.Remove(laneId);
                this._previews.Remove(laneId);
            });

            if (label.Length > 0)
                this.AppendLog(AppText.F(TEXT_PREFIX + ".laneRemoved", label));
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
            ProjectLane lane = (project == null ? null : StepLanes(project).Find(item => item.Id == laneId));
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
            options.DestinationFolder = LaneDestination(project, lane);
            options.Overwrite = false;
            options.ExternalSubtitleFolder = "";
            // I sottotitoli tradotti dagli step li dà il Project, episodio per episodio: quelli della corsia e, nel primo remux, quelli
            // tradotti dal Source
            options.ExternalSubtitlesSupplied = lane.Translations.Count > 0 || (lane == RemuxLanes(project)[0] && project.SourceLane.Translations.Count > 0);
            options.ExplicitPairs = this.PairsOf(project, lane.Id);
            options.MkvMergePath = current.MkvMergePath;
            options.DryRun = current.DryRun;
            options.FrameSyncDiagnostics = current.FrameSyncDiagnostics;
            options.DeepAnalysisDiagnostics = current.DeepAnalysisDiagnostics;
            ConstrainLane(project, lane, options);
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
        /// Legge le tracce di una corsia con la configurazione del remux salvata quando in questa apertura manca una lettura che valga:
        /// servono alle tracce previste dei file che il Project creerà
        /// </summary>
        /// <param name="laneId">Corsia</param>
        public async Task ReadPreviewAsync(string laneId)
        {
            ProjectLane lane = (this.CurrentProject == null ? null : StepLanes(this.CurrentProject).Find(item => item.Id == laneId));
            if (lane?.Remux == null)
                return;
            Options options = this.BuildRemuxOptions(laneId);
            if (this.PreviewFor(laneId, options) != null)
                return;

            RemuxPreviewRequest request = RemuxPreviewRequest.FromOptions(options);
            RemuxPreviewSnapshot snapshot = await new RemuxConfigurationPreviewService(this._merge.CurrentOptions.MkvMergePath).PreviewAsync(request);
            lock (this.StateLock)
            {
                this._previews[laneId] = (request, snapshot);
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
            Project changed = null;
            ProjectLane saved = null;
            this.Change(project =>
            {
                ProjectLane lane = StepLanes(project).Find(item => item.Id == laneId);
                if (lane == null)
                    return;
                ConstrainLane(project, lane, configuration.Options);
                lane.Remux = configuration;
                label = this.LaneLabel(lane);
                changed = project;
                saved = lane;
                if (draft.HasCurrentSnapshot)
                    this._previews[lane.Id] = (draft.SnapshotRequest, draft.Snapshot);
            });

            this.AppendLog(AppText.F(TEXT_PREFIX + ".remuxSaved", label));
            // La card Remux che ha il lavoro della corsia lo ricalcola con le classi di cambio di sempre
            if (saved != null && this.ShowRemuxLane(laneId))
            {
                ConstrainLane(changed, saved, draft.Options);
                return await this._merge.ApplyConfigurationAsync(draft);
            }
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
            if (lane.Id == Project.SOURCE_LANE_ID)
                return "Source";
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
            return this.BeginRun(RunMode.Start);
        }

        /// <summary>
        /// Prosegue dalla fermata: finisce le analisi rimaste, oppure manda al mux gli episodi analizzati; quelli in errore restano fermi
        /// </summary>
        /// <returns>Motivo per cui il giro non riparte, vuoto se è ripartito</returns>
        public string Proceed()
        {
            return this.BeginRun(RunMode.Proceed);
        }

        /// <summary>
        /// Rifà il remux di un solo episodio fermo: il mux se l'analisi c'è, altrimenti l'analisi
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="laneId">Corsia</param>
        /// <returns>Motivo per cui non parte, vuoto se è partito</returns>
        public string RetryRemux(string elementId, string laneId)
        {
            Project project = this.CurrentProject;
            if (project == null || !this.OwnsRemux)
                return AppText.T(TEXT_PREFIX + ".noProject");
            bool started = this.TryRunExclusive(() => this.RunRetry(project, elementId, laneId, ProjectStepKind.Remux));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// Esclude un episodio dal giro: i suoi step restano fermi e non contano più per la fine del Project; il loro stato si conserva
        /// per quando l'episodio torna nel giro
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
                if (!IsExcluded(element, ResultLane(this._project)))
                    element.StatesBeforeExclusion = element.States.ConvertAll(state => new ProjectStepState
                    {
                        LaneId = state.LaneId,
                        Step = state.Step,
                        StepId = state.StepId,
                        Status = state.Status,
                        Reason = state.Reason,
                        UpdatedAt = state.UpdatedAt
                    });
                foreach (ProjectLane lane in StepLanes(this._project))
                {
                    SetState(element, lane.Id, ProjectStepKind.Remux, ProjectStepStatus.Excluded, "");
                    foreach (ProjectExtractionConfiguration extraction in lane.Extractions)
                        SetState(element, lane.Id, ProjectStepKind.Extraction, ProjectStepStatus.Excluded, "", extraction.Id);
                    foreach (ProjectTranslationConfiguration translation in lane.Translations)
                        SetState(element, lane.Id, ProjectStepKind.Translation, ProjectStepStatus.Excluded, "", translation.Id);
                }
                foreach (ProjectFinalStep step in this._project.FinalSteps)
                    SetState(element, FINAL_LANE_ID, step.Kind, ProjectStepStatus.Excluded, "");
                label = this.ElementLabel(element);
                this.SaveRunState(this._project, this.IdleRunState(this._project));
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".excluded", label));
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Riporta nel giro un episodio escluso dal punto in cui era: gli step fatti restano fatti, gli altri tornano allo stato che
        /// avevano. Una traduzione il cui lavoro è nato senza il suo file non può riprenderlo e attende la scelta prima del mux
        /// </summary>
        /// <param name="elementId">Episodio</param>
        public void IncludeElement(string elementId)
        {
            string label = "";
            Project project = this.CurrentProject;
            // I lavori di traduzione si leggono prima di prendere il lock del Project
            List<TranslationTask> tasks = project != null && StepLanes(project).Exists(lane => lane.Translations.Exists(translation => translation.TaskId.Length > 0))
                ? this._translation.ListTasks() : new List<TranslationTask>();
            lock (this.StateLock)
            {
                ProjectElement element = this._project?.Elements.Find(item => item.Id == elementId);
                if (element == null || this.BusyState || !IsExcluded(element, ResultLane(this._project)))
                    return;
                foreach (ProjectStepState state in element.States.Where(item => item.Status == ProjectStepStatus.Excluded).ToList())
                {
                    ProjectStepState before = element.StatesBeforeExclusion.Find(item => item.LaneId == state.LaneId && item.Step == state.Step && item.StepId == state.StepId);
                    SetState(element, state.LaneId, state.Step, before?.Status ?? ProjectStepStatus.Pending, before?.Reason ?? "", state.StepId);
                }
                element.StatesBeforeExclusion.Clear();
                foreach (ProjectLane lane in StepLanes(this._project))
                {
                    foreach (ProjectTranslationConfiguration translation in lane.Translations.Where(item => item.TaskId.Length > 0))
                    {
                        TranslationTask task = tasks.Find(item => item.Id == translation.TaskId);
                        ProjectArtifact source = TranslationSourceOf(element, lane, translation);
                        // Senza file Lang l'episodio resta fuori dal lavoro come all'avvio e aspetta il suo file
                        if (task != null && MatchOf(element, lane.Id).LangPath.Length > 0 &&
                            TranslationState(element, lane, translation).Status is ProjectStepStatus.Pending or ProjectStepStatus.WaitingForUser &&
                            (source == null || !task.Files.Exists(file => file.Path == source.Path)))
                            SetState(element, lane.Id, ProjectStepKind.Translation, ProjectStepStatus.Error, AppText.T(TEXT_PREFIX + ".translationFileExcluded"), translation.Id);
                    }
                }
                label = this.ElementLabel(element);
                this.SaveRunState(this._project, this.IdleRunState(this._project));
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".included", label));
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
        /// Accende o spegne uno step in fondo
        /// </summary>
        /// <param name="kind">Step</param>
        /// <param name="enabled">True per eseguirlo</param>
        public void SetFinalStepEnabled(ProjectStepKind kind, bool enabled)
        {
            this.Change(project =>
            {
                ProjectFinalStep step = project.FinalSteps.Find(item => item.Kind == kind);
                if (step == null)
                    return;
                step.Enabled = enabled;
                // A giro avviato uno step acceso è lavoro da fare con «Prosegui», uno spento non ferma più nessuno
                if (project.RunState != ProjectRunState.NotStarted && project.RunState != ProjectRunState.Stopped)
                    project.RunState = this.IdleRunState(project);
                this.ProgressState.IdleStatus = RunStateLabel(project.RunState);
            });
        }

        /// <summary>
        /// Ordine di catalogo e preset: per default il catalogo prima, così le regole del preset vedono i suoi tag
        /// </summary>
        /// <param name="presetFirst">True per il preset prima del catalogo</param>
        public void SetPresetFirst(bool presetFirst)
        {
            this.Change(project =>
            {
                ProjectFinalStep catalog = project.FinalSteps.Find(item => item.Kind == ProjectStepKind.Catalog);
                ProjectFinalStep preset = project.FinalSteps.Find(item => item.Kind == ProjectStepKind.Preset);
                if (catalog == null || preset == null || (project.FinalSteps.IndexOf(preset) < project.FinalSteps.IndexOf(catalog)) == presetFirst)
                    return;
                int first = Math.Min(project.FinalSteps.IndexOf(catalog), project.FinalSteps.IndexOf(preset));
                int second = Math.Max(project.FinalSteps.IndexOf(catalog), project.FinalSteps.IndexOf(preset));
                (project.FinalSteps[first], project.FinalSteps[second]) = (project.FinalSteps[second], project.FinalSteps[first]);
            });
        }

        /// <summary>
        /// Episodi del Project per l'abbinamento al catalogo: percorso del Source e identità, spuntati e non esclusi, nell'ordine
        /// dell'elenco
        /// </summary>
        /// <returns>Percorso e identità di ogni episodio</returns>
        public List<KeyValuePair<string, string>> CatalogElements()
        {
            lock (this.StateLock)
            {
                if (this._project == null)
                    return new List<KeyValuePair<string, string>>();
                return this._project.Elements.Where(item => item.Included && !IsExcluded(item, ResultLane(this._project)))
                    .Select(element => new KeyValuePair<string, string>(element.SourcePath, element.Id)).ToList();
            }
        }

        /// <summary>
        /// Salva l'abbinamento unico al catalogo; gli episodi fermi nel catalogo tornano in attesa
        /// </summary>
        /// <param name="match">Abbinamento dal dialog</param>
        public void SaveCatalog(ProjectCatalogMatch match)
        {
            int matched = 0;
            int total = 0;
            this.Change(project =>
            {
                project.Catalog = match;
                foreach (ProjectElement element in project.Elements.Where(item => item.Included && !IsExcluded(item, ResultLane(project))))
                {
                    total++;
                    if (match.IsMatched(element.Id))
                        matched++;
                    if (StateOf(element, FINAL_LANE_ID, ProjectStepKind.Catalog).Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser)
                        SetState(element, FINAL_LANE_ID, ProjectStepKind.Catalog, ProjectStepStatus.Pending, "");
                }
                if (project.RunState != ProjectRunState.NotStarted)
                    project.RunState = this.IdleRunState(project);
                this.ProgressState.IdleStatus = RunStateLabel(project.RunState);
            });

            this.AppendLog(AppText.F(TEXT_PREFIX + ".catalogSaved", matched, total));
        }

        /// <summary>
        /// Salva il preset dei metadati con una sua copia nella cartella del Project, che il giro usa; gli episodi fermi nel preset tornano
        /// in attesa
        /// </summary>
        /// <param name="presetPath">Preset scelto</param>
        /// <param name="name">Nome del preset</param>
        /// <returns>Motivo per cui non è salvato, vuoto se salvato</returns>
        public string SavePreset(string presetPath, string name)
        {
            Project project = this.CurrentProject;
            if (project == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            if (this.IsBusy)
                return AppText.T(TEXT_PREFIX + ".busy");
            try
            {
                string folder = this._store.GetFolder(project.Id);
                Directory.CreateDirectory(folder);
                File.Copy(presetPath, Path.Combine(folder, ProjectPresetConfiguration.COPY_FILE), true);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException))
                    throw;
                return ex.Message;
            }

            this.Change(item =>
            {
                item.Preset = new ProjectPresetConfiguration { Name = name, SourcePath = presetPath };
                foreach (ProjectElement element in item.Elements.Where(element => element.Included))
                {
                    if (StateOf(element, FINAL_LANE_ID, ProjectStepKind.Preset).Status == ProjectStepStatus.Error)
                        SetState(element, FINAL_LANE_ID, ProjectStepKind.Preset, ProjectStepStatus.Pending, "");
                }
                if (item.RunState != ProjectRunState.NotStarted)
                    item.RunState = this.IdleRunState(item);
                this.ProgressState.IdleStatus = RunStateLabel(item.RunState);
            });
            this.AppendLog(AppText.F(TEXT_PREFIX + ".presetSaved", name));
            return "";
        }

        /// <summary>
        /// Salva la pila del tool Rinomina, senza i valori del catalogo; gli episodi fermi nella rinomina tornano in attesa
        /// </summary>
        /// <param name="methods">Pila del tool</param>
        public void SaveRename(List<RenameMethod> methods)
        {
            this.Change(project =>
            {
                project.Rename = ProjectRenameConfiguration.FromMethods(methods);
                foreach (ProjectElement element in project.Elements.Where(item => item.Included))
                {
                    if (StateOf(element, FINAL_LANE_ID, ProjectStepKind.Rename).Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser)
                        SetState(element, FINAL_LANE_ID, ProjectStepKind.Rename, ProjectStepStatus.Pending, "");
                }
                if (project.RunState != ProjectRunState.NotStarted)
                    project.RunState = this.IdleRunState(project);
                this.ProgressState.IdleStatus = RunStateLabel(project.RunState);
            });
            this.AppendLog(AppText.T(TEXT_PREFIX + ".renameSaved"));
        }

        /// <summary>
        /// Apre la card Rinomina sui file del Project: il nome che il remux dà a ogni episodio, il Risultato se esiste già e la pila
        /// salvata con l'abbinamento unico del Project
        /// </summary>
        /// <param name="elementId">Episodio su cui la card si apre, vuoto per la configurazione</param>
        public void LoadRenameCard(string elementId)
        {
            List<(string Planned, string Current)> files = new List<(string Planned, string Current)>();
            string focus = "";
            string title;
            Dictionary<string, Dictionary<string, string>> values;
            List<RenameMethod> methods;
            string log;
            lock (this.StateLock)
            {
                Project project = this._project;
                if (project == null)
                    return;
                ProjectLane lane = ResultLane(project);
                List<ProjectElement> elements = project.Elements.Where(item => item.Included && !IsExcluded(item, lane)).ToList();
                foreach (ProjectElement element in elements)
                {
                    string planned = PlannedPath(project, element);
                    files.Add((planned, ExistingResultPath(element, lane)));
                    if (element.Id == elementId)
                        focus = planned;
                }
                title = project.Catalog?.Title ?? "";
                values = RenameCatalogValues(project, elements);
                methods = project.Rename?.ToMethods(title, values) ?? new List<RenameMethod>();
                ProjectElement focused = elements.Find(item => item.Id == elementId);
                log = focused != null ? AppText.F(TEXT_PREFIX + ".renameOpened", DisplayName(project), this.ElementLabel(focused))
                    : AppText.F(TEXT_PREFIX + ".renameFiles", DisplayName(project), files.Count);
            }

            this._rename.LoadProjectFiles(files, methods, title, values, focus, log);
        }

        /// <summary>
        /// Salva un'estrazione di una corsia dalla card Estrazione: la scelta e le tracce che prende nei video letti. Gli episodi fermi
        /// in quell'estrazione tornano in attesa
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="stepId">Estrazione da cambiare, vuoto per aggiungerne una</param>
        /// <param name="settings">Scelta della card</param>
        /// <param name="videos">Video letti dalla card con le loro tracce</param>
        /// <returns>Estrazione salvata, vuoto se la corsia non c'è più</returns>
        public string SaveExtraction(string laneId, string stepId, TrackExtractionSettings settings, List<(string Path, List<ExtractableTrack> Tracks)> videos)
        {
            string label = "";
            string savedId = "";
            this.Change(project =>
            {
                ProjectLane lane = StepLanes(project).Find(item => item.Id == laneId);
                if (lane == null)
                    return;
                ProjectExtractionConfiguration saved = ProjectExtractionConfiguration.Create(settings, videos);
                int index = lane.Extractions.FindIndex(item => item.Id == stepId);
                if (index >= 0)
                {
                    saved.Id = stepId;
                    lane.Extractions[index] = saved;
                }
                else
                {
                    lane.Extractions.Add(saved);
                }
                label = this.LaneLabel(lane);
                savedId = saved.Id;
                foreach (ProjectElement element in project.Elements.Where(item => item.Included && MatchOf(item, lane.Id).LangPath.Length > 0))
                {
                    if (ExtractionState(element, lane, saved).Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser)
                        SetState(element, lane.Id, ProjectStepKind.Extraction, ProjectStepStatus.Pending, "", saved.Id);
                }
                if (project.RunState != ProjectRunState.NotStarted)
                    project.RunState = this.IdleRunState(project);
                this.ProgressState.IdleStatus = RunStateLabel(project.RunState);
            });

            if (label.Length > 0)
                this.AppendLog(AppText.F(TEXT_PREFIX + ".extractionSaved", label));
            return savedId;
        }

        /// <summary>
        /// Toglie un'estrazione da una corsia, solo prima dell'avvio del giro; l'ultima resta finché la corsia traduce
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="stepId">Estrazione</param>
        public void RemoveExtraction(string laneId, string stepId)
        {
            string label = "";
            this.Change(project =>
            {
                ProjectLane lane = StepLanes(project).Find(item => item.Id == laneId);
                if (lane == null || project.RunState != ProjectRunState.NotStarted || (lane.Extractions.Count == 1 && lane.Translations.Count > 0) ||
                    lane.Extractions.RemoveAll(item => item.Id == stepId) == 0)
                    return;
                foreach (ProjectElement element in project.Elements)
                    element.States.RemoveAll(state => state.LaneId == lane.Id && state.Step == ProjectStepKind.Extraction && state.StepId == stepId);
                label = this.LaneLabel(lane);
            });

            if (label.Length > 0)
                this.AppendLog(AppText.F(TEXT_PREFIX + ".extractionRemoved", label));
        }

        /// <summary>
        /// Apre la card Estrazione sui video di una corsia: i file degli episodi spuntati e non esclusi, ciascuno con la sua cartella di
        /// lavoro, e la scelta salvata dell'estrazione
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="stepId">Estrazione, vuoto per una nuova</param>
        public void LoadExtractionCard(string laneId, string stepId)
        {
            List<(string Video, string Folder)> videos = new List<(string Video, string Folder)>();
            TrackExtractionSettings settings;
            string log;
            lock (this.StateLock)
            {
                Project project = this._project;
                ProjectLane lane = (project == null ? null : StepLanes(project).Find(item => item.Id == laneId));
                if (lane == null)
                    return;
                foreach (ProjectElement element in project.Elements.Where(item => item.Included && !IsExcluded(item, lane)))
                {
                    string langPath = MatchOf(element, lane.Id).LangPath;
                    if (langPath.Length > 0)
                        videos.Add((langPath, this.WorkFolder(project, element, lane)));
                }
                settings = lane.Extractions.Find(item => item.Id == stepId)?.Settings;
                log = AppText.F(TEXT_PREFIX + ".extractionFiles", DisplayName(project), videos.Count);
            }

            this._extraction.LoadProjectFiles(videos, settings, log);
        }

        /// <summary>
        /// Stato di un episodio in un'estrazione della corsia
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <param name="extraction">Estrazione</param>
        /// <returns>Stato</returns>
        public static ProjectStepState ExtractionState(ProjectElement element, ProjectLane lane, ProjectExtractionConfiguration extraction)
        {
            return StateOf(element, lane.Id, ProjectStepKind.Extraction, extraction.Id);
        }

        /// <summary>
        /// Salva in una corsia con estrazioni una traduzione impostata dalla card, finché il giro non ne ha creato il lavoro
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="stepId">Traduzione da cambiare, vuoto per aggiungerne una</param>
        /// <param name="settings">Impostazione della card</param>
        /// <returns>Traduzione salvata, vuoto se il suo lavoro è già nato</returns>
        public string SaveTranslation(string laneId, string stepId, TranslationTaskSettings settings)
        {
            string label = "";
            string savedId = "";
            this.Change(project =>
            {
                ProjectLane lane = StepLanes(project).Find(item => item.Id == laneId);
                if (lane == null || lane.Extractions.Count == 0)
                    return;
                ProjectTranslationConfiguration saved = lane.Translations.Find(item => item.Id == stepId);
                if (saved?.TaskId.Length > 0)
                    return;
                if (saved == null)
                {
                    saved = new ProjectTranslationConfiguration { Id = Guid.NewGuid().ToString("N") };
                    lane.Translations.Add(saved);
                }
                saved.Settings = settings;
                savedId = saved.Id;
                label = this.LaneLabel(lane);
            });

            if (label.Length > 0)
                this.AppendLog(AppText.F(TEXT_PREFIX + ".translationSaved", label));
            return savedId;
        }

        /// <summary>
        /// Toglie una traduzione da una corsia, solo prima dell'avvio del giro
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="stepId">Traduzione</param>
        public void RemoveTranslation(string laneId, string stepId)
        {
            string label = "";
            this.Change(project =>
            {
                ProjectLane lane = StepLanes(project).Find(item => item.Id == laneId);
                if (lane == null || project.RunState != ProjectRunState.NotStarted || lane.Translations.RemoveAll(item => item.Id == stepId) == 0)
                    return;
                foreach (ProjectElement element in project.Elements)
                    element.States.RemoveAll(state => state.LaneId == lane.Id && state.Step == ProjectStepKind.Translation && state.StepId == stepId);
                label = this.LaneLabel(lane);
            });

            if (label.Length > 0)
                this.AppendLog(AppText.F(TEXT_PREFIX + ".translationRemoved", label));
        }

        /// <summary>
        /// Apre la card Traduzione sull'impostazione di una traduzione della corsia, senza aprire né creare lavori: come file i sottotitoli
        /// di testo che le estrazioni salvate scriveranno nelle cartelle di lavoro, con i nomi che danno loro le estrazioni. Una traduzione
        /// nuova parte dalla lingua dei sottotitoli estratti verso quella della corsia
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="stepId">Traduzione, vuoto per una nuova</param>
        public void LoadTranslationCard(string laneId, string stepId)
        {
            List<string> planned = new List<string>();
            TranslationTaskSettings settings;
            string log;
            lock (this.StateLock)
            {
                Project project = this._project;
                ProjectLane lane = (project == null ? null : StepLanes(project).Find(item => item.Id == laneId));
                if (lane == null || lane.Extractions.Count == 0)
                    return;
                foreach (ProjectElement element in project.Elements.Where(item => item.Included && !IsExcluded(item, lane)))
                {
                    string langPath = MatchOf(element, lane.Id).LangPath;
                    foreach (ProjectExtractionVideo video in langPath.Length > 0 ? lane.Extractions.Select(item => item.VideoOf(Path.GetFullPath(langPath))).Where(item => item != null) : Enumerable.Empty<ProjectExtractionVideo>())
                    {
                        foreach (ProjectExtractionTrack track in video.Tracks)
                        {
                            TrackExtractionFormat format = TrackExtractionFormat.FromName(track.Format);
                            if (track.Kind == TrackExtractionKind.Subtitles && format != null && !format.IsImage)
                                planned.Add(TrackExtractionService.GetDesiredPath(video.Path, this.WorkFolder(project, element, lane), track.Language, format));
                        }
                    }
                }
                // Una traduzione nuova parte dalla lingua dei sottotitoli estratti, se è una sola
                List<string> subtitleLanguages = lane.Extractions.SelectMany(item => item.Videos).SelectMany(video => video.Tracks)
                    .Where(track => track.Kind == TrackExtractionKind.Subtitles).Select(track => track.Language).Distinct().ToList();
                settings = lane.Translations.Find(item => item.Id == stepId)?.Settings ?? new TranslationTaskSettings
                {
                    Name = DisplayName(project),
                    SourceLanguage = subtitleLanguages.Count == 1 ? subtitleLanguages[0] : "",
                    TargetLanguage = lane.Language
                };
                log = AppText.F(TEXT_PREFIX + ".translationFiles", DisplayName(project), planned.Count);
            }

            this._translation.LoadProjectSettings(settings, planned.Distinct().ToList(), log);
        }

        /// <summary>
        /// Apre nella card Traduzione il lavoro di una traduzione della corsia, per lavorare su un episodio
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="stepId">Traduzione</param>
        public void LoadTranslationTask(string laneId, string stepId)
        {
            ProjectLane lane = (this.CurrentProject == null ? null : StepLanes(this.CurrentProject).Find(item => item.Id == laneId));
            ProjectTranslationConfiguration translation = lane?.Translations.Find(item => item.Id == stepId);
            if (translation != null && this.OpenTranslationTask(translation))
                this.SyncTranslation();
        }

        /// <summary>
        /// File del lavoro di traduzione aperto nella card che traduce il sottotitolo di un episodio
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="laneId">Corsia</param>
        /// <param name="stepId">Traduzione</param>
        /// <returns>Identificativo del file, vuoto se l'episodio non è nel lavoro aperto</returns>
        public string TranslationFileId(string elementId, string laneId, string stepId)
        {
            TranslationTask task = this._translation.CurrentTask;
            lock (this.StateLock)
            {
                ProjectLane lane = (this._project == null ? null : StepLanes(this._project).Find(item => item.Id == laneId));
                ProjectTranslationConfiguration translation = lane?.Translations.Find(item => item.Id == stepId);
                ProjectElement element = this._project?.Elements.Find(item => item.Id == elementId);
                ProjectArtifact source = element != null && translation != null ? TranslationSourceOf(element, lane, translation) : null;
                if (task == null || source == null || task.Id != translation.TaskId)
                    return "";
                return task.Files.Find(file => file.Path == source.Path)?.Id ?? "";
            }
        }

        /// <summary>
        /// Manda al mux senza il sottotitolo tradotto un episodio per cui una traduzione non lo produce
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="laneId">Corsia</param>
        /// <param name="stepId">Traduzione</param>
        /// <returns>Motivo per cui non parte, vuoto se è partito</returns>
        public string ProceedWithoutSubtitle(string elementId, string laneId, string stepId)
        {
            string line;
            lock (this.StateLock)
            {
                ProjectElement element = this._project?.Elements.Find(item => item.Id == elementId);
                ProjectLane lane = (this._project == null ? null : StepLanes(this._project).Find(item => item.Id == laneId));
                ProjectTranslationConfiguration translation = lane?.Translations.Find(item => item.Id == stepId);
                if (element == null || translation == null || !MissingSubtitle(this._project, element, lane, translation))
                    return AppText.T(TEXT_PREFIX + ".noProject");
                if (this.BusyState)
                    return AppText.T(TEXT_PREFIX + ".busy");
                SetState(element, lane.Id, ProjectStepKind.Translation, ProjectStepStatus.Excluded, "", translation.Id);
                this._store.Save(this._project);
                line = AppText.F(TEXT_PREFIX + ".withoutSubtitle", this.ElementLabel(element), translation.Settings.TargetLanguage);
            }

            this.AppendLog(line);
            this.NotifyRecordsChanged();
            // Il sottotitolo tradotto dal Source entra nel primo remux
            return this.RetryRemux(elementId, laneId == Project.SOURCE_LANE_ID ? RemuxLanes(this.CurrentProject)[0].Id : laneId);
        }

        /// <summary>
        /// Rifà le estrazioni della corsia di un episodio a cui manca il sottotitolo da tradurre; un lavoro di traduzione già nato non lo
        /// riceve più
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="laneId">Corsia</param>
        /// <returns>Motivo per cui non parte, vuoto se è partito</returns>
        public string RetryExtraction(string elementId, string laneId)
        {
            Project project = this.CurrentProject;
            if (project == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            bool started = this.TryRunExclusive(() => this.RunRetry(project, elementId, laneId, ProjectStepKind.Extraction));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// Stato di un episodio in una traduzione della corsia
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <param name="translation">Traduzione</param>
        /// <returns>Stato</returns>
        public static ProjectStepState TranslationState(ProjectElement element, ProjectLane lane, ProjectTranslationConfiguration translation)
        {
            return StateOf(element, lane.Id, ProjectStepKind.Translation, translation.Id);
        }

        /// <summary>
        /// True se l'episodio aspetta la scelta sul sottotitolo tradotto che una traduzione non produce: estrazione fallita, nessun
        /// sottotitolo da tradurre o file tolto dal lavoro, finché l'utente non lo manda al mux senza. Il sottotitolo tradotto dal Source
        /// lo aspetta il primo remux
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <param name="translation">Traduzione</param>
        /// <returns>True se attende la scelta</returns>
        public static bool MissingSubtitle(Project project, ProjectElement element, ProjectLane lane, ProjectTranslationConfiguration translation)
        {
            string remuxLaneId = lane == project.SourceLane ? RemuxLanes(project)[0].Id : lane.Id;
            return TranslationState(element, lane, translation).Status == ProjectStepStatus.Error &&
                StateOf(element, remuxLaneId, ProjectStepKind.Remux).Status is not (ProjectStepStatus.Done or ProjectStepStatus.Excluded);
        }

        /// <summary>
        /// Cosa manca, nel piano, perché una traduzione abbia il suo sottotitolo: nessuna traccia di testo nella lingua d'origine fra
        /// quelle che le estrazioni salvate prendono dal video dell'episodio
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <param name="translation">Traduzione</param>
        /// <returns>Testo breve, vuoto se il sottotitolo arriverà o se le estrazioni segnalano già il loro problema</returns>
        public static string TranslationGap(ProjectElement element, ProjectLane lane, ProjectTranslationConfiguration translation)
        {
            string langPath = MatchOf(element, lane.Id).LangPath;
            List<ProjectExtractionTrack> extracted = langPath.Length > 0
                ? lane.Extractions.Select(item => item.VideoOf(Path.GetFullPath(langPath))).Where(video => video != null).SelectMany(video => video.Tracks).ToList()
                : new List<ProjectExtractionTrack>();
            if (extracted.Count == 0)
                return "";
            string source = LanguageValidator.NormalizeToIso6392(translation.Settings.SourceLanguage);
            List<ProjectExtractionTrack> tracks = extracted.FindAll(track => track.Kind == TrackExtractionKind.Subtitles && LanguageValidator.NormalizeToIso6392(track.Language) == source);
            if (tracks.Exists(track => TrackExtractionFormat.FromName(track.Format) is TrackExtractionFormat format && TranslationFilePreparer.TryGetFormat(format.Extension, out _)))
                return "";
            return tracks.Count > 0 ? AppText.F(TEXT_PREFIX + ".translationOnlyFormat", tracks[0].Format) : AppText.F(TEXT_PREFIX + ".translationNoSourceShort", source);
        }

        /// <summary>
        /// Rimette nella card Rinomina l'abbinamento del Project, dopo che è cambiato dalla card
        /// </summary>
        public void RefreshRenameCatalog()
        {
            string title;
            Dictionary<string, Dictionary<string, string>> values;
            lock (this.StateLock)
            {
                Project project = this._project;
                if (project == null)
                    return;
                title = project.Catalog?.Title ?? "";
                values = RenameCatalogValues(project, project.Elements.Where(item => item.Included && !IsExcluded(item, ResultLane(project))).ToList());
            }

            this._rename.SetProjectCatalog(title, values);
        }

        /// <summary>
        /// Rifà uno step in fondo di un episodio fermo, e quelli che lo seguono
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="step">Step in fondo</param>
        /// <returns>Motivo per cui non parte, vuoto se è partito</returns>
        public string RetryFinalStep(string elementId, ProjectStepKind step)
        {
            Project project = this.CurrentProject;
            if (project == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            bool started = this.TryRunExclusive(() => this.RunRetry(project, elementId, FINAL_LANE_ID, step));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// Step in fondo accesi, nell'ordine di esecuzione
        /// </summary>
        /// <param name="project">Project</param>
        /// <returns>Step accesi</returns>
        public static List<ProjectFinalStep> ActiveFinalSteps(Project project)
        {
            return project.FinalSteps.Where(step => step.Enabled).ToList();
        }

        /// <summary>
        /// Episodi del catalogo abbinati a un episodio, come «S01E01 · Titolo»
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Testo, vuoto senza abbinamento</returns>
        public string CatalogLabel(ProjectElement element)
        {
            ProjectCatalogMatch match = this.CurrentProject?.Catalog;
            if (match == null)
                return "";
            if (match.Movie != null)
                return match.MovieElementId == element.Id ? match.Movie.Title : "";

            List<MediaCatalogEpisode> episodes = match.EpisodesOf(element.Id);
            if (episodes.Count == 0)
                return "";
            string code = "S" + episodes[0].SeasonNumber.ToString("00") + "E" + episodes[0].EpisodeNumber.ToString("00") +
                (episodes.Count > 1 ? "-E" + episodes[episodes.Count - 1].EpisodeNumber.ToString("00") : "");
            return code + " · " + string.Join(MediaCatalogPlaceholders.TITLE_SEPARATOR, episodes.Select(episode => episode.Title));
        }

        /// <summary>
        /// Primo step fermo di un episodio: il remux in errore o in attesa; il sottotitolo tradotto che non arriverà, con il motivo
        /// dell'estrazione se è lei che non l'ha prodotto; oppure, a remux fatto, il primo step in fondo acceso che non è finito, se è fermo
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="element">Episodio</param>
        /// <returns>Stato dello step fermo, null se l'episodio non è fermo</returns>
        public static ProjectStepState StuckState(Project project, ProjectElement element)
        {
            // Le corsie nell'ordine della catena: si ferma la prima che non può andare avanti
            List<ProjectLane> remuxLanes = RemuxLanes(project);
            foreach (ProjectLane lane in StepLanes(project))
            {
                ProjectStepState remux = remuxLanes.Contains(lane) ? StateOf(element, lane.Id, ProjectStepKind.Remux) : null;
                if (remux?.Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser)
                    return remux;
                ProjectTranslationConfiguration missing = lane.Translations.Find(translation => MissingSubtitle(project, element, lane, translation));
                if (missing != null)
                    return lane.Extractions.Select(extraction => ExtractionState(element, lane, extraction)).FirstOrDefault(state => state.Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser)
                        ?? TranslationState(element, lane, missing);
            }
            if (StateOf(element, ResultLane(project).Id, ProjectStepKind.Remux).Status != ProjectStepStatus.Done)
                return null;
            foreach (ProjectFinalStep step in ActiveFinalSteps(project))
            {
                ProjectStepState state = StateOf(element, FINAL_LANE_ID, step.Kind);
                if (state.Status is ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings)
                    continue;
                return state.Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser ? state : null;
            }

            return null;
        }

        /// <summary>
        /// Nome di uno step per tabella, log e toast; il remux con la sua corsia
        /// </summary>
        /// <param name="state">Stato dello step</param>
        /// <returns>Nome</returns>
        public string StepName(ProjectStepState state)
        {
            ProjectLane lane = this.CurrentProject == null ? null : StepLanes(this.CurrentProject).Find(item => item.Id == state.LaneId);
            if (state.Step == ProjectStepKind.Translation && lane?.Translations.Find(item => item.Id == state.StepId) is ProjectTranslationConfiguration translation)
                return AppText.T(TEXT_PREFIX + ".stepName.Translation") + " " + translation.Settings.TargetLanguage;
            if (state.Step != ProjectStepKind.Remux)
                return AppText.T(TEXT_PREFIX + ".stepName." + state.Step);
            return AppText.T("web.toolbox.cards.remux.title") + (lane != null ? " " + this.LaneLabel(lane) : "");
        }

        /// <summary>
        /// File che il Project creerà, come righe «Da creare» della card Metadata: percorso nella destinazione e tracce audio e sottotitoli
        /// previste dalla configurazione del remux sull'ultima lettura delle tracce della corsia
        /// </summary>
        /// <returns>Righe, vuoto senza Project</returns>
        public List<MkvMetadataRecord> PlannedMetadataRecords()
        {
            List<MkvMetadataRecord> records = new List<MkvMetadataRecord>();
            Project project = this.CurrentProject;
            if (project == null)
                return records;
            MkvToolsService tools = new MkvToolsService(this._merge.CurrentOptions.MkvMergePath);
            foreach (ProjectElement element in project.Elements.Where(item => item.Included && !IsExcluded(item, ResultLane(project))))
            {
                string relative = this.FinalName(element, ResultLane(project));
                string path = Path.Combine(project.DestinationFolder, relative);
                MkvMetadataRecord record = new MkvMetadataRecord
                {
                    InputFile = path,
                    RelativeFolder = Path.GetDirectoryName(relative) ?? "",
                    Status = MkvMetadataStatus.Planned
                };
                record.FileInfo.FilePath = path;
                record.FileInfo.FileName = Path.GetFileName(path);
                records.Add(record);

                // Tracce della coppia nella lettura di ogni corsia, risolte con la selezione del remux come fa il mux: prima l'audio, poi i
                // sottotitoli; il Source della prima corsia, poi le tracce Lang di una corsia dopo l'altra, che il mux aggiunge in coda
                List<TrackInfo> audio = new List<TrackInfo>();
                List<TrackInfo> subtitles = new List<TrackInfo>();
                foreach (ProjectLane lane in RemuxLanes(project))
                {
                    RemuxPreviewSnapshot snapshot;
                    lock (this.StateLock)
                    {
                        snapshot = this._previews.TryGetValue(lane.Id, out (RemuxPreviewRequest Request, RemuxPreviewSnapshot Snapshot) preview) ? preview.Snapshot : null;
                    }
                    Options options = lane.Remux?.Options;
                    string lang = MatchOf(element, lane.Id).LangPath;
                    string pairKey = snapshot?.Pairs.FirstOrDefault(pair => pair.SourceFilePath == element.SourcePath && pair.LangFilePath == lang)?.PairKey;
                    if (options == null || pairKey == null)
                        continue;
                    string[] langCodecs = options.AudioCodec.Count == 0 ? null
                        : options.AudioCodec.SelectMany(codec => CodecMapping.GetCodecPatterns(codec) ?? Array.Empty<string>()).Distinct().ToArray();
                    string[] sourceCodecs = options.KeepSourceAudioCodec.Count == 0 ? null
                        : options.KeepSourceAudioCodec.SelectMany(codec => CodecMapping.GetCodecPatterns(codec) ?? Array.Empty<string>()).Distinct().ToArray();
                    List<TrackInfo> sourceTracks = snapshot.Groups.Where(group => group.Side == RemuxTrackSide.Source).SelectMany(group => group.Members)
                        .Where(member => member.PairKey == pairKey).Select(member => member.Track).OrderBy(track => track.Id).ToList();
                    List<TrackInfo> langTracks = snapshot.Groups.Where(group => group.Side == RemuxTrackSide.Lang).SelectMany(group => group.Members)
                        .Where(member => member.PairKey == pairKey).Select(member => member.Track).OrderBy(track => track.Id).ToList();
                    FileProcessingRecord pairRecord = new FileProcessingRecord
                    {
                        SourceFilePath = element.SourcePath,
                        LangFilePath = lang,
                        ExplicitTrackSelection = options.ExplicitTrackSelection?.Pairs.Find(pair => pair.PairKey == RemuxPairTrackSelection.CreatePairKey(element.SourcePath, lang))
                    };
                    ResolvedRemuxTracks resolved;
                    try
                    {
                        resolved = PipelineTrackSelectionResolver.Resolve(pairRecord, options, sourceTracks, langTracks, tools, langCodecs, sourceCodecs);
                    }
                    catch (InvalidOperationException)
                    {
                        continue;
                    }
                    if (lane == RemuxLanes(project)[0])
                    {
                        audio.AddRange(sourceTracks.Where(track => resolved.SourceAudioIds.Contains(track.Id)));
                        subtitles.AddRange(sourceTracks.Where(track => resolved.SourceSubIds.Contains(track.Id)));
                    }
                    audio.AddRange(resolved.LangAudioTracks);
                    subtitles.AddRange(resolved.LangSubTracks);
                }

                foreach ((string kind, TrackInfo track) in audio.Select(track => ("audio", track)).Concat(subtitles.Select(track => ("subtitles", track))))
                {
                    int index = record.FileInfo.Tracks.Count(item => item.TrackKind == kind) + 1;
                    record.FileInfo.Tracks.Add(new MkvMetadataTrackInfo
                    {
                        TrackKind = kind,
                        TypeIndex = index,
                        TrackSelector = "track:" + (kind == "audio" ? "a" : "s") + index,
                        Format = track.Codec ?? "",
                        Language = track.Language ?? "",
                        Title = track.Name ?? ""
                    });
                }
            }

            return records;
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
        /// Mette nella card Remux il lavoro di una corsia tenuto da parte, con le sue analisi, e mette da parte quello della corsia che
        /// c'era; a card libera
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <returns>True se la card mostra il lavoro della corsia</returns>
        public bool ShowRemuxLane(string laneId)
        {
            RemuxWork work;
            bool taken;
            string current;
            lock (this.StateLock)
            {
                if (this._project == null)
                    return false;
                if (this._remuxTaken && this._remuxLaneId == laneId)
                    return true;
                if (!this._remuxWorks.TryGetValue(laneId, out work))
                    return false;
                taken = this._remuxTaken;
                current = this._remuxLaneId;
                // Durante lo scambio la card non è del Project: i suoi episodi non si leggono come quelli di una corsia sbagliata
                this._remuxTaken = false;
            }

            RemuxWork detached = taken ? this._merge.DetachWork() : null;
            bool attached = (!taken || detached != null) && this._merge.AttachWork(work);
            lock (this.StateLock)
            {
                if (detached != null)
                    this._remuxWorks[current] = detached;
                if (attached)
                {
                    this._remuxWorks.Remove(laneId);
                    this._remuxLaneId = laneId;
                }
                else if (detached != null && this._merge.AttachWork(detached))
                {
                    this._remuxWorks.Remove(current);
                }
                this._remuxTaken = attached || taken;
            }

            this.HandleRemuxRecordsChanged();
            return attached;
        }

        /// <summary>
        /// Ultima corsia della catena: il suo remux scrive il file finale, su cui lavorano gli step in fondo
        /// </summary>
        /// <param name="project">Project</param>
        /// <returns>Corsia</returns>
        public static ProjectLane ResultLane(Project project)
        {
            List<ProjectLane> lanes = RemuxLanes(project);
            return lanes[lanes.Count - 1];
        }

        /// <summary>
        /// Corsie con i loro step, nell'ordine del giro: la corsia Source, poi le corsie Lang
        /// </summary>
        /// <param name="project">Project</param>
        /// <returns>Corsie</returns>
        public static List<ProjectLane> StepLanes(Project project)
        {
            List<ProjectLane> lanes = new List<ProjectLane> { project.SourceLane };
            lanes.AddRange(project.Lanes);
            return lanes;
        }

        /// <summary>
        /// Corsie con un remux, nell'ordine della catena: le corsie Lang, o la corsia Source quando non ce ne sono
        /// </summary>
        /// <param name="project">Project</param>
        /// <returns>Corsie</returns>
        public static List<ProjectLane> RemuxLanes(Project project)
        {
            return project.Lanes.Count > 0 ? project.Lanes : new List<ProjectLane> { project.SourceLane };
        }

        /// <summary>
        /// Ferma il giro: l'operazione della card Remux che sta lavorando per il Project si ferma con lui
        /// </summary>
        public override void Stop()
        {
            base.Stop();
            if (this._merge.IsBusy)
                this._merge.Stop();
            if (this._translation.IsBusy && this.OwnsTranslation)
                this._translation.Stop();
        }

        /// <summary>
        /// Stato di un episodio in uno step, creato in attesa se manca
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="laneId">Corsia dello step</param>
        /// <param name="step">Step</param>
        /// <param name="stepId">Estrazione o traduzione della corsia, vuoto per gli altri step</param>
        /// <returns>Stato</returns>
        public static ProjectStepState StateOf(ProjectElement element, string laneId, ProjectStepKind step, string stepId = "")
        {
            ProjectStepState state = element.States.Find(item => item.LaneId == laneId && item.Step == step && item.StepId == stepId);
            if (state == null)
            {
                state = new ProjectStepState { LaneId = laneId, Step = step, StepId = stepId, Status = ProjectStepStatus.Pending, UpdatedAt = DateTimeOffset.Now };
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
            return Path.GetRelativePath(project.DestinationFolder, result != null ? result.Path : PlannedPath(project, element));
        }

        /// <summary>
        /// Nome finale degli episodi spuntati e non esclusi, relativo alla destinazione: quello del file a rinomina fatta o spenta,
        /// altrimenti quello che la pila salvata darà al file, con i segnaposto tecnici scritti
        /// </summary>
        /// <returns>Nome per episodio</returns>
        public Dictionary<string, string> FinalNames()
        {
            Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.Ordinal);
            lock (this.StateLock)
            {
                Project project = this._project;
                if (project == null)
                    return names;
                ProjectLane lane = ResultLane(project);
                List<ProjectElement> elements = project.Elements.Where(item => item.Included && !IsExcluded(item, lane)).ToList();
                List<RenamePreviewItem> preview = null;
                if (project.Rename != null && ActiveFinalSteps(project).Exists(step => step.Kind == ProjectStepKind.Rename))
                {
                    List<RenameFileEntry> entries = elements.Select(element => PlannedPath(project, element))
                        .Select(planned => new RenameFileEntry { FullPath = planned, Name = Path.GetFileName(planned) }).ToList();
                    preview = RenameEngine.GeneratePreview(entries, project.Rename.ToMethods(project.Catalog?.Title ?? "", RenameCatalogValues(project, elements)));
                }

                for (int i = 0; i < elements.Count; i++)
                {
                    names[elements[i].Id] = preview != null && StateOf(elements[i], FINAL_LANE_ID, ProjectStepKind.Rename).Status != ProjectStepStatus.Done
                        ? Path.GetRelativePath(project.DestinationFolder, preview[i].TargetFullPath) : this.FinalName(elements[i], lane);
                }
            }

            return names;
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
            if (project == null)
                return;
            List<ProjectElement> included = project.Elements.FindAll(element => element.Included);
            // Manca un ingresso anche all'episodio in cui l'estrazione di una corsia non trova tracce
            int missing = included.Count(element => StepLanes(project).Exists(lane => MatchOf(element, lane.Id).LangPath is string langPath &&
                (langPath.Length == 0 || lane.Extractions.Exists(extraction => !(extraction.VideoOf(Path.GetFullPath(langPath))?.Tracks.Count > 0)) ||
                lane.Translations.Exists(translation => TranslationGap(element, lane, translation).Length > 0))));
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
            this._remuxWorks.Clear();
            this._unrestored.Clear();
            this._interrupted.Clear();
            this._editMapDurations.Clear();
            this._pendingGlossaries.Clear();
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
                HashSet<string> files = new HashSet<string>(StringComparer.Ordinal);
                // Senza corsie Lang gli episodi vengono dal Source da solo, che lo scanner abbina a sé stesso
                foreach (ProjectLane lane in RemuxLanes(project))
                    this.MatchLane(project, lane);
                lock (this.StateLock)
                {
                    // La corsia Source lavora sul Source stesso
                    foreach (ProjectElement element in project.Elements)
                        MatchOf(element, Project.SOURCE_LANE_ID).LangPath = element.SourcePath;
                }
                foreach (ProjectLane lane in RemuxLanes(project))
                    files.UnionWith(this.ReadTracks(project, lane));
                this.AppendLog(AppText.Count(TEXT_PREFIX + ".tracksRead", files.Count));

                lock (this.StateLock)
                {
                    this._store.Save(project);
                }

                // Una coppia è abbinata quando ha il file Lang in ogni corsia
                int matched = project.Elements.Count(element => project.Lanes.TrueForAll(lane => MatchOf(element, lane.Id).LangPath.Length > 0));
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
        /// <returns>File letti</returns>
        private List<string> ReadTracks(Project project, ProjectLane lane)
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

            lock (this.StateLock)
            {
                if (audio != null)
                    lane.Language = audio.Language;
                this._previews[lane.Id] = (request, snapshot);
            }

            return snapshot.Pairs.Where(pair => pair.IsMatched).SelectMany(pair => new[] { pair.SourceFilePath, pair.LangFilePath }).ToList();
        }

        /// <summary>
        /// Controlla che il giro possa partire e lo avvia nel thread dell'operazione
        /// </summary>
        /// <param name="mode">Avvio o prosecuzione</param>
        /// <returns>Motivo per cui il giro non parte, vuoto se è partito</returns>
        private string BeginRun(RunMode mode)
        {
            Project project = this.CurrentProject;
            if (project == null)
                return AppText.T(TEXT_PREFIX + ".noProject");
            if (string.IsNullOrWhiteSpace(project.DestinationFolder))
                return AppText.T(TEXT_PREFIX + ".destinationRequired");
            if (RemuxLanes(project).Find(item => item.Remux == null) is ProjectLane unconfigured)
                return AppText.F(TEXT_PREFIX + ".remuxNotConfigured", this.LaneLabel(unconfigured));
            if (!project.Elements.Exists(element => element.Included))
                return AppText.T(TEXT_PREFIX + ".noEpisodes");
            List<ProjectTranslationConfiguration> translating = StepLanes(project).SelectMany(lane => lane.Translations).ToList();
            if (translating.Exists(translation => translation.Settings.SourceLanguage.Length == 0 || translation.Settings.TargetLanguage.Length == 0))
                return AppText.T(TEXT_PREFIX + ".translationNotConfigured");
            if (translating.Count > 0 && this._translation.IsBusy)
                return AppText.T(TEXT_PREFIX + ".translationBusy");
            if (mode == RunMode.Proceed && this.GlossaryPending)
                return AppText.T(TEXT_PREFIX + ".translationGlossaryPending");
            foreach (ProjectFinalStep step in ActiveFinalSteps(project))
            {
                if ((step.Kind == ProjectStepKind.Catalog && project.Catalog == null) || (step.Kind == ProjectStepKind.Preset && project.Preset == null) ||
                    (step.Kind == ProjectStepKind.Rename && project.Rename == null))
                    return AppText.F(TEXT_PREFIX + ".finalNotConfigured", AppText.T(TEXT_PREFIX + ".stepName." + step.Kind));
            }

            bool started = this.TryRunExclusive(() => this.ExecuteRun(project, mode));
            return started ? "" : AppText.T(TEXT_PREFIX + ".busy");
        }

        /// <summary>
        /// Corpo del giro, nel thread dell'operazione: prende la card Remux se non è già del Project, analizza, si ferma o prosegue
        /// al mux. Alla riapertura ricalcola le analisi degli episodi non muxati e rimette il lavoro a mano
        /// </summary>
        /// <param name="project">Project aperto alla partenza</param>
        /// <param name="mode">Avvio, prosecuzione o riapertura</param>
        private void ExecuteRun(Project project, RunMode mode)
        {
            ProjectRunState prior = project.RunState;
            bool approved = prior == ProjectRunState.Working && project.RunPhase == ProjectRunPhase.Mux;
            ProjectRunState final = ProjectRunState.Stopped;
            this.SetBusy(true, AppText.T(TEXT_PREFIX + ".running"));
            try
            {
                List<ProjectLane> remuxLanes = RemuxLanes(project);
                Dictionary<string, List<ProjectElement>> recompute = remuxLanes.ToDictionary(lane => lane.Id, _ => new List<ProjectElement>(), StringComparer.Ordinal);
                lock (this.StateLock)
                {
                    if (mode == RunMode.Start)
                    {
                        // Primo avvio: gli episodi spuntati in attesa in ogni corsia, quelli senza file Lang fermi con il motivo
                        foreach (ProjectElement element in project.Elements.Where(item => item.Included && !IsExcluded(item, ResultLane(project))))
                        {
                            foreach (ProjectLane lane in StepLanes(project))
                            {
                                element.RemuxWork.RemoveAll(work => work.LaneId == lane.Id);
                                element.Artifacts.RemoveAll(artifact => artifact.LaneId == lane.Id && artifact.ProducedBy == ProjectStepKind.Remux);
                                bool missingLang = MatchOf(element, lane.Id).LangPath.Length == 0;
                                if (remuxLanes.Contains(lane))
                                    SetState(element, lane.Id, ProjectStepKind.Remux, missingLang ? ProjectStepStatus.WaitingForUser : ProjectStepStatus.Pending,
                                        missingLang ? AppText.T(TEXT_PREFIX + ".missingLang") : "");
                                foreach (ProjectExtractionConfiguration extraction in lane.Extractions)
                                    SetState(element, lane.Id, ProjectStepKind.Extraction, missingLang ? ProjectStepStatus.WaitingForUser : ProjectStepStatus.Pending,
                                        missingLang ? AppText.T(TEXT_PREFIX + ".missingLang") : "", extraction.Id);
                                foreach (ProjectTranslationConfiguration translation in lane.Translations)
                                    SetState(element, lane.Id, ProjectStepKind.Translation, missingLang ? ProjectStepStatus.WaitingForUser : ProjectStepStatus.Pending,
                                        missingLang ? AppText.T(TEXT_PREFIX + ".missingLang") : "", translation.Id);
                            }
                            foreach (ProjectFinalStep step in project.FinalSteps)
                                SetState(element, FINAL_LANE_ID, step.Kind, ProjectStepStatus.Pending, "");
                        }
                        this._unrestored.Clear();
                        this._interrupted.Clear();
                        project.RunPhase = ProjectRunPhase.Analysis;
                    }
                    else if (!this._remuxTaken)
                    {
                        // Uno step in fondo interrotto dalla chiusura dell'app riparte da capo; il Risultato che stava scrivendo è cambiato per
                        // mano sua e riprende dimensione e data, così il remux resta fatto. Un'estrazione interrotta si rifà
                        string resultLane = ResultLane(project).Id;
                        foreach (ProjectElement element in project.Elements)
                        {
                            foreach (ProjectStepState state in element.States.Where(item => item.Step == ProjectStepKind.Extraction && item.Status == ProjectStepStatus.Running))
                                state.Status = ProjectStepStatus.Pending;
                            List<ProjectStepState> running = element.States.FindAll(item => item.LaneId == FINAL_LANE_ID && item.Status == ProjectStepStatus.Running);
                            if (running.Count == 0)
                                continue;
                            StampResult(element, resultLane);
                            foreach (ProjectStepState state in running)
                                state.Status = ProjectStepStatus.Pending;
                        }
                        // Prima di riprendere la card Remux, corsia per corsia: gli episodi muxati il cui risultato (percorso, dimensione e
                        // data) è ancora quello restano fatti, gli altri già toccati tornano in attesa e la loro analisi si ricalcola, e con
                        // loro le corsie che seguono, che muxano dal loro Risultato; il lavoro a mano salvato aspetta di essere rimesso
                        foreach (ProjectElement element in project.Elements.Where(item => item.Included && !IsExcluded(item, ResultLane(project))))
                        {
                            bool chain = true;
                            foreach (ProjectLane lane in remuxLanes)
                            {
                                if (MatchOf(element, lane.Id).LangPath.Length == 0)
                                {
                                    chain = false;
                                    continue;
                                }
                                ProjectStepState state = StateOf(element, lane.Id, ProjectStepKind.Remux);
                                ProjectArtifact result = element.Artifacts.Find(item => item.Role == ProjectArtifactRole.Result && item.LaneId == lane.Id);
                                FileInfo file = result != null ? new FileInfo(result.Path) : null;
                                if (chain && state.Status == ProjectStepStatus.Done && file != null && file.Exists && file.Length == result.Size &&
                                    new DateTimeOffset(file.LastWriteTimeUtc) == result.ModifiedAt)
                                    continue;
                                chain = false;
                                if (state.Status != ProjectStepStatus.Pending)
                                    recompute[lane.Id].Add(element);
                                SetState(element, lane.Id, ProjectStepKind.Remux, ProjectStepStatus.Pending, "");
                                // Il file che nascerà dal nuovo mux riceve di nuovo gli step in fondo
                                foreach (ProjectFinalStep step in project.FinalSteps)
                                    SetState(element, FINAL_LANE_ID, step.Kind, ProjectStepStatus.Pending, "");
                                ProjectRemuxWork work = element.RemuxWork.Find(item => item.LaneId == lane.Id);
                                if (work != null && (work.ManualMap != null || work.ManualAudioDelayMs != 0 || work.ManualSubDelayMs != 0))
                                    this._unrestored.Add(WorkKey(lane.Id, element.Id));
                            }
                        }
                    }
                    this.SaveRunState(project, ProjectRunState.Working);
                }

                if (mode == RunMode.Start)
                    this.AppendLog(AppText.Count(TEXT_PREFIX + ".runStarted", project.Elements.Count(element => element.Included && !IsExcluded(element, ResultLane(project)))));

                // Alla riapertura di un giro fermo si ricalcolano solo le analisi che c'erano: gli altri episodi aspettano «Prosegui»
                bool resumeIdle = mode == RunMode.Resume && prior != ProjectRunState.Working;
                if (!resumeIdle)
                {
                    foreach ((ProjectLane lane, ProjectExtractionConfiguration extraction) in StepLanes(project).SelectMany(lane => lane.Extractions.Select(extraction => (lane, extraction))))
                    {
                        this.RunExtraction(project, lane, extraction);
                        if (this.IsStopRequested())
                        {
                            this.AppendLog(AppText.T(TEXT_PREFIX + ".runStopped"));
                            return;
                        }
                    }
                }

                // Le analisi di tutte le corsie, una dopo l'altra, ciascuna nel suo lavoro della card Remux: valgono contro il Source anche
                // per le corsie che muxeranno dal Risultato della precedente
                bool analyzed = false;
                foreach (ProjectLane lane in remuxLanes)
                {
                    if (!this.UseRemuxLaneOrStop(project, lane))
                        return;
                    List<ProjectElement> analyze = new List<ProjectElement>(recompute[lane.Id]);
                    if (!resumeIdle)
                        analyze.AddRange(this.ElementsIn(project, lane, ProjectStepStatus.Pending).Where(element => !analyze.Contains(element)));
                    if (analyze.Count == 0)
                        continue;
                    if (!approved)
                        this.SavePhase(project, ProjectRunPhase.Analysis);
                    RemuxOperationOutcome outcome = this.RunRemuxOperation(project, lane, analyze, RemuxOperationKind.Analysis);
                    this.RestoreWork(project, lane);
                    if (outcome == null || outcome.Stopped || this.IsStopRequested())
                    {
                        this.AppendLog(AppText.T(TEXT_PREFIX + ".runStopped"));
                        return;
                    }

                    // Contano le analisi del remux: un episodio senza il sottotitolo tradotto si ferma prima del suo mux, non qui
                    int failed;
                    lock (this.StateLock)
                    {
                        failed = analyze.Count(element => StateOf(element, lane.Id, ProjectStepKind.Remux).Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser);
                    }
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".analysisDone", this.LaneLabel(lane), analyze.Count - failed, failed));
                    analyzed = true;
                }

                bool mux;
                if (analyzed)
                {
                    // Fermata dopo l'analisi: con AUTO remux si prosegue solo se nessuna analisi, in nessuna corsia, è in errore
                    bool autoRemux;
                    bool failed;
                    lock (this.StateLock)
                    {
                        autoRemux = project.AutoRemux;
                        failed = project.Elements.Exists(element => element.Included && remuxLanes.Exists(lane => MatchOf(element, lane.Id).LangPath.Length > 0 &&
                            StateOf(element, lane.Id, ProjectStepKind.Remux).Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser));
                    }
                    mux = !resumeIdle && (approved || (autoRemux && !failed));
                }
                else
                {
                    mux = !resumeIdle && mode != RunMode.Start;
                }

                // L'analisi delle traduzioni segue quella del remux e la fermata è una sola: con un glossario da approvare il giro si ferma
                foreach ((ProjectLane lane, ProjectTranslationConfiguration translation) in StepLanes(project).SelectMany(lane => lane.Translations.Select(translation => (lane, translation))))
                {
                    this.PrepareTranslation(project, lane, translation, mode);
                    if (this.IsStopRequested())
                    {
                        this.AppendLog(AppText.T(TEXT_PREFIX + ".runStopped"));
                        return;
                    }
                }
                mux &= !this.GlossaryPending;
                if (!mux && !resumeIdle && (analyzed || StepLanes(project).Exists(lane => lane.Translations.Count > 0)))
                    this.NotifyWaiting(project, this.StuckElements(project));

                if (mux)
                {
                    // Prima le traduzioni e gli export di tutte le corsie, poi il mux corsia dopo corsia
                    this.SavePhase(project, ProjectRunPhase.Mux);
                    Dictionary<string, List<ProjectElement>> rewrite = StepLanes(project).ToDictionary(lane => lane.Id, lane => new List<ProjectElement>(), StringComparer.Ordinal);
                    foreach ((ProjectLane lane, ProjectTranslationConfiguration translation) in StepLanes(project).SelectMany(lane => lane.Translations.Select(translation => (lane, translation))))
                    {
                        rewrite[lane.Id] = rewrite[lane.Id].Union(this.TranslateAndExport(project, lane, translation, mode)).ToList();
                        if (this.IsStopRequested())
                        {
                            this.AppendLog(AppText.T(TEXT_PREFIX + ".runStopped"));
                            return;
                        }
                    }
                    // Il primo remux muxa anche i sottotitoli tradotti dal Source: quelli corretti dopo il mux lo rifanno
                    foreach (ProjectLane lane in remuxLanes)
                    {
                        if (!this.UseRemuxLaneOrStop(project, lane))
                            return;
                        List<ProjectElement> candidates = this.ElementsIn(project, lane, ProjectStepStatus.Analyzed)
                            .Union(this.ElementsIn(project, lane, ProjectStepStatus.Superseded)).Union(rewrite[lane.Id])
                            .Union(lane == remuxLanes[0] && lane != project.SourceLane ? rewrite[project.SourceLane.Id] : Enumerable.Empty<ProjectElement>()).ToList();
                        if (!this.MuxLane(project, lane, candidates))
                            return;
                    }
                }

                bool finals = !resumeIdle && this.RunFinalSteps(project, ResultLane(project), "");
                if (this.IsStopRequested())
                {
                    this.AppendLog(AppText.T(TEXT_PREFIX + ".runStopped"));
                    return;
                }

                lock (this.StateLock)
                {
                    final = resumeIdle && prior == ProjectRunState.Stopped ? ProjectRunState.Stopped : this.IdleRunState(project);
                }
                if (mux || finals)
                    this.NotifyEnd(project, final);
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
        /// Mette nella card Remux il lavoro di una corsia: quello tenuto da parte o, la prima volta, la configurazione salvata applicata
        /// alla card. Se non riesce il giro si ferma con il motivo
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <returns>True se la card ha il lavoro della corsia</returns>
        private bool UseRemuxLaneOrStop(Project project, ProjectLane lane)
        {
            string reason = "";
            if (!this.ShowRemuxLane(lane.Id))
            {
                bool stored;
                bool taken;
                string current;
                lock (this.StateLock)
                {
                    stored = this._remuxWorks.ContainsKey(lane.Id);
                    taken = this._remuxTaken;
                    current = this._remuxLaneId;
                }
                RemuxWork detached = taken && !stored ? this._merge.DetachWork() : null;
                if (stored || (taken && detached == null))
                {
                    reason = AppText.T(TEXT_PREFIX + ".remuxBusy");
                }
                else
                {
                    lock (this.StateLock)
                    {
                        if (detached != null)
                            this._remuxWorks[current] = detached;
                        this._remuxTaken = false;
                    }
                    reason = this.TakeRemuxCard(project, lane);
                }
            }
            if (reason.Length == 0)
                return true;

            this.AppendLog(AppText.F(TEXT_PREFIX + ".laneStopped", this.LaneLabel(lane), reason));
            this.RunNotice?.Invoke(AppText.T(TEXT_PREFIX + ".run.Stopped"), reason);
            return false;
        }

        /// <summary>
        /// Muxa nella card Remux, che ha il lavoro della corsia, gli episodi dati che possono: non quelli che aspettano il sottotitolo
        /// tradotto né quelli il cui Risultato della corsia precedente non è fatto. Un episodio la cui analisi la card non ha più la rifà
        /// prima, con il lavoro a mano salvato
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <param name="candidates">Episodi da muxare</param>
        /// <returns>False se il giro si è fermato</returns>
        private bool MuxLane(Project project, ProjectLane lane, List<ProjectElement> candidates)
        {
            List<ProjectLane> remuxLanes = RemuxLanes(project);
            int position = remuxLanes.IndexOf(lane);
            List<ProjectElement> elements;
            lock (this.StateLock)
            {
                elements = candidates.Where(element => !HeldForMux(project, element, lane) &&
                    (position == 0 || StateOf(element, remuxLanes[position - 1].Id, ProjectStepKind.Remux).Status == ProjectStepStatus.Done)).ToList();
            }
            if (elements.Count == 0)
                return true;

            List<ProjectElement> reanalyze = elements.FindAll(element => this._merge.GetRecord(RecordIndexOf(this._merge, element, MatchOf(element, lane.Id).LangPath))?.Status
                is not (FileStatus.Analyzed or FileStatus.Done));
            if (reanalyze.Count > 0)
            {
                lock (this.StateLock)
                {
                    foreach (ProjectElement element in reanalyze.Where(item => item.RemuxWork.Exists(work => work.LaneId == lane.Id)))
                        this._unrestored.Add(WorkKey(lane.Id, element.Id));
                }
                this.RunRemuxOperation(project, lane, reanalyze, RemuxOperationKind.Analysis);
                this.RestoreWork(project, lane);
            }

            RemuxOperationOutcome outcome = this.RunRemuxOperation(project, lane, elements, RemuxOperationKind.Merge);
            if (outcome == null || outcome.Stopped || this.IsStopRequested())
            {
                this.AppendLog(AppText.T(TEXT_PREFIX + ".runStopped"));
                return false;
            }

            int failed;
            lock (this.StateLock)
            {
                failed = elements.Count(element => StateOf(element, lane.Id, ProjectStepKind.Remux).Status != ProjectStepStatus.Done);
            }
            this.AppendLog(AppText.F(TEXT_PREFIX + ".muxDone", this.LaneLabel(lane), elements.Count - failed, failed));
            return true;
        }

        /// <summary>
        /// Corpo della ripetizione di uno step di un episodio, nel thread dell'operazione: il remux, oppure uno step in fondo; poi gli step
        /// in fondo che lo seguono
        /// </summary>
        /// <param name="project">Project aperto alla partenza</param>
        /// <param name="elementId">Episodio</param>
        /// <param name="laneId">Corsia dello step, vuota per gli step in fondo</param>
        /// <param name="step">Step da rifare</param>
        private void RunRetry(Project project, string elementId, string laneId, ProjectStepKind step)
        {
            ProjectLane lane = StepLanes(project).Find(item => item.Id == laneId) ?? ResultLane(project);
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
                if (element == null)
                    return;
                if (step == ProjectStepKind.Remux)
                {
                    if (!this.UseRemuxLaneOrStop(project, lane))
                        return;
                    int index = RecordIndexOf(this._merge, element, MatchOf(element, lane.Id).LangPath);
                    FileProcessingRecord record = this._merge.GetRecord(index);
                    if (record == null)
                        return;

                    // Con l'analisi valida si rifà solo il mux, altrimenti si rianalizza e l'episodio aspetta «Prosegui» come gli altri. Un
                    // episodio finito si rimuxa: dopo la riapertura la sua analisi si rifà, con il lavoro a mano salvato, e prosegue al mux
                    bool done;
                    lock (this.StateLock)
                    {
                        done = StateOf(element, lane.Id, ProjectStepKind.Remux).Status is ProjectStepStatus.Done or ProjectStepStatus.Superseded;
                        ProjectRemuxWork work = element.RemuxWork.Find(item => item.LaneId == lane.Id);
                        if (done && record.Status == FileStatus.Pending && work != null && (work.ManualMap != null || work.ManualAudioDelayMs != 0 || work.ManualSubDelayMs != 0))
                            this._unrestored.Add(WorkKey(lane.Id, element.Id));
                    }
                    bool mux = record.Status == FileStatus.MuxError || record.Status == FileStatus.Analyzed || record.Status == FileStatus.Done;
                    if (!mux && !done)
                        this.SavePhase(project, ProjectRunPhase.Analysis);
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".retry", this.ElementLabel(element)));
                    RemuxOperationOutcome outcome = this.RunRemuxOperation(project, lane, new List<ProjectElement> { element }, mux ? RemuxOperationKind.Merge : RemuxOperationKind.Analysis);
                    this.RestoreWork(project, lane);
                    if (outcome != null && !outcome.Stopped && !mux && done && this._merge.GetRecord(index)?.Status == FileStatus.Analyzed)
                        outcome = this.RunRemuxOperation(project, lane, new List<ProjectElement> { element }, RemuxOperationKind.Merge);
                    if (outcome == null || outcome.Stopped || this.IsStopRequested())
                    {
                        this.AppendLog(AppText.T(TEXT_PREFIX + ".runStopped"));
                        return;
                    }

                    // Il Risultato rifatto supera quelli delle corsie che seguono, che si rimuxano da lui
                    foreach (ProjectLane next in RemuxLanes(project).Skip(RemuxLanes(project).IndexOf(lane) + 1))
                    {
                        bool superseded;
                        lock (this.StateLock)
                        {
                            superseded = StateOf(element, next.Id, ProjectStepKind.Remux).Status == ProjectStepStatus.Superseded;
                        }
                        if (!superseded)
                            break;
                        if (!this.UseRemuxLaneOrStop(project, next) || !this.MuxLane(project, next, new List<ProjectElement> { element }))
                            return;
                    }
                }
                else if (step == ProjectStepKind.Extraction)
                {
                    // L'estrazione rifatta dà il sottotitolo al lavoro di traduzione solo se il lavoro non è ancora nato
                    List<ProjectExtractionConfiguration> failed;
                    lock (this.StateLock)
                    {
                        failed = lane.Extractions.FindAll(extraction => ExtractionState(element, lane, extraction).Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser);
                        foreach (ProjectExtractionConfiguration extraction in failed)
                            SetState(element, lane.Id, ProjectStepKind.Extraction, ProjectStepStatus.Pending, "", extraction.Id);
                    }
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".retryFinal", AppText.T(TEXT_PREFIX + ".stepName.Extraction"), this.ElementLabel(element)));
                    foreach (ProjectExtractionConfiguration extraction in failed)
                        this.RunExtraction(project, lane, extraction);
                    lock (this.StateLock)
                    {
                        foreach (ProjectTranslationConfiguration translation in lane.Translations.Where(item => TranslationState(element, lane, item).Status == ProjectStepStatus.Error && TranslationSourceOf(element, lane, item) != null))
                            SetState(element, lane.Id, ProjectStepKind.Translation, translation.TaskId.Length > 0 ? ProjectStepStatus.Error : ProjectStepStatus.Pending,
                                translation.TaskId.Length > 0 ? AppText.T(TEXT_PREFIX + ".translationLate") : "", translation.Id);
                        this._store.Save(project);
                    }
                }
                else
                {
                    // Lo step rifatto torna in attesa e quelli che lo seguono, già passati, sono superati
                    string superseded;
                    lock (this.StateLock)
                    {
                        SetState(element, FINAL_LANE_ID, step, ProjectStepStatus.Pending, "");
                        List<ProjectFinalStep> steps = ActiveFinalSteps(project);
                        superseded = this.Supersede(element, steps.Skip(steps.FindIndex(item => item.Kind == step) + 1));
                    }
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".retryFinal", AppText.T(TEXT_PREFIX + ".stepName." + step), this.ElementLabel(element)));
                    if (superseded.Length > 0)
                        this.AppendLog(superseded);
                }

                this.RunFinalSteps(project, ResultLane(project), element.Id);
                if (this.IsStopRequested())
                {
                    this.AppendLog(AppText.T(TEXT_PREFIX + ".runStopped"));
                    return;
                }

                lock (this.StateLock)
                {
                    final = this.IdleRunState(project);
                }
                if (final == ProjectRunState.Finished || final == ProjectRunState.FinishedWithStuck)
                    this.NotifyEnd(project, final);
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
        /// Estrae le tracce degli episodi in attesa in un'estrazione della corsia, uno alla volta, nella loro cartella di lavoro: rilegge il
        /// file Lang, applica la scelta salvata e registra un artefatto per ogni traccia scritta. Un episodio in errore non ferma gli altri
        /// né il remux; uno interrotto dallo stop torna in attesa
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <param name="configuration">Estrazione</param>
        private void RunExtraction(Project project, ProjectLane lane, ProjectExtractionConfiguration configuration)
        {
            List<ProjectElement> elements;
            lock (this.StateLock)
            {
                elements = project.Elements.Where(element => element.Included && !IsExcluded(element, lane) && MatchOf(element, lane.Id).LangPath.Length > 0 &&
                    ExtractionState(element, lane, configuration).Status is ProjectStepStatus.Pending or ProjectStepStatus.Superseded).ToList();
            }

            TrackExtractionService service = new TrackExtractionService(AppSettingsService.Instance.Settings.Tools.MkvMergePath, AppSettingsService.Instance.Settings.Tools.MkvExtractPath,
                AppSettingsService.Instance.Settings.Tools.FfprobePath, AppSettingsService.Instance.Settings.Tools.FfmpegPath);
            string stepName = AppText.T(TEXT_PREFIX + ".stepName.Extraction") + (configuration.Language.Length > 0 ? " " + configuration.Language : "");
            for (int i = 0; i < elements.Count && !this.IsStopRequested(); i++)
            {
                ProjectElement element = elements[i];
                string label = this.ElementLabel(element);
                string folder;
                string langPath;
                List<ProjectArtifact> previous;
                lock (this.StateLock)
                {
                    folder = this.WorkFolder(project, element, lane);
                    langPath = MatchOf(element, lane.Id).LangPath;
                    previous = element.Artifacts.FindAll(item => item.LaneId == lane.Id && item.ProducedBy == ProjectStepKind.Extraction && item.StepId == configuration.Id);
                    element.Artifacts.RemoveAll(previous.Contains);
                    SetState(element, lane.Id, ProjectStepKind.Extraction, ProjectStepStatus.Running, "", configuration.Id);
                    this._store.Save(project);
                }
                this.ReportProgress(i, elements.Count, stepName + " · " + label);
                this.NotifyRecordsChanged();

                string reason = "";
                string failure = "";
                bool warnings = false;
                bool stopped = false;
                List<ProjectArtifact> artifacts = new List<ProjectArtifact>();
                try
                {
                    // I file dell'estrazione precedente si tolgono, così i nomi nuovi non prendono il suffisso
                    foreach (string path in previous.SelectMany(artifact => new[] { artifact.Path, FileHelper.GetCompanionPath(artifact.Path) }))
                    {
                        if (path.Length > 0 && File.Exists(path))
                            File.Delete(path);
                    }
                    Directory.CreateDirectory(folder);

                    // Il video si rilegge: la scelta vale sulle tracce di adesso, che devono essere quelle viste al salvataggio
                    TrackExtractionSource source = service.ReadTracks(langPath, this.OperationCancellationToken);
                    ProjectExtractionVideo saved = configuration.VideoOf(source.Path);
                    List<ExtractableTrack> tracks = source.Tracks.Where(track => configuration.Settings.Selects(source.Path, track)).ToList();
                    if (saved == null)
                        reason = AppText.T(TEXT_PREFIX + ".extractionNotSaved");
                    else if (tracks.Count == 0)
                        reason = AppText.T(TEXT_PREFIX + ".extractionNoTrack");
                    else if (tracks.Count != saved.Tracks.Count || tracks.Where((track, index) => !saved.Tracks[index].Matches(track)).Any())
                        reason = AppText.T(TEXT_PREFIX + ".extractionChanged");

                    List<TrackExtractionResult> results = reason.Length > 0 ? new List<TrackExtractionResult>()
                        : service.Extract(source, tracks, folder, new OutputPathAllocator(new[] { source.Path }), null, new List<string>());
                    foreach (TrackExtractionResult result in results)
                    {
                        if (result.IsDone)
                        {
                            FileInfo file = new FileInfo(result.OutputPath);
                            string fingerprint;
                            using (FileStream stream = file.OpenRead())
                            {
                                fingerprint = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                            }
                            artifacts.Add(new ProjectArtifact
                            {
                                Id = Guid.NewGuid().ToString("N"),
                                Kind = result.Track.Kind == TrackExtractionKind.Audio ? ProjectArtifactKind.Audio : ProjectArtifactKind.Subtitle,
                                Role = ProjectArtifactRole.Intermediate,
                                Language = result.Track.Language,
                                Format = result.Track.Format.Name,
                                Class = result.Track.Format.IsImage ? ProjectArtifactClass.Image : ProjectArtifactClass.Text,
                                TimeBase = lane == project.SourceLane ? ProjectTimeBase.Source : ProjectTimeBase.Lang,
                                TrackName = result.Track.Name,
                                TrackDefault = result.Track.IsDefault,
                                TrackForced = result.Track.IsForced,
                                LaneId = lane.Id,
                                StepId = configuration.Id,
                                ProducedBy = ProjectStepKind.Extraction,
                                Path = result.OutputPath,
                                Size = file.Length,
                                ModifiedAt = new DateTimeOffset(file.LastWriteTimeUtc),
                                Fingerprint = fingerprint,
                                State = ProjectArtifactState.Valid
                            });
                        }
                        else if (result.Status == ToolboxItemStatus.Stopped)
                            stopped = true;
                        else if (failure.Length == 0)
                            failure = result.Message;
                        warnings |= result.Status == ToolboxItemStatus.DoneWithWarnings;
                    }
                }
                catch (Exception ex)
                {
                    stopped |= this.IsOperationStopped(ex);
                    reason = ex.Message;
                }

                // Le tracce scritte si registrano sempre, anche da un episodio in errore o interrotto: la prossima estrazione le toglie
                if (reason.Length == 0)
                    reason = failure;
                ProjectStepStatus status = stopped ? ProjectStepStatus.Pending : reason.Length > 0 ? ProjectStepStatus.Error
                    : warnings ? ProjectStepStatus.DoneWithWarnings : ProjectStepStatus.Done;
                lock (this.StateLock)
                {
                    element.Artifacts.AddRange(artifacts);
                    SetState(element, lane.Id, ProjectStepKind.Extraction, status, stopped ? "" : reason, configuration.Id);
                    this._store.Save(project);
                }
                if (!stopped)
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".finalStepLog", stepName, label, AppText.T(TEXT_PREFIX + ".status." + status) + (reason.Length > 0 ? " · " + reason : "")));
                this.NotifyRecordsChanged();
            }
        }

        /// <summary>
        /// Crea il lavoro di una traduzione della corsia con i sottotitoli estratti, a estrazioni concluse, e ne fa l'analisi: con AUTO
        /// traduzione il glossario proposto si approva così com'è. Gli episodi senza un sottotitolo da tradurre restano fuori dal lavoro
        /// e attendono la scelta prima del mux. Alla riapertura il lavoro si riapre e basta
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <param name="mode">Avvio, prosecuzione o riapertura</param>
        private void PrepareTranslation(Project project, ProjectLane lane, ProjectTranslationConfiguration translation, RunMode mode)
        {
            List<string> sources = new List<string>();
            TranslationTaskSettings settings;
            lock (this.StateLock)
            {
                settings = translation.Settings;
                List<ProjectElement> elements = project.Elements.Where(element => element.Included && !IsExcluded(element, lane) && MatchOf(element, lane.Id).LangPath.Length > 0 &&
                    TranslationState(element, lane, translation).Status != ProjectStepStatus.Excluded).ToList();
                // Il lavoro nasce una volta, con l'elenco completo: aspetta la fine dell'estrazione
                if (mode != RunMode.Resume && translation.TaskId.Length == 0 && !elements.Exists(element => lane.Extractions.Exists(extraction =>
                    ExtractionState(element, lane, extraction).Status is ProjectStepStatus.Pending or ProjectStepStatus.Running or ProjectStepStatus.Superseded)))
                {
                    foreach (ProjectElement element in elements)
                    {
                        ProjectArtifact source = TranslationSourceOf(element, lane, translation);
                        string reason = "";
                        if (source == null)
                        {
                            // Con l'estrazione fallita il motivo è il suo
                            if (!lane.Extractions.Exists(extraction => ExtractionState(element, lane, extraction).Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser))
                                reason = AppText.F(TEXT_PREFIX + ".translationNoSource", settings.SourceLanguage);
                        }
                        else
                        {
                            TranslationFilePreparer.TryGetFormat(source.Path, out SubtitleTranslationFormat format);
                            TranslationTaskFile probe = new TranslationTaskFile
                            {
                                Path = source.Path,
                                Format = format,
                                Encoding = settings.FileEncodings.GetValueOrDefault(source.Path, SubtitleTranslationDocument.DEFAULT_ENCODING)
                            };
                            if (TranslationFilePreparer.Prepare(probe, new List<TranslationTaskStyle>(), null, false) == null)
                                reason = AppText.T("web.toolbox.subtitleTranslation.fileRejected." + probe.RejectedReason);
                        }

                        if (source == null || reason.Length > 0)
                        {
                            SetState(element, lane.Id, ProjectStepKind.Translation, ProjectStepStatus.Error, reason, translation.Id);
                        }
                        else
                        {
                            sources.Add(source.Path);
                            SetState(element, lane.Id, ProjectStepKind.Translation, ProjectStepStatus.Pending, "", translation.Id);
                        }
                    }
                    this._store.Save(project);
                }
            }

            if (sources.Count > 0)
            {
                TranslationTask created = this._translation.CreateTask(settings, sources, new TranslationTaskOwner { Id = project.Id, Name = DisplayName(project) }, out _);
                if (created == null)
                {
                    this.AppendLog(AppText.T(TEXT_PREFIX + ".translationBusy"));
                    return;
                }
                lock (this.StateLock)
                {
                    translation.TaskId = created.Id;
                    this._store.Save(project);
                }
                this.AppendLog(AppText.Count(TEXT_PREFIX + ".translationCreated", sources.Count));
            }
            if (!this.OpenTranslationTask(translation))
                return;

            TranslationTask task = this._translation.CurrentTask;
            if (mode != RunMode.Resume && (task.Analysis == null || task.Analysis.Status == TranslationAnalysisStatus.Stopped) && !this.IsStopRequested())
            {
                TranslationRefusal refusal = this._translation.StartAnalysis();
                if (refusal != null)
                {
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".translationRefused", refusal.Title, refusal.Message));
                }
                else
                {
                    this.WaitTranslation();
                    task = this._translation.CurrentTask;
                    if (task.Analysis?.Status == TranslationAnalysisStatus.Completed && task.Glossary != null)
                        this.AppendLog(AppText.Count(TEXT_PREFIX + ".translationAnalyzed", task.Glossary.Terms.Count));
                }
            }

            bool auto;
            lock (this.StateLock)
            {
                auto = project.AutoTranslation;
            }
            if (auto && mode != RunMode.Resume && this._translation.CanApprove && task.Glossary.Status == GlossaryStatus.Draft)
            {
                TranslationRefusal refusal = this._translation.ApproveGlossary();
                this.AppendLog(refusal != null ? AppText.F(TEXT_PREFIX + ".translationRefused", refusal.Title, refusal.Message) : AppText.T(TEXT_PREFIX + ".translationGlossaryApproved"));
            }
            this.SyncTranslation();
        }

        /// <summary>
        /// Dopo la fermata: avvia o riprende il giro della traduzione e lo aspetta; con AUTO traduzione approva la revisione se non restano
        /// battute non tradotte; a revisione approvata esporta nella cartella di lavoro e registra i sottotitoli scritti come artefatti.
        /// Alla riapertura non riparte nulla: il lavoro si riapre e basta
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <param name="translation">Traduzione</param>
        /// <param name="mode">Avvio, prosecuzione o riapertura</param>
        /// <returns>Episodi già muxati il cui sottotitolo tradotto è cambiato</returns>
        private List<ProjectElement> TranslateAndExport(Project project, ProjectLane lane, ProjectTranslationConfiguration translation, RunMode mode)
        {
            List<ProjectElement> rewrite = new List<ProjectElement>();
            if (!this.OpenTranslationTask(translation))
                return rewrite;

            TranslationTask task = this._translation.CurrentTask;
            TranslationJob job = this._translation.Job;
            if (mode != RunMode.Resume && task.Glossary?.Status == GlossaryStatus.Approved && this._translation.CanStartJob && job?.Phase != TranslationJobPhase.UserReview)
            {
                TranslationRefusal refusal = this._translation.StartJob();
                if (refusal != null)
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".translationRefused", refusal.Title, refusal.Message));
                else
                    this.WaitTranslation();
                if (this.IsStopRequested())
                    return rewrite;
                job = this._translation.Job;
            }

            bool auto;
            lock (this.StateLock)
            {
                auto = project.AutoTranslation;
            }
            if (mode != RunMode.Resume && auto && task.ReachedStep < TranslationTaskStep.Export && this._translation.CanEditCues)
            {
                // La revisione si approva da sola solo senza battute non tradotte; quelle da controllare passano e restano segnalate
                int untranslated = this._translation.CountUntranslated();
                if (untranslated == 0)
                    this._translation.ApproveReview();
                this.AppendLog(untranslated == 0 ? AppText.T(TEXT_PREFIX + ".translationReviewApproved") : AppText.Count(TEXT_PREFIX + ".translationUntranslated", untranslated));
            }

            bool missing;
            lock (this.StateLock)
            {
                missing = project.Elements.Exists(element => element.Included && TranslationSourceOf(element, lane, translation) is ProjectArtifact source &&
                    task.Files.Exists(file => file.Path == source.Path) && !(element.Artifacts.Find(item => item.LaneId == lane.Id && item.ProducedBy == ProjectStepKind.Translation && item.StepId == translation.Id)
                    is ProjectArtifact translated && File.Exists(translated.Path)));
            }
            List<TranslationExportRow> rows = mode != RunMode.Resume && task.ReachedStep >= TranslationTaskStep.Export && this._translation.CanEditCues && (!job.Exported || missing)
                ? this._translation.ExportSubtitles("") : null;
            foreach (TranslationExportRow row in rows?.Where(item => item.Written) ?? Enumerable.Empty<TranslationExportRow>())
            {
                TranslationTaskFile file = task.Files.Find(item => item.Id == row.FileId);
                FileInfo info = new FileInfo(row.OutputPath);
                string fingerprint;
                using (FileStream stream = info.OpenRead())
                {
                    fingerprint = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                }
                lock (this.StateLock)
                {
                    ProjectElement element = project.Elements.Find(item => TranslationSourceOf(item, lane, translation)?.Path == file.Path);
                    if (element == null)
                        continue;
                    ProjectArtifact previous = element.Artifacts.Find(item => item.LaneId == lane.Id && item.ProducedBy == ProjectStepKind.Translation && item.StepId == translation.Id);
                    element.Artifacts.RemoveAll(item => item.LaneId == lane.Id && item.ProducedBy == ProjectStepKind.Translation && item.StepId == translation.Id);
                    element.Artifacts.Add(new ProjectArtifact
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Kind = ProjectArtifactKind.Subtitle,
                        Role = ProjectArtifactRole.Intermediate,
                        Language = LanguageValidator.NormalizeToIso6392(task.TargetLanguage),
                        Format = info.Extension.TrimStart('.'),
                        Class = ProjectArtifactClass.Text,
                        TimeBase = lane == project.SourceLane ? ProjectTimeBase.Source : ProjectTimeBase.Lang,
                        TrackForced = TranslationSourceOf(element, lane, translation).TrackForced,
                        LaneId = lane.Id,
                        StepId = translation.Id,
                        ProducedBy = ProjectStepKind.Translation,
                        Path = info.FullName,
                        Size = info.Length,
                        ModifiedAt = new DateTimeOffset(info.LastWriteTimeUtc),
                        Fingerprint = fingerprint,
                        Encoding = file.Encoding,
                        State = ProjectArtifactState.Valid
                    });
                    // Il sottotitolo corretto dopo il mux rifà il mux dell'episodio, e gli step in fondo dopo di lui; quello tradotto dal Source
                    // lo muxa il primo remux
                    string remuxLaneId = lane == project.SourceLane ? RemuxLanes(project)[0].Id : lane.Id;
                    if (previous != null && previous.Fingerprint != fingerprint && StateOf(element, remuxLaneId, ProjectStepKind.Remux).Status == ProjectStepStatus.Done)
                        rewrite.Add(element);
                }
            }
            if (rows != null)
            {
                lock (this.StateLock)
                {
                    this._store.Save(project);
                }
            }

            this.SyncTranslation();
            return rewrite;
        }

        /// <summary>
        /// Apre nella card Traduzione il lavoro di una traduzione, se non è già quello aperto e la card è libera
        /// </summary>
        /// <param name="translation">Traduzione</param>
        /// <returns>True se il lavoro della traduzione è aperto nella card</returns>
        private bool OpenTranslationTask(ProjectTranslationConfiguration translation)
        {
            string taskId = translation.TaskId;
            if (taskId.Length == 0)
                return false;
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
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".translationNotOpened", ex.Message));
                }
            }

            return this._translation.CurrentTask?.Id == taskId;
        }

        /// <summary>
        /// Aspetta che la card Traduzione finisca l'operazione partita per il Project
        /// </summary>
        private void WaitTranslation()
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

        /// <summary>
        /// Riporta negli episodi lo stato del lavoro di traduzione del Project aperto nella card Traduzione: analisi, glossario, giro,
        /// pause, file bloccati o tolti, revisione ed export, anche quando l'utente lavora nella card
        /// </summary>
        private void SyncTranslation()
        {
            TranslationTask task = this._translation.CurrentTask;
            TranslationJob job = this._translation.Job;
            if (task?.Owner == null)
                return;
            List<TranslationJobFileRow> rows = this._translation.GetTranslationRows();
            bool changed = false;
            lock (this.StateLock)
            {
                Project project = this._project;
                ProjectLane lane = project == null ? null : StepLanes(project).Find(item => item.Translations.Exists(translation => translation.TaskId == task.Id));
                if (lane == null)
                    return;
                ProjectTranslationConfiguration translation = lane.Translations.Find(item => item.TaskId == task.Id);
                if (task.Analysis?.Status == TranslationAnalysisStatus.Completed && task.Glossary?.Status == GlossaryStatus.Draft)
                    this._pendingGlossaries.Add(translation.Id);
                else
                    this._pendingGlossaries.Remove(translation.Id);

                foreach (ProjectElement element in project.Elements.Where(item => item.Included))
                {
                    ProjectArtifact source = TranslationSourceOf(element, lane, translation);
                    TranslationTaskFile file = source != null ? task.Files.Find(item => item.Path == source.Path) : null;
                    ProjectStepState state = TranslationState(element, lane, translation);
                    if (file == null || state.Status == ProjectStepStatus.Excluded)
                        continue;

                    TranslationJobFileRow row = rows.Find(item => item.FileId == file.Id);
                    bool exported = job != null && job.Exported && element.Artifacts.Exists(item => item.LaneId == lane.Id && item.ProducedBy == ProjectStepKind.Translation && item.StepId == translation.Id);
                    TranslationStop stop = job?.Status == TranslationJobStatus.Paused ? job.Pause : task.Analysis?.Stop;
                    string pause = stop == null ? AppText.T(TEXT_PREFIX + ".translationPause.Stop")
                        : AppText.F(TEXT_PREFIX + ".translationPause." + stop.Reason, stop.Message ?? "");
                    (ProjectStepStatus status, string reason) = true switch
                    {
                        _ when task.Analysis == null => (ProjectStepStatus.Pending, ""),
                        _ when task.Analysis.Status == TranslationAnalysisStatus.Running => (ProjectStepStatus.Running, ""),
                        _ when task.Analysis.Status == TranslationAnalysisStatus.Stopped => (ProjectStepStatus.WaitingForUser, pause),
                        _ when task.Glossary == null || task.Glossary.Status == GlossaryStatus.Draft => (ProjectStepStatus.WaitingForUser, AppText.T(TEXT_PREFIX + ".translationGlossaryPending")),
                        _ when job == null => (ProjectStepStatus.Pending, ""),
                        _ when row == null => (ProjectStepStatus.Error, AppText.T(TEXT_PREFIX + ".translationFileExcluded")),
                        _ when row.Status == TranslationFileStatus.Blocked => (ProjectStepStatus.WaitingForUser, AppText.T("web.toolbox.subtitleTranslation.fileRejected." + row.BlockedReason)),
                        _ when job.Status == TranslationJobStatus.Running => (ProjectStepStatus.Running, ""),
                        _ when job.Status == TranslationJobStatus.Paused => (ProjectStepStatus.WaitingForUser, pause),
                        _ when job.Phase != TranslationJobPhase.UserReview => (ProjectStepStatus.Pending, ""),
                        _ when task.ReachedStep < TranslationTaskStep.Export => (ProjectStepStatus.WaitingForUser, AppText.T(TEXT_PREFIX + ".translationReviewPending")),
                        _ when !exported => (ProjectStepStatus.Pending, ""),
                        _ => (row.ToReview > 0 ? ProjectStepStatus.DoneWithWarnings : ProjectStepStatus.Done, "")
                    };
                    if (state.Status != status || state.Reason != reason)
                    {
                        SetState(element, lane.Id, ProjectStepKind.Translation, status, reason, translation.Id);
                        changed = true;
                    }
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
        /// Durante il giro la barra d'avanzamento del Project mostra quella della card Traduzione che lavora per lui
        /// </summary>
        private void HandleTranslationProgressChanged()
        {
            if (!this.IsBusy || !this._translation.IsBusy || !this.OwnsTranslation)
                return;
            ProcessingProgressState progress = this._translation.Progress;
            lock (this.StateLock)
            {
                if (!this.BusyState || !progress.IsActive)
                    return;
                this.ProgressState.CopyFrom(progress);
            }

            this.NotifyProgressChanged();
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
        /// Sottotitolo estratto che una traduzione della corsia prende per un episodio: il primo di testo, valido, nella lingua d'origine,
        /// fra quelli delle estrazioni della corsia
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <param name="translation">Traduzione</param>
        /// <returns>Artefatto, null se le estrazioni non l'hanno prodotto</returns>
        private static ProjectArtifact TranslationSourceOf(ProjectElement element, ProjectLane lane, ProjectTranslationConfiguration translation)
        {
            string language = LanguageValidator.NormalizeToIso6392(translation.Settings.SourceLanguage);
            return element.Artifacts.Find(artifact => artifact.LaneId == lane.Id && artifact.ProducedBy == ProjectStepKind.Extraction && artifact.State == ProjectArtifactState.Valid &&
                artifact.Kind == ProjectArtifactKind.Subtitle && artifact.Class == ProjectArtifactClass.Text && TranslationFilePreparer.TryGetFormat(artifact.Path, out _) &&
                LanguageValidator.NormalizeToIso6392(artifact.Language) == language);
        }

        /// <summary>
        /// True se il mux dell'episodio aspetta un sottotitolo tradotto: una traduzione della corsia non l'ha ancora scritto, né l'utente
        /// ha mandato l'episodio al mux senza
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <returns>True se il mux aspetta</returns>
        private static bool HeldForTranslation(ProjectElement element, ProjectLane lane)
        {
            return lane.Translations.Exists(translation =>
                TranslationState(element, lane, translation).Status is not (ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings or ProjectStepStatus.Excluded));
        }

        /// <summary>
        /// True se il mux dell'episodio in una corsia aspetta un sottotitolo tradotto: quello della corsia e, nel primo remux, quello
        /// tradotto dal Source
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia del remux</param>
        /// <returns>True se il mux aspetta</returns>
        private static bool HeldForMux(Project project, ProjectElement element, ProjectLane lane)
        {
            return HeldForTranslation(element, lane) || (lane == RemuxLanes(project)[0] && lane != project.SourceLane && HeldForTranslation(element, project.SourceLane));
        }

        /// <summary>
        /// Esegue gli step in fondo accesi, nell'ordine scelto, sugli episodi con il remux fatto: per episodio la catena si ferma al primo
        /// step che non finisce. Dopo ogni scrittura il Risultato riprende dimensione e data, così alla riapertura resta fatto
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <param name="elementId">Solo questo episodio, vuoto per tutti</param>
        /// <returns>True se almeno uno step è partito</returns>
        private bool RunFinalSteps(Project project, ProjectLane lane, string elementId)
        {
            List<ProjectFinalStep> steps;
            List<ProjectElement> elements;
            lock (this.StateLock)
            {
                steps = ActiveFinalSteps(project);
                elements = project.Elements.Where(element => element.Included && (elementId.Length == 0 || element.Id == elementId) &&
                    StateOf(element, lane.Id, ProjectStepKind.Remux).Status == ProjectStepStatus.Done &&
                    steps.Select(step => StateOf(element, FINAL_LANE_ID, step.Kind).Status)
                        .FirstOrDefault(status => status is not (ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings), ProjectStepStatus.Done)
                        is ProjectStepStatus.Pending or ProjectStepStatus.Superseded).ToList();
            }

            MetadataDirectChangeService service = new MetadataDirectChangeService(AppSettingsService.Instance.Settings.Tools.MkvMergePath,
                AppSettingsService.Instance.Settings.Tools.MkvPropEditPath, AppSettingsService.Instance.Settings.Tools.MkvExtractPath,
                AppSettingsService.Instance.Settings.Tools.MediaInfoPath);
            for (int i = 0; i < elements.Count && !this.IsStopRequested(); i++)
            {
                ProjectElement element = elements[i];
                ProjectArtifact result;
                lock (this.StateLock)
                {
                    result = element.Artifacts.Find(item => item.Role == ProjectArtifactRole.Result && item.LaneId == lane.Id);
                }
                this.ReportProgress(i, elements.Count, this.ElementLabel(element));

                foreach (ProjectFinalStep step in steps)
                {
                    // La rinomina è l'ultimo step e si fa in fondo, in una chiamata sola per tutti gli episodi
                    if (step.Kind == ProjectStepKind.Rename)
                        break;
                    lock (this.StateLock)
                    {
                        ProjectStepStatus current = StateOf(element, FINAL_LANE_ID, step.Kind).Status;
                        if (current is ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings)
                            continue;
                        if (current is not (ProjectStepStatus.Pending or ProjectStepStatus.Superseded))
                            break;
                        SetState(element, FINAL_LANE_ID, step.Kind, ProjectStepStatus.Running, "");
                        this._store.Save(project);
                    }
                    this.NotifyRecordsChanged();

                    ProjectStepStatus status;
                    string reason = "";
                    if (result == null || !File.Exists(result.Path))
                    {
                        status = ProjectStepStatus.Error;
                        reason = AppText.T(TEXT_PREFIX + ".resultMissing");
                    }
                    else if (step.Kind == ProjectStepKind.Catalog)
                    {
                        (status, reason) = this.WriteCatalog(project, element, result.Path, service);
                    }
                    else
                    {
                        // Il preset si legge dalla copia del Project a ogni episodio: una copia guasta ferma lo step con il motivo
                        try
                        {
                            MetadataPresetService presets = new MetadataPresetService(AppSettingsService.Instance.ConfigFolder);
                            MkvMetadataPreset preset = presets.Load(Path.Combine(this._store.GetFolder(project.Id), ProjectPresetConfiguration.COPY_FILE));
                            MkvMetadataRecord record = service.ApplyPreset(result.Path, preset);
                            status = record.ExecutionMode == MkvMetadataExecutionMode.MkvMerge ? ProjectStepStatus.DoneWithWarnings : ProjectStepStatus.Done;
                            reason = status == ProjectStepStatus.DoneWithWarnings ? AppText.T(TEXT_PREFIX + ".presetRemuxed") : "";
                        }
                        catch (Exception ex)
                        {
                            if (!(ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is ArgumentException || ex is JsonException))
                                throw;
                            status = ProjectStepStatus.Error;
                            reason = ex.Message;
                        }
                    }

                    lock (this.StateLock)
                    {
                        SetState(element, FINAL_LANE_ID, step.Kind, status, reason);
                        StampResult(element, lane.Id);
                        this._store.Save(project);
                    }
                    if (status != ProjectStepStatus.Pending)
                        this.AppendLog(AppText.F(TEXT_PREFIX + ".finalStepLog", AppText.T(TEXT_PREFIX + ".stepName." + step.Kind), this.ElementLabel(element),
                            AppText.T(TEXT_PREFIX + ".status." + status) + (reason.Length > 0 ? " · " + reason : "")));
                    this.NotifyRecordsChanged();
                    if (status is not (ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings))
                        break;
                }
            }

            bool renamed = !this.IsStopRequested() && this.RunRename(project, lane, elementId);
            return elements.Count > 0 || renamed;
        }

        /// <summary>
        /// Rinomina in una chiamata sola i Risultati degli episodi arrivati alla rinomina. I nomi si calcolano con la pila salvata su tutti
        /// gli episodi del giro nell'ordine dell'elenco, partendo dal nome che il remux dà al file, così il contatore e i conflitti valgono
        /// per tutto il Project; un nome che collide ferma solo il suo episodio, che attende l'utente
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <param name="elementId">Solo questo episodio, vuoto per tutti</param>
        /// <returns>True se la rinomina è partita</returns>
        private bool RunRename(Project project, ProjectLane lane, string elementId)
        {
            List<ProjectElement> elements;
            List<ProjectElement> batch;
            List<RenameFileEntry> entries = new List<RenameFileEntry>();
            List<RenameMethod> methods;
            ProjectCatalogMatch catalog;
            bool usesCatalog;
            lock (this.StateLock)
            {
                List<ProjectFinalStep> steps = ActiveFinalSteps(project);
                int position = steps.FindIndex(step => step.Kind == ProjectStepKind.Rename);
                if (position < 0 || project.Rename == null)
                    return false;
                elements = project.Elements.Where(element => element.Included && !IsExcluded(element, lane)).ToList();
                batch = elements.Where(element => (elementId.Length == 0 || element.Id == elementId) &&
                    StateOf(element, lane.Id, ProjectStepKind.Remux).Status == ProjectStepStatus.Done &&
                    steps.Take(position).All(step => StateOf(element, FINAL_LANE_ID, step.Kind).Status is ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings) &&
                    StateOf(element, FINAL_LANE_ID, ProjectStepKind.Rename).Status is ProjectStepStatus.Pending or ProjectStepStatus.Superseded).ToList();
                if (batch.Count == 0)
                    return false;

                foreach (ProjectElement element in batch)
                    SetState(element, FINAL_LANE_ID, ProjectStepKind.Rename, ProjectStepStatus.Running, "");
                catalog = project.Catalog;
                usesCatalog = project.Rename.UsesCatalog;
                methods = project.Rename.ToMethods(catalog?.Title ?? "", RenameCatalogValues(project, elements));
                foreach (ProjectElement element in elements)
                {
                    string planned = PlannedPath(project, element);
                    string current = ExistingResultPath(element, lane);
                    entries.Add(new RenameFileEntry
                    {
                        FullPath = planned,
                        Name = Path.GetFileName(planned),
                        CurrentPath = current,
                        LastModified = current.Length > 0 ? File.GetLastWriteTime(current) : DateTime.MinValue
                    });
                }
                this._store.Save(project);
            }
            this.NotifyRecordsChanged();

            // I segnaposto tecnici si leggono dai Risultati che esistono, anche degli episodi già rinominati, che così restano al loro posto
            if (RenameMediaPlaceholders.UsesAny(methods))
            {
                MetadataMediaInfoReader reader = new MetadataMediaInfoReader(AppSettingsService.Instance.Settings.Tools.MediaInfoPath);
                for (int i = 0; i < entries.Count && !this.IsStopRequested(); i++)
                {
                    if (entries[i].CurrentPath.Length == 0)
                        continue;
                    this.ReportProgress(i, entries.Count, this.ElementLabel(elements[i]));
                    try
                    {
                        entries[i].MediaInfo = reader.ReadFile(entries[i].CurrentPath);
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is IOException || ex is InvalidOperationException || ex is JsonException || ex is Win32Exception))
                            throw;
                        entries[i].MediaInfoError = ex.Message;
                    }
                }
            }

            Dictionary<ProjectElement, (ProjectStepStatus Status, string Reason)> outcomes = new Dictionary<ProjectElement, (ProjectStepStatus Status, string Reason)>();
            List<RenamePreviewItem> moves = new List<RenamePreviewItem>();
            List<RenamePreviewItem> preview = RenameEngine.GeneratePreview(entries, methods);
            foreach (ProjectElement element in batch)
            {
                int index = elements.IndexOf(element);
                RenamePreviewItem item = preview[index];
                if (this.IsStopRequested())
                    outcomes[element] = (ProjectStepStatus.Pending, "");
                else if (entries[index].CurrentPath.Length == 0)
                    outcomes[element] = (ProjectStepStatus.Error, AppText.T(TEXT_PREFIX + ".resultMissing"));
                else if (usesCatalog && (catalog == null || !catalog.IsMatched(element.Id)))
                    outcomes[element] = (ProjectStepStatus.WaitingForUser, AppText.T(TEXT_PREFIX + ".catalogUnmatched"));
                else if (item.Skipped)
                    outcomes[element] = (ProjectStepStatus.Error, item.ErrorMessage);
                else if (item.HasConflict)
                    outcomes[element] = (ProjectStepStatus.WaitingForUser, AppText.T(TEXT_PREFIX + ".renameDuplicate"));
                else if (item.HasError)
                    outcomes[element] = (ProjectStepStatus.WaitingForUser, File.Exists(item.TargetFullPath) || Directory.Exists(item.TargetFullPath)
                        ? AppText.T(TEXT_PREFIX + ".renameExists") : item.ErrorMessage);
                else if (string.Equals(item.CurrentFullPath, item.TargetFullPath, StringComparison.Ordinal))
                    outcomes[element] = (ProjectStepStatus.Done, "");
                else
                    moves.Add(item);
            }

            RenameExecutionResult result = moves.Count > 0 ? new RenameExecutionService().Execute(moves) : new RenameExecutionResult();
            int done = 0;
            lock (this.StateLock)
            {
                foreach (ProjectElement element in batch)
                {
                    if (!outcomes.TryGetValue(element, out (ProjectStepStatus Status, string Reason) outcome))
                    {
                        // Il file spostato porta con sé il Risultato, che riprende percorso, dimensione e data
                        RenameFileOutcome file = result.Files.Find(item => item.OriginalFullPath == entries[elements.IndexOf(element)].FullPath);
                        if (file != null && file.Renamed)
                        {
                            element.Artifacts.Find(item => item.Role == ProjectArtifactRole.Result && item.LaneId == lane.Id).Path = file.TargetFullPath;
                            StampResult(element, lane.Id);
                        }
                        outcome = file == null ? (ProjectStepStatus.Error, result.ErrorMessage) : file.Renamed ? (ProjectStepStatus.Done, "") : (ProjectStepStatus.Error, file.ErrorMessage);
                    }
                    SetState(element, FINAL_LANE_ID, ProjectStepKind.Rename, outcome.Status, outcome.Reason);
                    if (outcome.Status == ProjectStepStatus.Done)
                        done++;
                }
                this._store.Save(project);
            }

            this.AppendLog(AppText.Count(TEXT_PREFIX + ".renameLog", done));
            this.NotifyRecordsChanged();
            return true;
        }

        /// <summary>
        /// Scrive sul Risultato di un episodio i dati del catalogo dell'abbinamento salvato, con la copertina scaricata
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="element">Episodio</param>
        /// <param name="resultPath">File del Risultato</param>
        /// <param name="service">Scrittura diretta dei metadati</param>
        /// <returns>Stato dello step e motivo; in attesa se lo stop arriva durante lo scaricamento</returns>
        private (ProjectStepStatus Status, string Reason) WriteCatalog(Project project, ProjectElement element, string resultPath, MetadataDirectChangeService service)
        {
            ProjectCatalogMatch saved;
            lock (this.StateLock)
            {
                saved = project.Catalog;
            }
            if (saved == null || !saved.IsMatched(element.Id))
                return (ProjectStepStatus.WaitingForUser, AppText.T(TEXT_PREFIX + ".catalogUnmatched"));

            // L'abbinamento si rimette sul percorso del Risultato al momento della scrittura
            MediaCatalogMatch match = saved.ToMatch(id => id == element.Id ? resultPath : "");
            MediaCatalogEdits edits = null;
            try
            {
                MkvMetadataRecord record = service.Read(resultPath);
                if (record == null)
                    return (ProjectStepStatus.Error, AppText.F("metadata.error.unreadableFile", resultPath));
                edits = MediaCatalogChangeBuilder.BuildEditsAsync(match, new List<MkvMetadataRecord> { record }, saved.TitleTemplate, this._downloader,
                    this.OperationCancellationToken).GetAwaiter().GetResult();
                if (edits.Files.Count > 0)
                    service.Execute(record, edits.Files[0].Changes, new MkvMetadataOptions { SourcePath = resultPath });
                return edits.CoverDiscarded ? (ProjectStepStatus.DoneWithWarnings, AppText.T("web.mediaCatalogMatch.coverDiscarded")) : (ProjectStepStatus.Done, "");
            }
            catch (OperationCanceledException)
            {
                return (ProjectStepStatus.Pending, "");
            }
            catch (Exception ex)
            {
                if (!(ex is MediaCatalogException || ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException))
                    throw;
                return (ProjectStepStatus.Error, ex.Message);
            }
            finally
            {
                if (edits != null)
                {
                    foreach (string tempFile in edits.TempFiles)
                        FileHelper.DeleteTempFile(tempFile);
                }
            }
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
            // La selezione avanzata, che vale solo nella prima corsia, torna con lo stato delle tracce del wizard
            RemuxTrackUiState trackUiState = RemuxLanes(project).IndexOf(lane) == 0 ? saved.TrackUiState : null;

            RemuxConfigurationDraft draft = new RemuxConfigurationDraft(options, saved.MuxKind, saved.PresetName, trackUiState);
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
            if (trackUiState != null && (!trackUiState.Matches(request) ||
                !trackUiState.ResultGroups.IsSubsetOf(snapshot.Groups.Select(group => group.Key))))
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
            // Al mux vanno solo gli episodi coi sottotitoli tradotti, o mandati senza, e i sottotitoli entrano come esterni con la base del
            // video da cui vengono; dopo la prima corsia il mux parte dal Risultato della precedente
            if (kind == RemuxOperationKind.Merge)
            {
                List<ProjectLane> remuxLanes = RemuxLanes(project);
                int position = remuxLanes.IndexOf(lane);
                // Il primo remux riceve anche i sottotitoli tradotti dal Source, con base Source
                HashSet<string> producers = new HashSet<string>(StringComparer.Ordinal) { lane.Id };
                if (position == 0)
                    producers.Add(project.SourceLane.Id);
                List<(int Index, List<ExternalSubtitle> Subtitles, string Chain)> inputs;
                lock (this.StateLock)
                {
                    elements = elements.Where(element => !HeldForMux(project, element, lane)).ToList();
                    if (position > 0)
                    {
                        // Dopo la prima corsia il mux parte solo dal Risultato fatto della precedente: senza il suo file l'episodio si
                        // ferma invece di muxare dal Source
                        ProjectLane previous = remuxLanes[position - 1];
                        elements = elements.FindAll(element => StateOf(element, previous.Id, ProjectStepKind.Remux).Status == ProjectStepStatus.Done);
                        foreach (ProjectElement element in elements.FindAll(item => ExistingResultPath(item, previous).Length == 0))
                        {
                            SetState(element, lane.Id, ProjectStepKind.Remux, ProjectStepStatus.Error, AppText.T(TEXT_PREFIX + ".resultMissing"));
                            elements.Remove(element);
                        }
                    }
                    inputs = elements.Select(element => (RecordIndexOf(this._merge, element, MatchOf(element, lane.Id).LangPath),
                        element.Artifacts.Where(artifact => producers.Contains(artifact.LaneId) && artifact.ProducedBy == ProjectStepKind.Translation && artifact.State == ProjectArtifactState.Valid)
                            .Select(artifact => new ExternalSubtitle
                            {
                                FilePath = artifact.Path,
                                Language = artifact.Language,
                                Name = "",
                                DefaultTrack = false,
                                ForcedTrack = artifact.TrackForced,
                                TimeBase = artifact.TimeBase == ProjectTimeBase.Source ? Options.EXTERNAL_SUBTITLE_BASE_SOURCE : Options.EXTERNAL_SUBTITLE_BASE_LANG,
                                Codec = ExternalSubtitle.CodecForExtension(Path.GetExtension(artifact.Path)),
                                Charset = artifact.Encoding.Length > 0 ? artifact.Encoding : ExternalSubtitle.DEFAULT_CHARSET
                            }).ToList(), position == 0 ? "" : ExistingResultPath(element, remuxLanes[position - 1]))).ToList();
                }
                foreach ((int index, List<ExternalSubtitle> subtitles, string chain) in inputs)
                    this._merge.SetMuxInputs(index, subtitles, chain);
            }

            List<int> indices = elements.Select(element => RecordIndexOf(this._merge, element, MatchOf(element, lane.Id).LangPath))
                .Where(index => index >= 0).ToList();
            if (this.IsStopRequested())
                return null;
            if (indices.Count == 0)
                return new RemuxOperationOutcome(kind, true, false);
            lock (this.StateLock)
            {
                this._interrupted.ExceptWith(elements.Select(element => WorkKey(lane.Id, element.Id)));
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
                bool started = kind == RemuxOperationKind.Analysis ? this._merge.AnalyzeFiles(indices) : this._merge.MergeFiles(indices, true);
                if (!started)
                    return null;
                done.Wait();
            }
            finally
            {
                this._merge.OperationCompleted -= Completed;
            }

            this.HandleRemuxRecordsChanged();
            // L'analisi fermata sull'ultimo episodio finisce senza dirsi fermata: vale anche lo stop chiesto al Project
            if (outcome != null && (outcome.Stopped || this.IsStopRequested()))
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
                        SetState(element, lane.Id, ProjectStepKind.Remux, resume, "");
                        this._interrupted.Add(WorkKey(lane.Id, element.Id));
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
                pending = project.Elements.Where(element => this._unrestored.Contains(WorkKey(lane.Id, element.Id)))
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
                    this._unrestored.Remove(WorkKey(lane.Id, element.Id));
                    if (work?.ManualMap != null)
                        this._editMapDurations[WorkKey(lane.Id, element.Id)] = (work.SourceDurationMs, work.LanguageDurationMs, work.SourceTailToleranceMs);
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
            bool frameSyncOnly = options.FrameSync && !options.DeepAnalysis;
            bool changed = false;
            List<string> logs = new List<string>();
            lock (this.StateLock)
            {
                Project project = this._project;
                ProjectLane lane = project == null ? null : StepLanes(project).Find(item => item.Id == this._remuxLaneId);
                if (lane == null)
                    return;

                foreach (ProjectElement element in project.Elements.Where(item => item.Included))
                {
                    string lang = MatchOf(element, lane.Id).LangPath;
                    FileProcessingRecord record = lang.Length == 0 ? null : records.Find(item =>
                        string.Equals(item.SourceFilePath, element.SourcePath, StringComparison.Ordinal) && string.Equals(item.LangFilePath, lang, StringComparison.Ordinal));
                    ProjectStepState state = StateOf(element, lane.Id, ProjectStepKind.Remux);
                    if (record == null || state.Status == ProjectStepStatus.Excluded)
                        continue;

                    // L'episodio interrotto da uno stop tiene il suo stato contro l'errore che lo stop lascia nella card; lo libera un'azione
                    // a mano nella card, cioè un'operazione partita senza il giro o una mappa applicata
                    bool manual = !this.BusyState && this._merge.IsBusy &&
                        (record.Status == FileStatus.Analyzing || record.Status == FileStatus.Processing || record.Status == FileStatus.Encoding);
                    string key = WorkKey(lane.Id, element.Id);
                    if (manual || record.Status == FileStatus.Analyzed || record.Status == FileStatus.Done)
                        this._interrupted.Remove(key);
                    bool held = this._interrupted.Contains(key);
                    (ProjectStepStatus status, string reason) = record.Status switch
                    {
                        FileStatus.Pending => (ProjectStepStatus.Pending, ""),
                        FileStatus.Analyzing or FileStatus.Processing or FileStatus.Encoding => (ProjectStepStatus.Running, ""),
                        FileStatus.Analyzed => (ProjectStepStatus.Analyzed, ""),
                        FileStatus.Done => (ProjectStepStatus.Done, ""),
                        FileStatus.Skipped => (ProjectStepStatus.Error, record.SkipReason ?? ""),
                        // Un'analisi rifiutata con la mappa candidata, o un frame-sync riuscito sotto soglia, attende l'utente nell'editor
                        FileStatus.Error when (frameSyncOnly ? record.FrameSyncResult != null && record.FrameSyncResult.Success : record.DeepAnalysisMap != null)
                            => (ProjectStepStatus.WaitingForUser, record.ErrorMessage ?? ""),
                        _ => (ProjectStepStatus.Error, record.ErrorMessage ?? "")
                    };
                    // Il file scritto dal remux, se è nuovo rispetto al Risultato dell'episodio
                    FileInfo written = record.Status == FileStatus.Done && !string.IsNullOrEmpty(record.ResultFilePath) ? new FileInfo(record.ResultFilePath) : null;
                    ProjectArtifact result = element.Artifacts.Find(item => item.Role == ProjectArtifactRole.Result && item.LaneId == lane.Id);
                    bool fresh = written != null && written.Exists && !(result != null && result.Path == record.ResultFilePath && result.Size == written.Length &&
                        result.ModifiedAt == new DateTimeOffset(written.LastWriteTimeUtc));
                    // Un episodio muxato prima della riapertura resta fatto: la card lo ha ricaricato in attesa. Uno superato dal rimux della
                    // corsia precedente resta superato finché il suo mux non scrive un file nuovo
                    if (!held && !(state.Status is ProjectStepStatus.Done or ProjectStepStatus.Superseded && status == ProjectStepStatus.Pending) &&
                        !(state.Status == ProjectStepStatus.Superseded && status == ProjectStepStatus.Done && !fresh) && (state.Status != status || state.Reason != reason))
                    {
                        // Il remux di un episodio finito che riparte supera i Risultati delle corsie che seguono e gli step in fondo, che si
                        // rifanno sul file nuovo
                        if (state.Status == ProjectStepStatus.Done && status != ProjectStepStatus.Done)
                        {
                            foreach (ProjectLane next in RemuxLanes(project).Skip(RemuxLanes(project).IndexOf(lane) + 1))
                            {
                                if (StateOf(element, next.Id, ProjectStepKind.Remux).Status == ProjectStepStatus.Done)
                                    SetState(element, next.Id, ProjectStepKind.Remux, ProjectStepStatus.Superseded, "");
                            }
                            logs.Add(this.Supersede(element, ActiveFinalSteps(project)));
                        }
                        SetState(element, lane.Id, ProjectStepKind.Remux, status, reason);
                        changed = true;
                    }

                    // Il file scritto dal remux diventa il Risultato dell'episodio, con dimensione e data per riconoscerlo alla riapertura
                    if (fresh)
                    {
                        // Il Risultato superato, rinominato altrove, si cancella solo ora che il mux nuovo è riuscito
                        if (result != null && result.Path != record.ResultFilePath && File.Exists(result.Path))
                        {
                            try
                            {
                                File.Delete(result.Path);
                            }
                            catch (Exception ex)
                            {
                                if (!(ex is IOException || ex is UnauthorizedAccessException))
                                    throw;
                                logs.Add(AppText.F(TEXT_PREFIX + ".oldResultKept", this.ElementLabel(element), result.Path, ex.Message));
                            }
                        }
                        element.Artifacts.RemoveAll(item => item.Role == ProjectArtifactRole.Result && item.LaneId == lane.Id);
                        element.Artifacts.Add(new ProjectArtifact
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            Kind = ProjectArtifactKind.Video,
                            Role = ProjectArtifactRole.Result,
                            Format = MediaContainerFormats.OUTPUT_EXTENSION.TrimStart('.'),
                            LaneId = lane.Id,
                            ProducedBy = ProjectStepKind.Remux,
                            Path = record.ResultFilePath,
                            Size = written.Length,
                            ModifiedAt = new DateTimeOffset(written.LastWriteTimeUtc),
                            State = ProjectArtifactState.Valid
                        });
                        changed = true;
                    }
                    if (!this._unrestored.Contains(key))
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

            foreach (string line in logs.Where(item => item.Length > 0))
                this.AppendLog(line);
            if (changed)
                this.NotifyRecordsChanged();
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
                if (this._editMapDurations.TryGetValue(WorkKey(lane.Id, element.Id), out (double Source, double Language, double Tail) durations))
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
                    this._editMapDurations[WorkKey(this._remuxLaneId, element.Id)] = (sourceDurationMs, languageDurationMs, sourceTailToleranceMs);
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
            bool work = false;
            bool stuck = false;
            List<ProjectFinalStep> steps = ActiveFinalSteps(project);
            foreach (ProjectElement element in project.Elements.Where(item => item.Included))
            {
                foreach (ProjectLane lane in StepLanes(project))
                {
                    ProjectStepStatus? remux = RemuxLanes(project).Contains(lane) ? StateOf(element, lane.Id, ProjectStepKind.Remux).Status : null;
                    List<ProjectStepStatus> extractions = lane.Extractions.ConvertAll(extraction => ExtractionState(element, lane, extraction).Status);
                    work |= remux is ProjectStepStatus.Pending or ProjectStepStatus.Running or ProjectStepStatus.Analyzed or ProjectStepStatus.Superseded;
                    work |= extractions.Exists(extraction => extraction is ProjectStepStatus.Pending or ProjectStepStatus.Running or ProjectStepStatus.Superseded);
                    // La traduzione che attende glossario, revisione o ripresa è lavoro da fare con «Prosegui»; senza file Lang non parte mai
                    if (MatchOf(element, lane.Id).LangPath.Length > 0 && !IsExcluded(element, ResultLane(project)))
                        work |= lane.Translations.Exists(translation =>
                            TranslationState(element, lane, translation).Status is ProjectStepStatus.Pending or ProjectStepStatus.Running or ProjectStepStatus.WaitingForUser);
                    stuck |= extractions.Exists(extraction => extraction is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser);
                }
                stuck |= StuckState(project, element) != null;
                // A remux fatto resta lavoro il primo step in fondo acceso non ancora fatto
                ProjectStepStatus status = StateOf(element, ResultLane(project).Id, ProjectStepKind.Remux).Status;
                if (status == ProjectStepStatus.Done)
                    work |= steps.Select(step => StateOf(element, FINAL_LANE_ID, step.Kind).Status)
                        .FirstOrDefault(final => final is not (ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings), ProjectStepStatus.Done)
                        is ProjectStepStatus.Pending or ProjectStepStatus.Running or ProjectStepStatus.Superseded;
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
        /// Episodi fermi in uno step: in errore o in attesa dell'utente
        /// </summary>
        /// <param name="project">Project</param>
        /// <returns>Episodi nell'ordine dell'elenco</returns>
        private List<ProjectElement> StuckElements(Project project)
        {
            lock (this.StateLock)
            {
                return project.Elements.Where(element => element.Included && StuckState(project, element) != null).ToList();
            }
        }

        /// <summary>
        /// Fermata dopo l'analisi: log e toast con gli episodi che attendono e il loro motivo
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="stuck">Episodi fermi</param>
        private void NotifyWaiting(Project project, List<ProjectElement> stuck)
        {
            string detail;
            lock (this.StateLock)
            {
                // Dopo gli episodi fermi, una volta sola, quello che le traduzioni aspettano: glossario, revisione, ripresa
                List<string> parts = stuck.Select(element =>
                    {
                        ProjectStepState state = StuckState(project, element);
                        ProjectLane lane = StepLanes(project).Find(item => item.Id == state.LaneId);
                        if (lane != null && state.Step is ProjectStepKind.Extraction or ProjectStepKind.Translation)
                            return AppText.F(TEXT_PREFIX + ".waitingSubtitle", this.ElementLabel(element),
                                lane.Translations.Find(translation => MissingSubtitle(project, element, lane, translation)).Settings.TargetLanguage);
                        if (state.Step == ProjectStepKind.Remux)
                            return AppText.F(state.Status == ProjectStepStatus.WaitingForUser && MatchOf(element, lane.Id).LangPath.Length > 0 ? TEXT_PREFIX + ".waitingEditMap"
                                : TEXT_PREFIX + ".waitingReason", this.ElementLabel(element), state.Reason);
                        return AppText.F(TEXT_PREFIX + ".waitingReason", this.ElementLabel(element), AppText.F(TEXT_PREFIX + ".stepReason", this.StepName(state), state.Reason));
                    }).ToList();
                parts.AddRange(StepLanes(project).SelectMany(lane => lane.Translations.SelectMany(translation => project.Elements
                    .Where(element => element.Included && MatchOf(element, lane.Id).LangPath.Length > 0)
                    .Select(element => TranslationState(element, lane, translation)).Where(state => state.Status == ProjectStepStatus.WaitingForUser)
                    .Select(state => state.Reason))).Distinct());
                detail = parts.Count == 0 ? AppText.Count(TEXT_PREFIX + ".waitingAnalyzed", project.Elements.Count(element => RemuxLanes(project).Exists(lane =>
                    this.ElementsIn(project, lane, ProjectStepStatus.Analyzed).Contains(element)))) : string.Join(" · ", parts);
            }

            this.AppendLog(AppText.T(TEXT_PREFIX + ".run.WaitingForUser"));
            this.RunNotice?.Invoke(AppText.T(TEXT_PREFIX + ".run.WaitingForUser"), detail);
        }

        /// <summary>
        /// Fine del giro: log e, con episodi fermi, toast che li elenca
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="state">Stato del giro alla fine</param>
        private void NotifyEnd(Project project, ProjectRunState state)
        {
            string stuck;
            int done;
            int excluded;
            lock (this.StateLock)
            {
                // Fra gli episodi fermi alla fine c'è anche quello con un'estrazione in errore, che non ha fermato il remux
                stuck = string.Join(", ", project.Elements.Where(element => element.Included && (StuckState(project, element) != null ||
                    StepLanes(project).Exists(lane => lane.Extractions.Exists(extraction =>
                        ExtractionState(element, lane, extraction).Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser)))).Select(this.ElementLabel));
                done = this.ElementsIn(project, ResultLane(project), ProjectStepStatus.Done).Count;
                excluded = project.Elements.Count(element => element.Included && IsExcluded(element, ResultLane(project)));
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
                this.NotifyWaiting(project, this.StuckElements(project));
            }
        }

        /// <summary>
        /// Cambia lo stato di un episodio in uno step; da chiamare sotto StateLock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="laneId">Corsia, vuota per gli step in fondo</param>
        /// <param name="step">Step</param>
        /// <param name="status">Stato</param>
        /// <param name="reason">Motivo</param>
        /// <param name="stepId">Estrazione o traduzione della corsia, vuoto per gli altri step</param>
        private static void SetState(ProjectElement element, string laneId, ProjectStepKind step, ProjectStepStatus status, string reason, string stepId = "")
        {
            ProjectStepState state = StateOf(element, laneId, step, stepId);
            state.Status = status;
            state.Reason = reason;
            state.UpdatedAt = DateTimeOffset.Now;
        }

        /// <summary>
        /// Supera gli step in fondo di un episodio che erano già passati: il file su cui lavorano cambia e vanno rifatti. Da chiamare
        /// sotto StateLock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="steps">Step da superare</param>
        /// <returns>Riga di log con gli step superati, vuota se nessuno</returns>
        private string Supersede(ProjectElement element, IEnumerable<ProjectFinalStep> steps)
        {
            List<string> names = new List<string>();
            foreach (ProjectFinalStep step in steps)
            {
                if (StateOf(element, FINAL_LANE_ID, step.Kind).Status is ProjectStepStatus.Pending or ProjectStepStatus.Excluded or ProjectStepStatus.Superseded)
                    continue;
                SetState(element, FINAL_LANE_ID, step.Kind, ProjectStepStatus.Superseded, "");
                names.Add(AppText.T(TEXT_PREFIX + ".stepName." + step.Kind));
            }

            if (names.Count == 0)
                return "";
            string list = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + AppText.T(TEXT_PREFIX + ".listAnd") + names[names.Count - 1];
            return AppText.Count(TEXT_PREFIX + ".superseded", names.Count, this.ElementLabel(element), list);
        }

        /// <summary>
        /// Cartella di lavoro di un episodio in una corsia, dentro la cartella del Project: sparisce con il Project. Una cartella per
        /// corsia tiene separati i file estratti da video con lo stesso nome
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <returns>Percorso completo</returns>
        private string WorkFolder(Project project, ProjectElement element, ProjectLane lane)
        {
            return Path.Combine(this._store.GetFolder(project.Id), WORK_FOLDER, element.Id, lane.Id);
        }

        /// <summary>
        /// Cartella dentro la destinazione con i video intermedi delle corsie prima dell'ultima
        /// </summary>
        /// <param name="project">Project</param>
        /// <returns>Percorso completo, vuoto senza destinazione</returns>
        private static string IntermediateRoot(Project project)
        {
            return string.IsNullOrWhiteSpace(project.DestinationFolder) ? "" : Path.Combine(project.DestinationFolder, INTERMEDIATE_FOLDER_PREFIX + project.Id);
        }

        /// <summary>
        /// Cartella dove il remux di una corsia scrive: la destinazione per l'ultima, una cartella dei video intermedi per le altre
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <returns>Percorso completo</returns>
        private static string LaneDestination(Project project, ProjectLane lane)
        {
            return lane == ResultLane(project) ? project.DestinationFolder : Path.Combine(IntermediateRoot(project), lane.Id);
        }

        /// <summary>
        /// Vincoli di una corsia nella catena: il video si ricodifica solo nell'ultima, perché le analisi delle corsie dopo una
        /// ricodifica non varrebbero più; la selezione avanzata delle tracce vale solo nella prima, l'unica che ha davanti il file da
        /// cui muxa
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="lane">Corsia</param>
        /// <param name="options">Opzioni del remux della corsia</param>
        private static void ConstrainLane(Project project, ProjectLane lane, Options options)
        {
            List<ProjectLane> lanes = RemuxLanes(project);
            int index = lanes.IndexOf(lane);
            if (index < lanes.Count - 1)
                options.EncodingProfileName = "";
            if (index > 0)
                options.ExplicitTrackSelection = null;
        }

        /// <summary>
        /// Chiave di un episodio in una corsia per il lavoro a mano tenuto in memoria
        /// </summary>
        /// <param name="laneId">Corsia</param>
        /// <param name="elementId">Episodio</param>
        /// <returns>Chiave</returns>
        private static string WorkKey(string laneId, string elementId)
        {
            return laneId + "/" + elementId;
        }

        /// <summary>
        /// Percorso che il remux dà al Risultato di un episodio nella destinazione: il nome di partenza della rinomina e la chiave dei
        /// valori del catalogo
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="element">Episodio</param>
        /// <returns>Percorso completo</returns>
        private static string PlannedPath(Project project, ProjectElement element)
        {
            return new PipelineOutputManager().ComputeFinalOutputPath(element.SourcePath, new Options
            {
                SourceFolder = project.SourcePath,
                DestinationFolder = project.DestinationFolder
            });
        }

        /// <summary>
        /// Percorso del Risultato di un episodio, se il file esiste
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lane">Corsia</param>
        /// <returns>Percorso, vuoto senza Risultato o senza file</returns>
        private static string ExistingResultPath(ProjectElement element, ProjectLane lane)
        {
            ProjectArtifact result = element.Artifacts.Find(item => item.Role == ProjectArtifactRole.Result && item.LaneId == lane.Id);
            return result != null && File.Exists(result.Path) ? result.Path : "";
        }

        /// <summary>
        /// Valori del catalogo della rinomina per gli episodi abbinati, per percorso pianificato del Risultato; da chiamare sotto
        /// StateLock
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="elements">Episodi</param>
        /// <returns>Valori per percorso, vuoto senza abbinamento</returns>
        private static Dictionary<string, Dictionary<string, string>> RenameCatalogValues(Project project, List<ProjectElement> elements)
        {
            Dictionary<string, Dictionary<string, string>> values = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (ProjectElement element in elements)
            {
                Dictionary<string, string> matched = project.Catalog?.RenameValues(element.Id);
                if (matched != null)
                    values[PlannedPath(project, element)] = matched;
            }

            return values;
        }

        /// <summary>
        /// Riprende dimensione e data del Risultato dal file, dopo una scrittura degli step in fondo; da chiamare sotto StateLock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="laneId">Corsia del remux</param>
        private static void StampResult(ProjectElement element, string laneId)
        {
            ProjectArtifact result = element.Artifacts.Find(item => item.Role == ProjectArtifactRole.Result && item.LaneId == laneId);
            FileInfo file = result != null ? new FileInfo(result.Path) : null;
            if (file == null || !file.Exists)
                return;
            result.Size = file.Length;
            result.ModifiedAt = new DateTimeOffset(file.LastWriteTimeUtc);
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
        /// True se la card Traduzione ha aperto il lavoro di traduzione del Project aperto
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
        /// True se il glossario del lavoro di traduzione è da approvare: «Prosegui» resta spento
        /// </summary>
        public bool GlossaryPending
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._pendingGlossaries.Count > 0;
                }
            }
        }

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
