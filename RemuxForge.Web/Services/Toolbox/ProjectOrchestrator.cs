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
                foreach (ProjectLane lane in project.Lanes)
                    this.ReadLangFiles(lane);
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
        /// Cancella un Project con tutto il suo stato su disco
        /// </summary>
        /// <param name="project">Project dell'elenco</param>
        /// <returns>True se cancellato</returns>
        public bool DeleteProject(Project project)
        {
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
                if (lane == null)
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
                if (element != null)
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
                if (element == null || string.IsNullOrEmpty(langPath))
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
        public Task<RemuxApplyResult> SaveRemuxConfiguration(string laneId, RemuxConfigurationDraft draft)
        {
            List<PipelineInitializationIssue> errors = draft.Validate();
            if (errors.Count > 0)
                return Task.FromResult(new RemuxApplyResult(false, errors, Array.Empty<PipelineInitializationIssue>()));

            ProjectRemuxConfiguration configuration = new ProjectRemuxConfiguration
            {
                Options = draft.BuildOptions(),
                MuxKind = draft.MuxKind,
                PresetName = draft.PresetName,
                TrackUiState = draft.CaptureTrackUiState()
            };
            string label = "";
            this.Change(project =>
            {
                ProjectLane lane = project.Lanes.Find(item => item.Id == laneId);
                if (lane == null)
                    return;
                lane.Remux = configuration;
                label = this.LaneLabel(lane);
                if (draft.HasCurrentSnapshot)
                    this._previews[lane.Id] = (draft.SnapshotRequest, draft.Snapshot);
            });

            this.AppendLog(AppText.F(TEXT_PREFIX + ".remuxSaved", label));
            return Task.FromResult(new RemuxApplyResult(true, Array.Empty<PipelineInitializationIssue>(), Array.Empty<PipelineInitializationIssue>()));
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
        private void ResetOpenState(Project project)
        {
            this._project = project;
            this._langFiles.Clear();
            this._previews.Clear();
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
