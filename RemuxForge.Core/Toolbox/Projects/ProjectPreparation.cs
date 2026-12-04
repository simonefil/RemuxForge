using RemuxForge.Core.Audio;
using RemuxForge.Core.Configuration;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Media.Mkv;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using RemuxForge.Core.Tools;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Preparazione del Project: sincronizzazione di ogni Lang con il Source per tutti gli episodi, fermata, poi scrittura dei pezzi
    /// di ogni input nella cartella di lavoro. Tiene in memoria un record per episodio e Lang, con un indice stabile finché il Project
    /// resta aperto
    /// </summary>
    public sealed class ProjectPreparation
    {
        #region Costanti

        /// <summary>
        /// Cartella dei pezzi dentro la cartella del Project
        /// </summary>
        private const string WORK_FOLDER = "work";

        /// <summary>
        /// Audio e sottotitoli di una Lang allineati al Source
        /// </summary>
        private const string LANG_MEDIA_FILE = "lang.mka";

        /// <summary>
        /// Capitoli di una Lang allineati al Source
        /// </summary>
        private const string CHAPTERS_FILE = "chapters.xml";

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Project preparato
        /// </summary>
        private readonly Project _project;

        /// <summary>
        /// Cartella del Project
        /// </summary>
        private readonly string _projectFolder;

        /// <summary>
        /// Lock dello stato del Project condiviso con chi lo mostra
        /// </summary>
        private readonly object _lock;

        /// <summary>
        /// Righe di log per l'utente
        /// </summary>
        private readonly Action<string> _log;

        /// <summary>
        /// Avviso di Project cambiato: salvataggio e aggiornamento della vista
        /// </summary>
        private readonly Action _changed;

        /// <summary>
        /// Pipeline e opzioni di ogni Lang, rifatte a ogni operazione dalle impostazioni correnti
        /// </summary>
        private readonly Dictionary<string, (Options Options, ProcessingPipeline Pipeline)> _langs;

        /// <summary>
        /// Chiave episodio e Lang di ogni indice di record, in ordine di nascita
        /// </summary>
        private readonly List<string> _recordKeys;

        /// <summary>
        /// Record di ogni episodio e Lang
        /// </summary>
        private readonly Dictionary<string, FileProcessingRecord> _records;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="projectFolder">Cartella del Project</param>
        /// <param name="stateLock">Lock dello stato del Project</param>
        /// <param name="log">Righe di log per l'utente</param>
        /// <param name="changed">Avviso di Project cambiato, chiamato fuori dal lock</param>
        public ProjectPreparation(Project project, string projectFolder, object stateLock, Action<string> log, Action changed)
        {
            this._project = project;
            this._projectFolder = projectFolder;
            this._lock = stateLock;
            this._log = log;
            this._changed = changed;
            this._langs = new Dictionary<string, (Options, ProcessingPipeline)>(StringComparer.Ordinal);
            this._recordKeys = new List<string>();
            this._records = new Dictionary<string, FileProcessingRecord>(StringComparer.Ordinal);
            this.Inventory = null;
        }

        #endregion

        #region Eventi

        /// <summary>
        /// Fermata o fine del giro da mostrare all'utente: titolo e dettaglio con gli episodi
        /// </summary>
        public event Action<string, string> Notice;

        #endregion

        #region Proprietà

        /// <summary>
        /// Inventario corrente delle tracce degli episodi inclusi
        /// </summary>
        public ProjectInventory Inventory { get; set; }

        #endregion

        #region Metodi pubblici statici

        /// <summary>
        /// Motivo per cui la Definizione non permette di avviare il giro
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="inventory">Inventario delle tracce, null se non letto</param>
        /// <returns>Motivo, vuoto se il giro può partire</returns>
        public static string StartError(Project project, ProjectInventory inventory)
        {
            List<ProjectElement> included = project.Elements.Where(element => element.Included).ToList();
            if (string.IsNullOrWhiteSpace(project.SourcePath))
                return AppText.T("toolbox.project.sourceRequired");
            if (string.IsNullOrWhiteSpace(project.DestinationFolder))
                return AppText.T("toolbox.project.destinationRequired");
            if (included.Count == 0)
                return AppText.T("toolbox.project.noEpisodes");
            if (inventory == null || !inventory.Complete)
                return AppText.T("toolbox.project.tracksNotRead");
            if (project.IsTitleRequired())
            {
                if (project.Catalog == null || string.IsNullOrEmpty(project.Catalog.Title))
                    return AppText.T("toolbox.project.titleRequired");
                ProjectElement unmatched = included.Find(element => !project.Catalog.IsMatched(element.Id));
                if (unmatched != null)
                    return AppText.F("toolbox.project.catalogUnmatched", Path.GetFileName(unmatched.SourcePath));
            }
            foreach (ProjectResultRow row in project.Rows.Where(item => item.Kind == ProjectRowKind.Group))
            {
                ProjectTrackGroup group = inventory.GroupOf(row);
                if (project.IsConversionRequired(row, group) && (row.Conversion == null || string.IsNullOrEmpty(row.Conversion.Format)))
                    return AppText.F("toolbox.project.conversionRequired", group.Group.Language + " · " + group.Group.Codec + " · " + group.Group.Channels + "ch (" +
                        project.InputLabel(row.InputId) + ")");
            }

            return "";
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Primo avvio: gli episodi inclusi in attesa per ogni Lang preparata, quelli senza file Lang fermi con il motivo; sincronizza
        /// tutti, poi si ferma o scrive i pezzi
        /// </summary>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void Start(CancellationToken cancellationToken)
        {
            lock (this._lock)
            {
                foreach (ProjectElement element in this._project.Elements.Where(item => item.Included && !IsExcluded(item)))
                {
                    element.ManualWork.Clear();
                    element.Pieces.RemoveAll(piece => piece.Kind is ProjectPieceKind.LangMedia or ProjectPieceKind.Chapters or ProjectPieceKind.SourceAudio);
                    element.States.RemoveAll(state => state.Step is ProjectStepKind.Synchronization or ProjectStepKind.Pieces);
                    foreach (ProjectLang lang in this.LangsOf(element))
                    {
                        bool missing = element.MatchOf(lang.Id) is not { LangPath.Length: > 0 };
                        element.SetState(ProjectStepKind.Synchronization, lang.Id, missing ? ProjectStepStatus.WaitingForUser : ProjectStepStatus.Pending,
                            missing ? AppText.T("toolbox.project.missingLang") : "");
                    }
                    if (this.SourceTracksOf(element).Count > 0)
                        element.SetState(ProjectStepKind.Pieces, Project.SOURCE_INPUT_ID, ProjectStepStatus.Pending, "");
                }
                this._project.RunPhase = ProjectRunPhase.Synchronization;
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();
            this._log(AppText.Count("toolbox.project.runStarted", this._project.Elements.Count(element => element.Included && !IsExcluded(element))));
            this.Run(false, cancellationToken);
        }

        /// <summary>
        /// Prosegue dalla fermata: finisce le sincronizzazioni rimaste, oppure scrive i pezzi degli episodi sincronizzati; quelli in
        /// errore o in attesa restano fermi
        /// </summary>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void Proceed(CancellationToken cancellationToken)
        {
            bool approved;
            lock (this._lock)
            {
                approved = this._project.RunPhase == ProjectRunPhase.Pieces;
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();
            this.Run(approved, cancellationToken);
        }

        /// <summary>
        /// Riapertura di un giro avviato: i passi interrotti tornano in attesa, le sincronizzazioni fatte e non ancora diventate pezzi si
        /// rifanno con il lavoro a mano salvato. Un giro chiuso mentre lavorava riprende da dove era; uno fermo resta alla sua fermata
        /// </summary>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void Resume(CancellationToken cancellationToken)
        {
            ProjectRunState prior;
            List<(ProjectElement Element, ProjectLang Lang)> recompute = new List<(ProjectElement, ProjectLang)>();
            lock (this._lock)
            {
                prior = this._project.RunState;
                foreach (ProjectElement element in this._project.Elements.Where(item => item.Included))
                {
                    foreach (ProjectStepState state in element.States.Where(item => item.Status == ProjectStepStatus.Running))
                        state.Status = ProjectStepStatus.Pending;
                    foreach (ProjectLang lang in this.LangsOf(element))
                    {
                        ProjectStepStatus sync = element.StateOf(ProjectStepKind.Synchronization, lang.Id).Status;
                        // Pezzi intatti: stessi file, dimensione e data di quando sono stati scritti
                        bool piecesDone = element.StateOf(ProjectStepKind.Pieces, lang.Id).Status == ProjectStepStatus.Done &&
                            element.Pieces.Where(piece => piece.InputId == lang.Id).All(piece =>
                            {
                                FileInfo file = new FileInfo(piece.Path);
                                return file.Exists && file.Length == piece.Size && new DateTimeOffset(file.LastWriteTimeUtc) == piece.ModifiedAt;
                            });
                        if (sync == ProjectStepStatus.Done && !piecesDone)
                        {
                            element.SetState(ProjectStepKind.Synchronization, lang.Id, ProjectStepStatus.Pending, "");
                            element.SetState(ProjectStepKind.Pieces, lang.Id, ProjectStepStatus.Pending, "");
                        }
                        else if (sync is ProjectStepStatus.Analyzed or ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser &&
                            element.MatchOf(lang.Id) is { LangPath.Length: > 0 })
                            recompute.Add((element, lang));
                    }
                }
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();

            try
            {
                if (prior == ProjectRunState.Working)
                {
                    this.Run(this._project.RunPhase == ProjectRunPhase.Pieces, cancellationToken);
                    return;
                }
                // Un giro fermo ricalcola solo le sincronizzazioni che c'erano: gli altri episodi aspettano «Prosegui»
                this.PrepareLangs();
                foreach (IGrouping<ProjectLang, (ProjectElement Element, ProjectLang Lang)> byLang in recompute.GroupBy(item => item.Lang))
                    this.Synchronize(byLang.Key, byLang.Select(item => item.Element).ToList(), cancellationToken);
                this.Finish(prior == ProjectRunState.Stopped ? ProjectRunState.Stopped : this.IdleRunState(), false);
            }
            catch (OperationCanceledException)
            {
                this.Finish(ProjectRunState.Stopped, false);
                this._log(AppText.T("toolbox.project.runStopped"));
            }
        }

        /// <summary>
        /// Ripete un episodio: le Lang con la sincronizzazione valida riscrivono i pezzi, le altre si sincronizzano di nuovo e aspettano
        /// la fermata; i pezzi del Source in errore si riscrivono
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void Retry(string elementId, CancellationToken cancellationToken)
        {
            ProjectElement element = this._project.Elements.Find(item => item.Id == elementId);
            if (element == null)
                return;
            lock (this._lock)
            {
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();
            this._log(AppText.F("toolbox.project.retry", this.ElementLabel(element)));
            try
            {
                this.PrepareLangs();
                foreach (ProjectLang lang in this.LangsOf(element))
                {
                    FileProcessingRecord record = this.RecordOf(element.Id, lang.Id);
                    ProjectStepStatus sync = element.StateOf(ProjectStepKind.Synchronization, lang.Id).Status;
                    bool done = sync == ProjectStepStatus.Done;
                    bool valid = record != null && (sync == ProjectStepStatus.Analyzed || done) &&
                        record.Status is FileStatus.Analyzed or FileStatus.Done or FileStatus.MuxError;
                    if (!valid)
                        this.Synchronize(lang, new List<ProjectElement> { element }, cancellationToken);
                    if (valid || done)
                        this.WriteLangPieces(lang, element, cancellationToken);
                }
                if (this.SourceTracksOf(element).Count > 0 &&
                    element.StateOf(ProjectStepKind.Pieces, Project.SOURCE_INPUT_ID).Status is ProjectStepStatus.Error or ProjectStepStatus.Pending)
                    this.WriteSourcePieces(element, cancellationToken);
                this.Finish(this.IdleRunState(), false);
            }
            catch (OperationCanceledException)
            {
                this.Finish(ProjectRunState.Stopped, false);
                this._log(AppText.T("toolbox.project.runStopped"));
            }
        }

        /// <summary>
        /// Riscrive i pezzi di una Lang di un episodio dopo una correzione, se erano già stati scritti; prima dei pezzi la correzione
        /// aspetta «Prosegui»
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void RedoPieces(string elementId, string langId, CancellationToken cancellationToken)
        {
            ProjectElement element = this._project.Elements.Find(item => item.Id == elementId);
            ProjectLang lang = this._project.Langs.Find(item => item.Id == langId);
            if (element == null || lang == null)
                return;
            lock (this._lock)
            {
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();
            try
            {
                this.PrepareLangs();
                this.WriteLangPieces(lang, element, cancellationToken);
                this.Finish(this.IdleRunState(), false);
            }
            catch (OperationCanceledException)
            {
                this.Finish(ProjectRunState.Stopped, false);
                this._log(AppText.T("toolbox.project.runStopped"));
            }
        }

        /// <summary>
        /// Corregge i ritardi manuali di un episodio in una Lang e li salva nel Project
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <param name="audioDelayMs">Ritardo manuale dell'audio</param>
        /// <param name="subDelayMs">Ritardo manuale dei sottotitoli</param>
        /// <returns>True se i pezzi già scritti vanno riscritti</returns>
        public bool UpdateDelay(string elementId, string langId, int audioDelayMs, int subDelayMs)
        {
            FileProcessingRecord record = this.RecordOf(elementId, langId);
            ProjectElement element = this._project.Elements.Find(item => item.Id == elementId);
            if (record == null || element == null || !this._langs.TryGetValue(langId, out (Options Options, ProcessingPipeline Pipeline) run))
                return false;
            record.ManualAudioDelayMs = audioDelayMs;
            record.ManualSubDelayMs = subDelayMs;
            run.Pipeline.RecalculateDelays(record);
            run.Pipeline.BuildMergeCommand(record);
            bool redo;
            lock (this._lock)
            {
                ProjectRemuxWork work = WorkOf(element, langId);
                work.ManualAudioDelayMs = audioDelayMs;
                work.ManualSubDelayMs = subDelayMs;
                // Un lavoro a mano che non contiene più nulla si toglie
                if (work.ManualMap == null && work.ManualAudioDelayMs == 0 && work.ManualSubDelayMs == 0)
                    element.ManualWork.Remove(work);
                redo = element.StateOf(ProjectStepKind.Pieces, langId).Status is ProjectStepStatus.Done or ProjectStepStatus.Error;
            }
            this._changed();
            return redo;
        }

        /// <summary>
        /// Mette al posto della mappa dell'analisi quella corretta nell'editor e la salva nel Project con le durate lette dall'editor
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <param name="map">Mappa corretta</param>
        /// <param name="sourceDurationMs">Durata del Source</param>
        /// <param name="languageDurationMs">Durata della Lang</param>
        /// <param name="sourceTailToleranceMs">Durata dell'ultimo fotogramma del Source</param>
        /// <param name="redo">True se i pezzi già scritti vanno riscritti</param>
        /// <returns>Errore, vuoto se la mappa è applicata</returns>
        public string UpdateEditMap(string elementId, string langId, EditMap map, double sourceDurationMs, double languageDurationMs, double sourceTailToleranceMs, out bool redo)
        {
            redo = false;
            FileProcessingRecord record = this.RecordOf(elementId, langId);
            ProjectElement element = this._project.Elements.Find(item => item.Id == elementId);
            if (record == null || element == null || !this._langs.ContainsKey(langId))
                return AppText.T("web.editMap.recordChanged");
            string error = this.ApplyMap(record, langId, map, sourceDurationMs, languageDurationMs, sourceTailToleranceMs);
            if (error.Length > 0)
                return error;
            lock (this._lock)
            {
                ProjectRemuxWork work = WorkOf(element, langId);
                work.ManualMap = EditMapTimelineHelper.Clone(map);
                work.SourceDurationMs = sourceDurationMs;
                work.LanguageDurationMs = languageDurationMs;
                work.SourceTailToleranceMs = sourceTailToleranceMs;
                redo = element.StateOf(ProjectStepKind.Pieces, langId).Status is ProjectStepStatus.Done or ProjectStepStatus.Error;
                element.SetState(ProjectStepKind.Synchronization, langId, ProjectStepStatus.Analyzed, "");
                if (this._project.RunState != ProjectRunState.NotStarted)
                    this._project.RunState = this.IdleRunState();
            }
            this._log(AppText.F("web.editMap.appliedLog", record.EpisodeId, record.DeepAnalysisMap.Operations.Count));
            this._changed();
            return "";
        }

        /// <summary>
        /// Esclude un episodio dal giro: i suoi passi restano fermi e non contano per la fine; il loro stato si conserva per quando torna
        /// </summary>
        /// <param name="elementId">Episodio</param>
        public void Exclude(string elementId)
        {
            ProjectElement element;
            lock (this._lock)
            {
                element = this._project.Elements.Find(item => item.Id == elementId);
                if (element == null || IsExcluded(element))
                    return;
                element.StatesBeforeExclusion = element.States.ConvertAll(state => new ProjectStepState
                {
                    Step = state.Step,
                    InputId = state.InputId,
                    RowId = state.RowId,
                    Status = state.Status,
                    Reason = state.Reason,
                    Fingerprint = state.Fingerprint,
                    UpdatedAt = state.UpdatedAt
                });
                foreach (ProjectStepState state in element.States)
                {
                    state.Status = ProjectStepStatus.Excluded;
                    state.Reason = "";
                    state.UpdatedAt = DateTimeOffset.Now;
                }
                this._project.RunState = this.IdleRunState();
            }
            this._log(AppText.F("toolbox.project.excluded", this.ElementLabel(element)));
            this._changed();
        }

        /// <summary>
        /// Riporta nel giro un episodio escluso dal punto in cui era
        /// </summary>
        /// <param name="elementId">Episodio</param>
        public void Include(string elementId)
        {
            ProjectElement element;
            lock (this._lock)
            {
                element = this._project.Elements.Find(item => item.Id == elementId);
                if (element == null || !IsExcluded(element))
                    return;
                foreach (ProjectStepState state in element.States)
                {
                    ProjectStepState before = element.StatesBeforeExclusion.Find(item => item.Step == state.Step && item.InputId == state.InputId && item.RowId == state.RowId);
                    state.Status = before?.Status ?? ProjectStepStatus.Pending;
                    state.Reason = before?.Reason ?? "";
                    state.UpdatedAt = DateTimeOffset.Now;
                }
                element.StatesBeforeExclusion.Clear();
                this._project.RunState = this.IdleRunState();
            }
            this._log(AppText.F("toolbox.project.included", this.ElementLabel(element)));
            this._changed();
        }

        /// <summary>
        /// Lang preparate di un episodio: quelle con tracce tenute nei suoi file, e quelle di cui manca il file
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Lang nell'ordine del Project</returns>
        public List<ProjectLang> LangsOf(ProjectElement element)
        {
            List<ProjectLang> result = new List<ProjectLang>();
            foreach (ProjectLang lang in this._project.Langs.Where(item => this._project.Rows.Exists(row => row.Kind == ProjectRowKind.Group && row.Kept && row.InputId == item.Id)))
            {
                ProjectLangMatch match = element.MatchOf(lang.Id);
                if (match == null || match.LangPath.Length == 0 || this.SelectionOf(element, lang, match.LangPath).HasLangTracks)
                    result.Add(lang);
            }
            return result;
        }

        /// <summary>
        /// Indice stabile del record di un episodio in una Lang, finché il Project resta aperto
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <returns>Indice, -1 senza record</returns>
        public int IndexOf(string elementId, string langId)
        {
            lock (this._recordKeys)
            {
                return this._records.ContainsKey(RecordKey(elementId, langId)) ? this._recordKeys.IndexOf(RecordKey(elementId, langId)) : -1;
            }
        }

        /// <summary>
        /// Record di un indice
        /// </summary>
        /// <param name="index">Indice</param>
        /// <returns>Record, null senza</returns>
        public FileProcessingRecord RecordAt(int index)
        {
            lock (this._recordKeys)
            {
                return index >= 0 && index < this._recordKeys.Count ? this._records.GetValueOrDefault(this._recordKeys[index]) : null;
            }
        }

        /// <summary>
        /// Record di un episodio in una Lang
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <returns>Record, null se la Lang non è stata sincronizzata da quando il Project è aperto</returns>
        public FileProcessingRecord RecordOf(string elementId, string langId)
        {
            lock (this._recordKeys)
            {
                return this._records.GetValueOrDefault(RecordKey(elementId, langId));
            }
        }

        /// <summary>
        /// Episodio e Lang di un indice di record
        /// </summary>
        /// <param name="index">Indice</param>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <returns>True se l'indice esiste</returns>
        public bool KeyAt(int index, out string elementId, out string langId)
        {
            elementId = "";
            langId = "";
            lock (this._recordKeys)
            {
                if (index < 0 || index >= this._recordKeys.Count)
                    return false;
                string[] parts = this._recordKeys[index].Split('/');
                elementId = parts[0];
                langId = parts[1];
                return true;
            }
        }

        /// <summary>
        /// Opzioni con cui la Lang è stata sincronizzata l'ultima volta
        /// </summary>
        /// <param name="langId">Lang</param>
        /// <returns>Opzioni, null prima della prima sincronizzazione</returns>
        public Options OptionsOf(string langId)
        {
            return this._langs.TryGetValue(langId, out (Options Options, ProcessingPipeline Pipeline) run) ? run.Options : null;
        }

        /// <summary>
        /// Cartella dei pezzi di un input di un episodio
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="inputId">Source o Lang</param>
        /// <returns>Percorso completo</returns>
        private string WorkFolder(string elementId, string inputId)
        {
            return Path.Combine(WorkRoot(this._projectFolder), elementId, inputId);
        }

        /// <summary>
        /// Cartella con i pezzi di tutti gli episodi di un Project, che sparisce con il Project
        /// </summary>
        /// <param name="projectFolder">Cartella del Project</param>
        /// <returns>Percorso completo</returns>
        public static string WorkRoot(string projectFolder)
        {
            return Path.Combine(projectFolder, WORK_FOLDER);
        }

        /// <summary>
        /// Stato del giro a riposo dagli stati degli episodi: attende l'utente finché resta da sincronizzare o da scrivere e alla
        /// fermata dopo la sincronizzazione, poi finito, con episodi fermi se ne restano. Da chiamare sotto il lock
        /// </summary>
        /// <returns>Stato del giro</returns>
        private ProjectRunState IdleRunState()
        {
            if (this._project.RunState == ProjectRunState.NotStarted)
                return ProjectRunState.NotStarted;
            bool work = false;
            bool stuck = false;
            foreach (ProjectElement element in this._project.Elements.Where(item => item.Included && !IsExcluded(item)))
            {
                foreach (ProjectStepState state in element.States.Where(item => item.Step is ProjectStepKind.Synchronization or ProjectStepKind.Pieces))
                {
                    work |= state.Status is ProjectStepStatus.Pending or ProjectStepStatus.Running or ProjectStepStatus.Analyzed or ProjectStepStatus.Superseded;
                    stuck |= state.Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser;
                }
            }

            // Prima dei pezzi la fermata dopo la sincronizzazione attende sempre «Prosegui», anche con tutti gli episodi fermi
            return work || (stuck && this._project.RunPhase == ProjectRunPhase.Synchronization) ? ProjectRunState.WaitingForUser
                : stuck ? ProjectRunState.FinishedWithStuck : ProjectRunState.Finished;
        }

        /// <summary>
        /// Passo fermo di un episodio: una sincronizzazione o dei pezzi in errore o in attesa dell'utente
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Primo passo fermo, null se nessuno</returns>
        public static ProjectStepState StuckState(ProjectElement element)
        {
            return element.States.Find(state => state.Step is ProjectStepKind.Synchronization or ProjectStepKind.Pieces &&
                state.Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser);
        }

        /// <summary>
        /// True se l'episodio è escluso dal giro
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>True con tutti i passi esclusi</returns>
        public static bool IsExcluded(ProjectElement element)
        {
            return element.States.Count > 0 && element.States.TrueForAll(state => state.Status == ProjectStepStatus.Excluded);
        }

        /// <summary>
        /// Etichetta di un episodio per log e avvisi
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Codice dell'episodio, o nome del file Source</returns>
        public string ElementLabel(ProjectElement element)
        {
            string label = this._project.EpisodeLabel(element);
            return label.Length > 0 ? label : Path.GetFileName(element.SourcePath);
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Corpo di avvio, prosecuzione e ripresa: sincronizza gli episodi in attesa, rifà quelle perse dalla memoria, poi si ferma o
        /// scrive i pezzi
        /// </summary>
        /// <param name="approved">True se la fermata è già stata passata</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        private void Run(bool approved, CancellationToken cancellationToken)
        {
            try
            {
                if (!this.PrepareLangs())
                {
                    this.Finish(ProjectRunState.Stopped, false);
                    return;
                }

                bool synchronized = false;
                foreach (ProjectLang lang in this.PreparedLangs())
                {
                    List<ProjectElement> pending = this.ElementsIn(lang, ProjectStepStatus.Pending);
                    if (pending.Count == 0)
                        continue;
                    if (!approved)
                        this.SavePhase(ProjectRunPhase.Synchronization);
                    this.Synchronize(lang, pending, cancellationToken);
                    int failed;
                    lock (this._lock)
                    {
                        failed = pending.Count(element => element.StateOf(ProjectStepKind.Synchronization, lang.Id).Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser);
                    }
                    this._log(AppText.F("toolbox.project.synchronizationDone", this._project.LangLabel(lang), pending.Count - failed, failed));
                    synchronized = true;
                }

                // Fermata dopo la sincronizzazione: con AUTO remux si prosegue solo se nessuna sincronizzazione, in nessuna Lang, è ferma
                bool pieces;
                lock (this._lock)
                {
                    bool failed = this._project.Elements.Exists(element => element.Included && !IsExcluded(element) && element.States.Exists(state =>
                        state.Step == ProjectStepKind.Synchronization && state.Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser));
                    pieces = synchronized ? approved || (this._project.AutoRemux && !failed) : true;
                }
                if (!pieces)
                {
                    this.Finish(this.IdleRunState(), true);
                    return;
                }

                this.SavePhase(ProjectRunPhase.Pieces);
                foreach (ProjectLang lang in this.PreparedLangs())
                {
                    List<ProjectElement> ready = this.ElementsIn(lang, ProjectStepStatus.Analyzed);
                    foreach (ProjectElement element in ready)
                        this.WriteLangPieces(lang, element, cancellationToken);
                    if (ready.Count > 0)
                    {
                        int failed;
                        lock (this._lock)
                        {
                            failed = ready.Count(element => element.StateOf(ProjectStepKind.Pieces, lang.Id).Status != ProjectStepStatus.Done);
                        }
                        this._log(AppText.F("toolbox.project.piecesDone", this._project.LangLabel(lang), ready.Count - failed, failed));
                    }
                }
                foreach (ProjectElement element in this._project.Elements.Where(item => item.Included && !IsExcluded(item) && this.SourceTracksOf(item).Count > 0 &&
                    item.StateOf(ProjectStepKind.Pieces, Project.SOURCE_INPUT_ID).Status == ProjectStepStatus.Pending).ToList())
                    this.WriteSourcePieces(element, cancellationToken);

                this.Finish(this.IdleRunState(), true);
            }
            catch (OperationCanceledException)
            {
                this.Finish(ProjectRunState.Stopped, false);
                this._log(AppText.T("toolbox.project.runStopped"));
            }
        }

        /// <summary>
        /// Rifà pipeline e opzioni di ogni Lang preparata dalle impostazioni correnti: coppie Source↔Lang degli episodi inclusi, tracce
        /// tenute e loro conversione, impostazioni del pannello della Lang
        /// </summary>
        /// <returns>False se una Lang non si inizializza: il motivo è nel log e nell'avviso</returns>
        private bool PrepareLangs()
        {
            foreach (ProjectLang lang in this.PreparedLangs())
            {
                List<ProjectElement> elements;
                lock (this._lock)
                {
                    elements = this._project.Elements.Where(element => element.Included && element.MatchOf(lang.Id) is { LangPath.Length: > 0 } &&
                        this.SelectionOf(element, lang, element.MatchOf(lang.Id).LangPath).HasLangTracks).ToList();
                }
                if (elements.Count == 0)
                    continue;
                // Pannello della Lang, coppie dei suoi episodi e, per ogni coppia, tracce tenute con la loro conversione. Formato e
                // riduzione delle opzioni sono quelli di una riga convertita della Lang: servono alla validazione e agli strumenti, ogni
                // traccia usa la conversione della sua riga
                List<AudioConversion> conversions = this._project.Rows.Where(row => row.Kind == ProjectRowKind.Group && row.Kept && row.InputId == lang.Id &&
                    row.Conversion != null && this.Inventory.GroupOf(row)?.Group.Type == "audio").Select(row => row.Conversion).ToList();
                AudioConversion sample = conversions.Find(conversion => conversion.Downsample24To16) ?? conversions.FirstOrDefault();
                Options options = new Options
                {
                    Mode = Options.MODE_REMUX,
                    SourceFolder = this._project.SourcePath,
                    LanguageFolder = lang.Path,
                    Recursive = this._project.Recursive,
                    MatchPattern = this._project.MatchPattern,
                    FrameSync = lang.MuxKind == RemuxMuxKind.DelayCorrection,
                    DeepAnalysis = lang.MuxKind == RemuxMuxKind.DeepAnalysis,
                    DestinationFolder = this._project.DestinationFolder,
                    CopyLangChapters = this._project.ChaptersInputId == lang.Id,
                    AudioDelay = lang.AudioDelay,
                    SubtitleDelay = lang.SubtitleDelay,
                    SpeedCorrectionMode = lang.SpeedCorrectionMode,
                    ManualStretchFactor = lang.ManualStretchFactor,
                    AnalysisCropSourcePx = lang.AnalysisCropSourcePx,
                    AnalysisCropLanguagePx = lang.AnalysisCropLanguagePx,
                    AudioSourceFillThresholdMs = lang.AudioSourceFillThresholdMs,
                    AudioSourceFillLanguage = lang.AudioSourceFillLanguage,
                    AudioSourceFillStart = lang.AudioSourceFillStart,
                    AudioSourceFillEnd = lang.AudioSourceFillEnd,
                    AudioSourceFillInsertSilence = lang.AudioSourceFillInsertSilence,
                    AudioSourceFillGainDb = lang.AudioSourceFillGainDb,
                    SubtitleCanvasRewrite = lang.SubtitleCanvasRewrite,
                    AudioFormat = sample != null ? sample.Format : "",
                    AudioDownsample24To16 = sample != null && sample.Downsample24To16,
                    AudioPeakNormalize = sample != null && sample.PeakNormalize,
                    AudioPeakTargetDb = sample != null ? sample.PeakTargetDb : -1.0,
                    AudioFixedGain = sample != null && sample.FixedGain,
                    AudioFixedGainDb = sample != null ? sample.FixedGainDb : 0.0,
                    AudioProcessingScope = sample != null ? "lang" : "disabled",
                    SkipPairsWithoutSelectedLangTracks = true,
                    ExplicitPairs = new List<RemuxExplicitPair>(),
                    ExplicitTrackSelection = new RemuxTrackSelection()
                };
                foreach (ProjectElement element in elements)
                {
                    string langPath = element.MatchOf(lang.Id).LangPath;
                    options.ExplicitPairs.Add(new RemuxExplicitPair { SourceFilePath = element.SourcePath, LangFilePath = langPath, EpisodeId = element.EpisodeId });
                    options.ExplicitTrackSelection.Pairs.Add(this.SelectionOf(element, lang, langPath));
                }
                ProcessingPipeline pipeline = new ProcessingPipeline();
                pipeline.OnLogMessage += (section, level, text) =>
                {
                    if (level == LogLevel.Error)
                        this._log(text);
                };
                PipelineInitializationResult init = pipeline.InitializeDetailed(options);
                if (!init.Success)
                {
                    string reason = string.Join(" · ", init.Errors.Select(issue => issue.Message));
                    this._log(AppText.F("toolbox.project.langNotReady", this._project.LangLabel(lang), reason));
                    this.Notice?.Invoke(AppText.T("web.toolbox.project.run.Stopped"), AppText.F("toolbox.project.langNotReady", this._project.LangLabel(lang), reason));
                    return false;
                }
                this._langs[lang.Id] = (options, pipeline);
            }
            return true;
        }

        /// <summary>
        /// Tracce di una coppia: della Lang quelle delle righe tenute presenti nei file dell'episodio, con la conversione della riga; del
        /// Source tutto l'audio, fra cui il riempimento sceglie la sua traccia
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lang">Lang</param>
        /// <param name="langPath">File Lang dell'episodio</param>
        /// <returns>Selezione della coppia</returns>
        private RemuxPairTrackSelection SelectionOf(ProjectElement element, ProjectLang lang, string langPath)
        {
            RemuxPairTrackSelection selection = new RemuxPairTrackSelection
            {
                SourceFilePath = element.SourcePath,
                LangFilePath = langPath,
                LangAudioConversions = new Dictionary<int, AudioConversion>()
            };
            if (this.Inventory == null)
                return selection;
            foreach (ProjectResultRow row in this._project.Rows.Where(item => item.Kind == ProjectRowKind.Group && item.Kept && item.InputId == lang.Id))
            {
                ProjectTrackGroup group = this.Inventory.GroupOf(row);
                if (group == null)
                    continue;
                foreach (RemuxTrackMember member in group.Group.Members.Where(item => item.PairKey == element.Id))
                {
                    if (group.Group.Type == "audio")
                    {
                        selection.LangAudioIds.Add(member.Track.Id);
                        if (row.Conversion != null)
                            selection.LangAudioConversions[member.Track.Id] = row.Conversion;
                    }
                    else if (group.Group.Type == "subtitles")
                        selection.LangSubIds.Add(member.Track.Id);
                }
            }
            foreach (ProjectTrackGroup group in this.Inventory.Groups.Where(item => item.InputId == Project.SOURCE_INPUT_ID && item.Group.Type == "audio"))
            {
                foreach (RemuxTrackMember member in group.Group.Members.Where(item => item.PairKey == element.Id))
                    selection.SourceAudioIds.Add(member.Track.Id);
            }
            return selection;
        }

        /// <summary>
        /// Righe «converti» del Source con le tracce dell'episodio
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Riga e traccia, nell'ordine della tabella</returns>
        private List<(ProjectResultRow Row, TrackInfo Track)> SourceTracksOf(ProjectElement element)
        {
            List<(ProjectResultRow, TrackInfo)> result = new List<(ProjectResultRow, TrackInfo)>();
            if (this.Inventory == null)
                return result;
            foreach (ProjectResultRow row in this._project.Rows.Where(item => item.Kind == ProjectRowKind.Group && item.Kept && item.InputId == Project.SOURCE_INPUT_ID &&
                item.Conversion != null))
            {
                ProjectTrackGroup group = this.Inventory.GroupOf(row);
                if (group == null || group.Group.Type != "audio")
                    continue;
                result.AddRange(group.Group.Members.Where(member => member.PairKey == element.Id).Select(member => (row, member.Track)));
            }
            return result;
        }

        /// <summary>
        /// Lang con almeno una riga tenuta nella tabella
        /// </summary>
        /// <returns>Lang nell'ordine del Project</returns>
        private List<ProjectLang> PreparedLangs()
        {
            lock (this._lock)
            {
                return this._project.Langs.Where(lang => this._project.Rows.Exists(row => row.Kind == ProjectRowKind.Group && row.Kept && row.InputId == lang.Id)).ToList();
            }
        }

        /// <summary>
        /// Sincronizza gli episodi dati con una Lang: un record nuovo per ciascuno, analisi, lavoro a mano salvato rimesso sopra
        /// </summary>
        /// <param name="lang">Lang</param>
        /// <param name="elements">Episodi</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        private void Synchronize(ProjectLang lang, List<ProjectElement> elements, CancellationToken cancellationToken)
        {
            if (!this._langs.TryGetValue(lang.Id, out (Options Options, ProcessingPipeline Pipeline) run))
                return;
            List<FileProcessingRecord> scanned = run.Pipeline.ScanFiles(true);
            foreach (ProjectElement element in elements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string langPath = element.MatchOf(lang.Id)?.LangPath ?? "";
                FileProcessingRecord record = scanned.Find(item => item.SourceFilePath == element.SourcePath && item.LangFilePath == langPath);
                if (record == null)
                    continue;
                lock (this._recordKeys)
                {
                    string key = RecordKey(element.Id, lang.Id);
                    if (!this._recordKeys.Contains(key))
                        this._recordKeys.Add(key);
                    this._records[key] = record;
                }
                lock (this._lock)
                {
                    element.SetState(ProjectStepKind.Synchronization, lang.Id, ProjectStepStatus.Running, "");
                }
                this._changed();
                try
                {
                    run.Pipeline.AnalyzeFile(record, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    lock (this._lock)
                    {
                        element.SetState(ProjectStepKind.Synchronization, lang.Id, ProjectStepStatus.Pending, "");
                    }
                    this._changed();
                    throw;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    record.Fail(LogSection.General, ex.Message);
                }

                ProjectRemuxWork work;
                lock (this._lock)
                {
                    work = element.ManualWork.Find(item => item.LangId == lang.Id);
                }
                if (work != null && record.Status is FileStatus.Analyzed or FileStatus.Error)
                {
                    if (work.ManualAudioDelayMs != 0 || work.ManualSubDelayMs != 0)
                    {
                        record.ManualAudioDelayMs = work.ManualAudioDelayMs;
                        record.ManualSubDelayMs = work.ManualSubDelayMs;
                        run.Pipeline.RecalculateDelays(record);
                        run.Pipeline.BuildMergeCommand(record);
                    }
                    string error = work.ManualMap == null ? "" :
                        this.ApplyMap(record, lang.Id, work.ManualMap, work.SourceDurationMs, work.LanguageDurationMs, work.SourceTailToleranceMs);
                    if (error.Length > 0)
                        this._log(AppText.F("toolbox.project.mapNotRestored", this.ElementLabel(element), error));
                }

                (ProjectStepStatus status, string reason) = record.Status switch
                {
                    FileStatus.Analyzed => (ProjectStepStatus.Analyzed, ""),
                    FileStatus.Skipped => (ProjectStepStatus.Error, record.SkipReason ?? ""),
                    // Un'analisi rifiutata con la mappa candidata, o un frame-sync riuscito sotto soglia, attende l'utente nell'editor
                    FileStatus.Error when (run.Options.FrameSync && !run.Options.DeepAnalysis ? record.FrameSyncResult != null && record.FrameSyncResult.Success : record.DeepAnalysisMap != null)
                        => (ProjectStepStatus.WaitingForUser, record.ErrorMessage ?? ""),
                    _ => (ProjectStepStatus.Error, record.ErrorMessage ?? "")
                };
                lock (this._lock)
                {
                    element.SetState(ProjectStepKind.Synchronization, lang.Id, status, reason);
                }
                this._changed();
            }
        }

        /// <summary>
        /// Mette una mappa corretta al posto di quella dell'analisi e riporta il record pronto per i pezzi
        /// </summary>
        /// <param name="record">Record</param>
        /// <param name="langId">Lang</param>
        /// <param name="map">Mappa corretta</param>
        /// <param name="sourceDurationMs">Durata del Source</param>
        /// <param name="languageDurationMs">Durata della Lang</param>
        /// <param name="sourceTailToleranceMs">Durata dell'ultimo fotogramma del Source</param>
        /// <returns>Errore, vuoto se applicata</returns>
        private string ApplyMap(FileProcessingRecord record, string langId, EditMap map, double sourceDurationMs, double languageDurationMs, double sourceTailToleranceMs)
        {
            ProcessingPipeline pipeline = this._langs[langId].Pipeline;
            string error = new PipelineManualEditMapApplier().Apply(record, map, sourceDurationMs, languageDurationMs, sourceTailToleranceMs);
            if (error.Length > 0)
                return error;
            record.ReopenForRemux();
            pipeline.RecalculateDelays(record);
            pipeline.BuildMergeCommand(record);
            return record.Status == FileStatus.Analyzed ? "" : !string.IsNullOrEmpty(record.ErrorMessage) ? record.ErrorMessage : AppText.T("web.editMap.rebuildFailed");
        }

        /// <summary>
        /// Scrive i pezzi di una Lang di un episodio sincronizzato: audio e sottotitoli allineati, capitoli se la riga Capitoli punta alla
        /// Lang. Una sincronizzazione persa dalla memoria si rifà prima, con il lavoro a mano salvato; uno stop o un errore non lasciano
        /// pezzi
        /// </summary>
        /// <param name="lang">Lang</param>
        /// <param name="element">Episodio</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        private void WriteLangPieces(ProjectLang lang, ProjectElement element, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!this._langs.TryGetValue(lang.Id, out (Options Options, ProcessingPipeline Pipeline) run))
                return;
            FileProcessingRecord record = this.RecordOf(element.Id, lang.Id);
            if (record == null || record.Status is not (FileStatus.Analyzed or FileStatus.Done or FileStatus.MuxError))
            {
                this.Synchronize(lang, new List<ProjectElement> { element }, cancellationToken);
                record = this.RecordOf(element.Id, lang.Id);
                if (record == null || record.Status != FileStatus.Analyzed)
                    return;
            }

            string folder = this.WorkFolder(element.Id, lang.Id);
            record.ReopenForRemux();
            lock (this._lock)
            {
                element.Pieces.RemoveAll(piece => piece.InputId == lang.Id && piece.Kind is ProjectPieceKind.LangMedia or ProjectPieceKind.Chapters);
                element.SetState(ProjectStepKind.Pieces, lang.Id, ProjectStepStatus.Running, "");
            }
            this._changed();
            ResetFolder(folder);
            string mediaFile = Path.Combine(folder, LANG_MEDIA_FILE);
            string chaptersFile = Path.Combine(folder, CHAPTERS_FILE);
            bool written = run.Pipeline.WriteLangPieces(record, mediaFile, chaptersFile, cancellationToken);
            if (!written)
                ResetFolder(folder);
            lock (this._lock)
            {
                if (cancellationToken.IsCancellationRequested)
                    element.SetState(ProjectStepKind.Pieces, lang.Id, ProjectStepStatus.Pending, "");
                else if (!written)
                    element.SetState(ProjectStepKind.Pieces, lang.Id, ProjectStepStatus.Error, record.ErrorMessage ?? "");
                else
                {
                    AddPiece(element, ProjectPieceKind.LangMedia, lang.Id, "", mediaFile);
                    AddPiece(element, ProjectPieceKind.Chapters, lang.Id, "", chaptersFile);
                    element.SetState(ProjectStepKind.Synchronization, lang.Id, ProjectStepStatus.Done, "");
                    element.SetState(ProjectStepKind.Pieces, lang.Id, ProjectStepStatus.Done, "");
                }
            }
            this._changed();
            cancellationToken.ThrowIfCancellationRequested();
        }

        /// <summary>
        /// Scrive l'audio del Source convertito delle righe «converti»: un file per traccia dell'episodio, nel formato della sua riga.
        /// Una traccia già nel formato chiesto, senza nulla da cambiare, resta nel Source senza pezzo
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        private void WriteSourcePieces(ProjectElement element, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<(ProjectResultRow Row, TrackInfo Track)> tracks = this.SourceTracksOf(element);
            string folder = this.WorkFolder(element.Id, Project.SOURCE_INPUT_ID);
            lock (this._lock)
            {
                element.Pieces.RemoveAll(piece => piece.InputId == Project.SOURCE_INPUT_ID && piece.Kind == ProjectPieceKind.SourceAudio);
                element.SetState(ProjectStepKind.Pieces, Project.SOURCE_INPUT_ID, ProjectStepStatus.Running, "");
            }
            this._changed();
            ResetFolder(folder);

            FileProcessingRecord record = new FileProcessingRecord
            {
                SourceFilePath = element.SourcePath,
                SourceFileName = Path.GetFileName(element.SourcePath),
                EpisodeId = element.EpisodeId
            };
            Options options = new Options();
            List<(string RowId, string Path)> written = new List<(string, string)>();
            string error = "";
            PipelineRecordMedia media = null;
            try
            {
                media = PipelineRecordMedia.Open(record, options, false, out error);
                if (error.Length == 0)
                {
                    MkvToolsService mkvService = new MkvToolsService(options.MkvMergePath);
                    MkvFileInfo sourceInfo = mkvService.GetFileInfo(media.SourcePath);
                    string ffmpegPath = new ToolPathResolverService(AppSettingsService.Instance.ConfigFolder).ResolveFfmpegPath(true, true,
                        tracks.Exists(item => item.Row.Conversion.Downsample24To16));
                    if (sourceInfo == null)
                        error = AppText.T("remux.pipeline.sourceTracksReadFailed");
                    else if (string.IsNullOrEmpty(ffmpegPath))
                        error = AppText.T("toolbox.project.ffmpegUnavailable");
                    else
                    {
                        AudioProcessingRequest request = new AudioProcessingRequest
                        {
                            Record = record,
                            Options = options,
                            SourceFilePath = media.SourcePath,
                            SourceInfo = sourceInfo
                        };
                        foreach ((ProjectResultRow row, TrackInfo track) in tracks)
                        {
                            TrackInfo sourceTrack = sourceInfo.Tracks.Find(item => item.Id == track.Id);
                            if (sourceTrack == null)
                                continue;
                            request.SourceTracksToProcess.Add(sourceTrack);
                            request.GenericSourceTrackIds.Add(sourceTrack.Id);
                            request.SourceConversions[sourceTrack.Id] = row.Conversion;
                        }
                        AudioProcessingResult result = new AudioProcessingService(ffmpegPath, folder, mkvService).Process(request);
                        if (!result.Success)
                            error = result.ErrorMessage ?? "";
                        else
                        {
                            foreach ((ProjectResultRow row, TrackInfo track) in tracks)
                            {
                                if (!result.SourceOutputFiles.TryGetValue(track.Id, out string file) || string.IsNullOrEmpty(file))
                                    continue;
                                string target = Path.Combine(folder, row.Id + "-t" + track.Id + Path.GetExtension(file));
                                File.Move(file, target, true);
                                written.Add((row.Id, target));
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                error = ex.Message;
            }
            finally
            {
                media?.Dispose();
            }

            bool stopped = cancellationToken.IsCancellationRequested;
            if (stopped || error.Length > 0)
                ResetFolder(folder);
            lock (this._lock)
            {
                if (stopped)
                    element.SetState(ProjectStepKind.Pieces, Project.SOURCE_INPUT_ID, ProjectStepStatus.Pending, "");
                else if (error.Length > 0)
                    element.SetState(ProjectStepKind.Pieces, Project.SOURCE_INPUT_ID, ProjectStepStatus.Error, error);
                else
                {
                    foreach ((string rowId, string path) in written)
                        AddPiece(element, ProjectPieceKind.SourceAudio, Project.SOURCE_INPUT_ID, rowId, path);
                    element.SetState(ProjectStepKind.Pieces, Project.SOURCE_INPUT_ID, ProjectStepStatus.Done, "");
                }
            }
            this._changed();
            cancellationToken.ThrowIfCancellationRequested();
        }

        /// <summary>
        /// Fine di un'operazione: salva lo stato del giro e, alla fermata o alla fine, avvisa con gli episodi fermi
        /// </summary>
        /// <param name="state">Stato del giro</param>
        /// <param name="notify">True per avvisare</param>
        private void Finish(ProjectRunState state, bool notify)
        {
            string title = "";
            string detail = "";
            lock (this._lock)
            {
                this._project.RunState = state;
                List<ProjectElement> stuck = this._project.Elements.Where(element => element.Included && !IsExcluded(element) && StuckState(element) != null).ToList();
                if (state == ProjectRunState.WaitingForUser)
                {
                    // Gli episodi fermi raggruppati in un avviso solo, con il motivo di ciascuno
                    List<string> parts = stuck.Select(element =>
                    {
                        ProjectStepState stuckState = StuckState(element);
                        return AppText.F(stuckState.Status == ProjectStepStatus.WaitingForUser && stuckState.Step == ProjectStepKind.Synchronization &&
                            element.MatchOf(stuckState.InputId) is { LangPath.Length: > 0 } ? "toolbox.project.waitingEditMap" : "toolbox.project.waitingReason",
                            this.ElementLabel(element), stuckState.Reason);
                    }).ToList();
                    title = AppText.T("web.toolbox.project.run.WaitingForUser");
                    detail = parts.Count > 0 ? string.Join(" · ", parts) : AppText.Count("toolbox.project.waitingAnalyzed",
                        this._project.Elements.Count(element => element.States.Exists(item => item.Step == ProjectStepKind.Synchronization && item.Status == ProjectStepStatus.Analyzed)));
                }
                else if (state == ProjectRunState.FinishedWithStuck)
                {
                    title = AppText.T("toolbox.project.finishedStuckTitle");
                    detail = string.Join(", ", stuck.Select(this.ElementLabel));
                }
                else if (state == ProjectRunState.Finished)
                {
                    title = AppText.T("toolbox.project.finishedTitle");
                    detail = AppText.F("toolbox.project.finished", this._project.Elements.Count(element => element.Included && !IsExcluded(element)),
                        this._project.Elements.Count(element => element.Included && IsExcluded(element)));
                }
            }
            this._changed();
            if (!notify || title.Length == 0)
                return;
            this._log(title + (detail.Length > 0 ? ": " + detail : ""));
            this.Notice?.Invoke(title, detail);
        }

        /// <summary>
        /// Salva la fase del giro
        /// </summary>
        /// <param name="phase">Fase</param>
        private void SavePhase(ProjectRunPhase phase)
        {
            lock (this._lock)
            {
                this._project.RunPhase = phase;
            }
            this._changed();
        }

        /// <summary>
        /// Episodi inclusi e non esclusi con il file di una Lang, in uno stato della sincronizzazione
        /// </summary>
        /// <param name="lang">Lang</param>
        /// <param name="status">Stato</param>
        /// <returns>Episodi nell'ordine dell'elenco</returns>
        private List<ProjectElement> ElementsIn(ProjectLang lang, ProjectStepStatus status)
        {
            lock (this._lock)
            {
                return this._project.Elements.Where(element => element.Included && !IsExcluded(element) && element.MatchOf(lang.Id) is { LangPath.Length: > 0 } &&
                    element.States.Exists(state => state.Step == ProjectStepKind.Synchronization && state.InputId == lang.Id && state.Status == status)).ToList();
            }
        }

        /// <summary>
        /// Lavoro a mano di una Lang dell'episodio, creato se manca; da chiamare sotto il lock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <returns>Lavoro a mano</returns>
        private static ProjectRemuxWork WorkOf(ProjectElement element, string langId)
        {
            ProjectRemuxWork work = element.ManualWork.Find(item => item.LangId == langId);
            if (work == null)
            {
                work = new ProjectRemuxWork { LangId = langId };
                element.ManualWork.Add(work);
            }
            return work;
        }

        /// <summary>
        /// Registra un pezzo scritto, con dimensione e data per riconoscerlo alla riapertura; un file non scritto non è un pezzo. Da
        /// chiamare sotto il lock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="kind">Tipo di pezzo</param>
        /// <param name="inputId">Input</param>
        /// <param name="rowId">Riga, vuota per i pezzi di una Lang intera</param>
        /// <param name="path">File</param>
        private static void AddPiece(ProjectElement element, ProjectPieceKind kind, string inputId, string rowId, string path)
        {
            FileInfo file = new FileInfo(path);
            if (!file.Exists)
                return;
            element.Pieces.Add(new ProjectPiece
            {
                Kind = kind,
                InputId = inputId,
                RowId = rowId,
                Path = path,
                Size = file.Length,
                ModifiedAt = new DateTimeOffset(file.LastWriteTimeUtc),
                State = ProjectPieceState.Valid
            });
        }

        /// <summary>
        /// Svuota la cartella dei pezzi di un input, creandola se manca
        /// </summary>
        /// <param name="folder">Cartella</param>
        private static void ResetFolder(string folder)
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
        }

        /// <summary>
        /// Chiave di un record
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <returns>Chiave</returns>
        private static string RecordKey(string elementId, string langId)
        {
            return elementId + "/" + langId;
        }

        #endregion
    }
}
