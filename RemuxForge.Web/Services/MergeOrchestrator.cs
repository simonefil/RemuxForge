using RemuxForge.Core.Audio;
using RemuxForge.Core.Tools;
using RemuxForge.Core.Configuration;
using RemuxForge.Core.Analysis.Edit.Extraction;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using RemuxForge.Core.Media;
using RemuxForge.Core.Pipeline;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RemuxForge.Web.Services
{
    /// <summary>
    /// Orchestratore singleton che gestisce il ProcessingPipeline per la WebUI
    /// </summary>
    public class MergeOrchestrator : MediaOrchestratorBase, IMediaSourceResolver
    {
        #region Variabili di classe

        /// <summary>
        /// Pipeline di elaborazione
        /// </summary>
        private ProcessingPipeline _pipeline;

        /// <summary>
        /// Lista dei record file correnti
        /// </summary>
        private List<FileProcessingRecord> _records;

        /// <summary>
        /// Numero di file sorgente trovati dall'ultimo scan, comprese le righe scartate perche' senza file lingua
        /// </summary>
        private int _scannedFileCount;

        /// <summary>
        /// Serializza i salvataggi di edit map fra loro, senza occupare il flag busy dell'orchestrator
        /// </summary>
        private object _editMapLock;

        /// <summary>
        /// Opzioni correnti
        /// </summary>
        private Options _options;

        /// <summary>Una sola preparazione audio in background lascia capacità agli editor aperti</summary>
        private readonly SemaphoreSlim _audioWarmup = new SemaphoreSlim(1, 1);

        /// <summary>Cache delle visualizzazioni associata alla scansione corrente</summary>
        private readonly AudioEnvelopeExtractor _audioExtractor;
        private readonly VideoFrameAccessService _frameAccess;

        /// <summary>Annulla anche le preparazioni accodate quando parte un nuovo scan</summary>
        private CancellationTokenSource _audioCacheCancellation = new CancellationTokenSource();

        private volatile bool _configurationPreparing;
        private string _appliedSnapshotSignature;

        /// <summary>Matroska letti dagli editor EditMap aperti, per sessione: creati all'apertura e cancellati alla chiusura (D18)</summary>
        private readonly Dictionary<Guid, EditorMediaSession> _editorSessions = new Dictionary<Guid, EditorMediaSession>();

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="audioExtractor">Cache RAM condivisa con gli endpoint audio</param>
        /// <param name="frameAccess">Indici video condivisi con gli editor</param>
        public MergeOrchestrator(AudioEnvelopeExtractor audioExtractor, VideoFrameAccessService frameAccess) : base("web.merge.ready", false)
        {
            this._audioExtractor = audioExtractor;
            this._frameAccess = frameAccess;
            this._pipeline = new ProcessingPipeline();
            this._records = new List<FileProcessingRecord>();
            this._scannedFileCount = 0;
            this._editMapLock = new object();
            this._options = new Options();

            this.ConnectPipeline();

            // Abilita file log se configurato via env var
            string logFilePath = Environment.GetEnvironmentVariable("REMUXFORGE_LOG_FILE");
            if (!string.IsNullOrEmpty(logFilePath))
            {
                ConsoleHelper.EnableFileLog(logFilePath);
            }

            ConsoleHelper.SetProgressCallback((section, percent, status) =>
            {
                this.UpdateProgressFromPipelineStep(section, percent, status);
            });
        }

        #endregion

        #region Eventi

        /// <summary>
        /// Fine di un'analisi o di un merge partiti, emessa a card già libera
        /// </summary>
        public event Action<RemuxOperationOutcome> OperationCompleted;

        /// <summary>
        /// Mappa corretta a mano applicata a un episodio, con le durate lette dall'editor che servono per riapplicarla: record
        /// aggiornato, durata del Source, durata del Lang, durata dell'ultimo fotogramma del Source
        /// </summary>
        public event Action<FileProcessingRecord, double, double, double> EditMapApplied;

        #endregion

        #region Metodi pubblici

        private static RemuxApplyResult Failure(string message, string field = "", string section = "Configuration") =>
            new RemuxApplyResult(false, new[] { new PipelineInitializationIssue("webApply", message, field, section) }, Array.Empty<PipelineInitializationIssue>());

        /// <summary>Conferma wizard: validazione snapshot prima del commit, scansione soltanto per lista nuova/invalidata.</summary>
        public async Task<RemuxApplyResult> ApplyConfigurationAsync(RemuxConfigurationDraft draft)
        {
            Options options;
            RemuxPreviewSnapshot snapshot;
            try
            {
                if (draft == null) return Failure(AppText.T("validation.invalidConfig"));
                List<PipelineInitializationIssue> errors = draft.Validate();
                if (errors.Count > 0) return new RemuxApplyResult(false, errors, Array.Empty<PipelineInitializationIssue>());
                options = ClonePreparationValue(draft.BuildOptions());
                snapshot = ClonePreparationValue(draft.Snapshot);
                if (snapshot == null || !snapshot.InventoryComplete) return Failure(AppText.T("web.remux.refreshRequired"), "SourceFolder", "Files");
                if (options.ExplicitTrackSelection != null)
                {
                    var validation = RemuxConfigurationPreviewService.ValidateSelection(snapshot, options.ExplicitTrackSelection);
                    if (!validation.IsValid) return new RemuxApplyResult(false, validation.Errors.Select(message =>
                        new PipelineInitializationIssue("selection", message, "ExplicitTrackSelection", "Tracks")).ToList(), Array.Empty<PipelineInitializationIssue>());
                }
            }
            catch (Exception ex) { return Failure(ex.Message); }

            bool previousStop;
            CancellationToken cancellation;
            lock (this.StateLock)
            {
                if (this.BusyState) return Failure(AppText.T("web.merge.busyRetry"));
                previousStop = this.StopRequested;
                this.BusyState = true;
                this._configurationPreparing = true;
                this.OperationCancellationState = new CancellationTokenSource();
                cancellation = this.OperationCancellationState.Token;
            }
            try { return await Task.Run(() => this.PrepareAndCommitConfiguration(options, snapshot, cancellation)); }
            finally
            {
                CancellationTokenSource operation;
                lock (this.StateLock)
                {
                    this.BusyState = false;
                    this.StopRequested = previousStop;
                    this._configurationPreparing = false;
                    operation = this.OperationCancellationState;
                    this.OperationCancellationState = null;
                }
                operation?.Dispose();
                // Una callback UI non deve trasformare un esito già determinato in un fallimento di Apply.
                try { this.NotifyProgressChanged(); } catch { }
            }
        }

        private static T ClonePreparationValue<T>(T value)
        {
            if (value == null) return default;
            JsonSerializerOptions json = new JsonSerializerOptions { IgnoreReadOnlyProperties = true };
            return JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value, json), json);
        }

        private static string SnapshotSignature(RemuxPreviewSnapshot snapshot)
        {
            return string.Concat(snapshot.Groups.SelectMany(group => group.Members.Select(member =>
                member.PairKey + ":" + member.Track.Id + ":" + group.Key)).OrderBy(value => value, StringComparer.Ordinal)
                .Select(value => value.Length + ":" + value));
        }

        private RemuxApplyResult PrepareAndCommitConfiguration(Options options, RemuxPreviewSnapshot snapshot, CancellationToken cancellation)
        {
            // UpdateEditMap può essere consentito durante busy: questo lock impedisce un commit concorrente di EditMap.
            lock (this._editMapLock)
            {
                List<PipelineInitializationLog> localLog = new List<PipelineInitializationLog>();
                ProcessingPipeline candidate = null;
                PipelineInitializationResult initialization = null;
                List<FileProcessingRecord> prepared;
                Options previous;
                int scannedCount;
                bool scan;
                bool analysisChanged;
                bool renderChanged;
                int resetCount = 0;
                int refreshedCount = 0;
                string errorField = "";
                string errorSection = "Configuration";
                string signature;
                try
                {
                    signature = SnapshotSignature(snapshot);
                    candidate = new ProcessingPipeline();
                    using (candidate.BeginIsolatedPreparation((section, level, message) =>
                        { lock (localLog) localLog.Add(new PipelineInitializationLog(section, level, message)); }, cancellation))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        initialization = candidate.InitializeDetailed(options);
                        if (!initialization.Success) return new RemuxApplyResult(false, initialization.Errors, initialization.Warnings);
                        options = initialization.AppliedOptions;
                        errorField = "SourceFolder";
                        errorSection = "Files";
                        lock (this.StateLock)
                        {
                            previous = this._options;
                            HashSet<string> currentPairs = new HashSet<string>(this._records.Select(record =>
                                RemuxPairTrackSelection.CreatePairKey(record.SourceFilePath, record.LangFilePath)), StringComparer.Ordinal);
                            bool inventoryChanged = snapshot.Pairs.Count != this._scannedFileCount ||
                                !currentPairs.SetEquals(snapshot.Pairs.Where(pair => pair.IsMatched).Select(pair => pair.PairKey)) ||
                                (this._appliedSnapshotSignature != null && this._appliedSnapshotSignature != signature);
                            scan = this._records.Count == 0 || inventoryChanged || this.ScanInputsChanged(previous, options);
                            analysisChanged = scan || this.AnalysisOptionsChanged(previous, options);
                            renderChanged = !analysisChanged && this.RenderOptionsChanged(previous, options);
                            scannedCount = this._scannedFileCount;
                            // Pattern locale: liste/piano/EditMap detached; diagnostiche non modificate dalla preparazione.
                            prepared = scan ? new List<FileProcessingRecord>() : this._records.Select(this.CloneRecord).ToList();
                        }
                        if (scan)
                        {
                            PipelineFileScanner scanner = new PipelineFileScanner((section, level, text) =>
                                { lock (localLog) localLog.Add(new PipelineInitializationLog(section, level, text)); });
                            List<FileProcessingRecord> scanned = scanner.Scan(options, true, cancellation);
                            if (scanned.Count != snapshot.Pairs.Count) throw new InvalidOperationException(AppText.T("remuxConfiguration.matchingChanged"));
                            scannedCount = scanned.Count;
                            prepared = scanned.Where(record => !string.IsNullOrEmpty(record.LangFilePath)).ToList();
                            prepared.Sort((a, b) => string.Compare(a.EpisodeId, b.EpisodeId, StringComparison.OrdinalIgnoreCase));
                        }
                        else if (analysisChanged)
                        {
                            foreach (FileProcessingRecord record in prepared)
                            {
                                if (record.Status == FileStatus.Skipped ||
                                    (record.Status == FileStatus.Done && !TrackSelectionChanged(record, options))) continue;
                                record.ResetDerivedState();
                                record.Status = FileStatus.Pending;
                                resetCount++;
                            }
                        }
                        else
                        {
                            // Senza cambi globali si azzerano soltanto le coppie con input di analisi propri cambiati
                            foreach (FileProcessingRecord record in prepared)
                            {
                                if (!PairAnalysisInputsChanged(record, previous, options)) continue;
                                record.ResetDerivedState();
                                record.Status = FileStatus.Pending;
                                resetCount++;
                            }
                        }
                        candidate.ApplyTrackSelections(prepared);
                        candidate.ValidatePreparedSnapshot(snapshot, prepared);
                        if (renderChanged)
                        {
                            errorField = "AudioFormat";
                            errorSection = "Processing";
                            foreach (FileProcessingRecord record in prepared)
                            {
                                // Un errore di mux torna analizzato: il nuovo comando nasce dalla configurazione cambiata
                                if (record.Status != FileStatus.Analyzed && record.Status != FileStatus.MuxError) continue;
                                record.ReopenForRemux();
                                candidate.RecalculateDelays(record);
                                candidate.BuildMergeCommand(record);
                                if (!string.IsNullOrEmpty(record.ErrorMessage)) throw new InvalidOperationException(record.ErrorMessage);
                                refreshedCount++;
                            }
                        }
                        cancellation.ThrowIfCancellationRequested();
                    }
                }
                catch (Exception ex)
                {
                    return new RemuxApplyResult(false, new[] { new PipelineInitializationIssue("prepare", ex.Message,
                        errorField, errorSection) }, initialization?.Warnings ?? Array.Empty<PipelineInitializationIssue>());
                }

                // Nessun probe/render/scan fallibile dopo questo confine. Il candidato torna al modo runtime normale.
                PipelineInitializationLog[] publicationLog;
                lock (localLog) publicationLog = initialization.Log.Concat(localLog).ToArray();
                lock (this.StateLock)
                {
                    if (cancellation.IsCancellationRequested)
                        return Failure(AppText.T("remuxConfiguration.preparationCancelled"));
                    this._pipeline = candidate;
                    this._options = options;
                    this._records = prepared;
                    this._scannedFileCount = scannedCount;
                    this._appliedSnapshotSignature = signature;
                    this.ConnectPipeline();
                    if (scan) this.SelectedIndexState = -1;
                }
                List<PipelineInitializationIssue> warnings = initialization.Warnings.ToList();
                void Publish(Action action)
                {
                    try { action(); }
                    catch (Exception ex) { warnings.Add(new PipelineInitializationIssue("postCommit", ex.Message, "", "Configuration")); }
                }
                if (analysisChanged || resetCount > 0)
                {
                    Publish(() => this._audioCacheCancellation.Cancel());
                    Publish(() => this._audioCacheCancellation.Dispose());
                    this._audioCacheCancellation = new CancellationTokenSource();
                    Publish(() => this._audioExtractor.ClearTimelineCache());
                }
                if (scan)
                {
                    Publish(() => this._pipeline.ResetScanArtifactsAfterCommit());
                    this.ResetCommittedScanPresentation();
                }
                foreach (PipelineInitializationLog line in publicationLog)
                    Publish(() => this.AppendLog(ConsoleHelper.FormatSectionPrefix(line.Section) + line.Message));
                Publish(() => this.AppendLog(scan ? AppText.T("web.merge.configAppliedScanInvalidated") : resetCount > 0 ?
                    AppText.Count("web.merge.configAppliedAnalysisReset", resetCount) : renderChanged && refreshedCount > 0 ?
                    AppText.Count("web.merge.configAppliedPreviewRefreshed", refreshedCount) : AppText.T("web.merge.configApplied")));
                if (scan)
                {
                    Publish(() => this.BeginProgress(AppText.T("web.progress.scan"), scannedCount, false));
                    Publish(() => this.CompleteProgress(AppText.T("web.progress.scanCompleted")));
                }
                Publish(this.NotifyRecordsChanged);
                return new RemuxApplyResult(true, Array.Empty<PipelineInitializationIssue>(), warnings);
            }
        }

        /// <summary>Reset esclusivamente del lavoro Remux; nessun file o setting persistito viene eliminato.</summary>
        public bool Clear()
        {
            lock (this.StateLock)
            {
                if (this.BusyState) return false;
                this._audioCacheCancellation.Cancel();
                this._audioCacheCancellation.Dispose();
                this._audioCacheCancellation = new CancellationTokenSource();
                this._audioExtractor.ClearTimelineCache();
                this._records.Clear();
                this._scannedFileCount = 0;
                this._appliedSnapshotSignature = null;
                this._options = new Options { Mode = Options.MODE_REMUX };
                this._pipeline = new ProcessingPipeline();
                this.ConnectPipeline();
                this.ResetIdleWorkState();
            }
            // Le sessioni chiuse rilasciano i loro temporanei
            lock (this._editorSessions)
            {
                foreach (EditorMediaSession session in this._editorSessions.Values)
                    session.Dispose();
                this._editorSessions.Clear();
            }
            this.NotifyRecordsChanged();
            this.NotifyProgressChanged();
            return true;
        }

        /// <summary>
        /// Stacca il lavoro corrente (pipeline, episodi con le loro analisi, opzioni, inventario applicato) e lascia la card vuota, a
        /// card libera: chi lo pilota lo tiene da parte e lo riattacca senza rifare le analisi. Gli editor aperti si chiudono e la cache
        /// delle forme d'onda si svuota, come in Clear; il log resta
        /// </summary>
        /// <returns>Lavoro staccato, null con la card occupata</returns>
        public RemuxWork DetachWork()
        {
            RemuxWork work;
            lock (this.StateLock)
            {
                if (this.BusyState) return null;
                work = new RemuxWork(this._pipeline, this._records, this._scannedFileCount, this._appliedSnapshotSignature, this._options);
                this._audioCacheCancellation.Cancel();
                this._audioCacheCancellation.Dispose();
                this._audioCacheCancellation = new CancellationTokenSource();
                this._audioExtractor.ClearTimelineCache();
                this._records = new List<FileProcessingRecord>();
                this._scannedFileCount = 0;
                this._appliedSnapshotSignature = null;
                this._options = new Options { Mode = Options.MODE_REMUX };
                this._pipeline = new ProcessingPipeline();
                this.ConnectPipeline();
                this.SelectedIndexState = -1;
            }
            lock (this._editorSessions)
            {
                foreach (EditorMediaSession session in this._editorSessions.Values)
                    session.Dispose();
                this._editorSessions.Clear();
            }
            this.NotifyRecordsChanged();
            return work;
        }

        /// <summary>
        /// Rimette nella card un lavoro staccato con DetachWork, al posto di quello corrente, a card libera. La pipeline del lavoro è
        /// già collegata alla card dalla sua creazione
        /// </summary>
        /// <param name="work">Lavoro staccato</param>
        /// <returns>True se rimesso</returns>
        public bool AttachWork(RemuxWork work)
        {
            lock (this.StateLock)
            {
                if (this.BusyState) return false;
                this._pipeline = work.Pipeline;
                this._records = work.Records;
                this._scannedFileCount = work.ScannedFileCount;
                this._appliedSnapshotSignature = work.AppliedSnapshotSignature;
                this._options = work.Options;
                this.SelectedIndexState = -1;
            }
            this.NotifyRecordsChanged();
            return true;
        }

        /// <summary>
        /// Esegue scan delle cartelle in background (come flusso CLI: check opts + Initialize + ScanFiles)
        /// </summary>
        public void Scan()
        {
            // Verifica parametro obbligatorio: source folder
            if (string.IsNullOrEmpty(this._options.SourceFolder))
            {
                this.AppendLog(AppText.T("web.merge.configureSourceFirst"));
                return;
            }
            this.TryRunExclusive(() =>
            {
                try
                {
                    this.BeginProgress(AppText.T("web.progress.scan"), 0, true);

                    try
                    {
                        this.UpdateProgress("", 0, 0, 0, AppText.T("web.progress.initialization"), true, true);

                        // Inizializza pipeline con opzioni correnti (come flusso CLI)
                        if (!this._pipeline.Initialize(this._options))
                        {
                            this.AppendLog(AppText.T("web.merge.pipelineInitError"));
                            this.CompleteProgress(AppText.T("web.progress.initializationError"));
                            return;
                        }

                        this.UpdateProgress("", 0, 0, 30, AppText.T("web.progress.scanFiles"), true, true);

                        // Scan
                        List<FileProcessingRecord> scanned = this._pipeline.ScanFiles(true);

                        // Ordina per EpisodeId (come flusso CLI)
                        scanned.Sort((a, b) => string.Compare(a.EpisodeId, b.EpisodeId, StringComparison.OrdinalIgnoreCase));

                        // I file senza corrispondenza lingua non entrano nella lista esposta alla UI:
                        // resta il solo conteggio totale per il contatore degli abbinamenti
                        List<FileProcessingRecord> matched = new List<FileProcessingRecord>();
                        for (int i = 0; i < scanned.Count; i++)
                        {
                            if (string.IsNullOrEmpty(scanned[i].LangFilePath))
                                continue;

                            matched.Add(scanned[i]);
                        }

                        lock (this.StateLock)
                        {
                            this._records = matched;
                            this._scannedFileCount = scanned.Count;
                        }

                        // Conta file pronti e saltati
                        int pending = 0;
                        int skipped = 0;
                        for (int i = 0; i < scanned.Count; i++)
                        {
                            if (scanned[i].Status == FileStatus.Pending)
                                pending++;
                            else if (scanned[i].Status == FileStatus.Skipped)
                                skipped++;
                        }

                        this.NotifyRecordsChanged();
                        this.AppendLog(AppText.Count("web.merge.scanCompleted", scanned.Count, pending, skipped));
                        this.CompleteProgress(AppText.T("web.progress.scanCompleted"));
                    }
                    catch (Exception ex)
                    {
                        this.AppendLog(AppText.F("web.merge.scanError", ex.Message));
                        this.CompleteProgress(AppText.T("web.progress.scanError"));
                    }

                }
                finally
                {
                    this.SetBusy(false);
                }
            }, () =>
            {
                this._audioCacheCancellation.Cancel();
                this._audioCacheCancellation.Dispose();
                this._audioCacheCancellation = new CancellationTokenSource();
                this._audioExtractor.ClearTimelineCache();
            });
        }

        /// <summary>
        /// Analizza un singolo episodio in background
        /// </summary>
        /// <param name="index">Indice del record nella lista</param>
        /// <returns>True se l'analisi è partita</returns>
        public bool AnalyzeFile(int index)
        {
            FileProcessingRecord record = this.GetRecord(index);
            return record != null && this.RunAnalysis(new List<FileProcessingRecord> { record }, "web.progress.analyzeEpisode", "web.progress.analysisCompleted",
                "web.merge.analysisSelectionStopped", "web.merge.analysisError", "web.progress.analysisError");
        }

        /// <summary>
        /// Analizza una selezione di episodi in background; un errore di mux selezionato si rianalizza da zero
        /// </summary>
        /// <param name="indices">Indici dei record da analizzare</param>
        /// <returns>True se l'analisi è partita</returns>
        public bool AnalyzeFiles(List<int> indices)
        {
            List<FileProcessingRecord> selected = this.GetRecordsByIndices(indices);
            return selected.Count > 0 && this.RunAnalysis(selected, "web.progress.analyzeSelection", "web.progress.analysisSelectionCompleted",
                "web.merge.analysisSelectionStopped", "web.merge.analysisSelectionError", "web.progress.analysisSelectionError");
        }

        /// <summary>
        /// Analizza tutti gli episodi pendenti in background: in attesa o con l'analisi fallita, mai quelli con il mux fallito
        /// </summary>
        /// <returns>True se l'analisi è partita</returns>
        public bool AnalyzeAll()
        {
            List<FileProcessingRecord> pending;
            lock (this.StateLock)
            {
                // Include anche i file con l'analisi in errore per ritentare (come flusso CLI)
                pending = this._records.Where(record => record.Status == FileStatus.Pending || record.Status == FileStatus.Error).ToList();
            }
            return this.RunAnalysis(pending, "web.progress.analyzeBatch", "web.progress.analysisBatchCompleted",
                "web.merge.analysisBatchStopped", "web.merge.analysisBatchError", "web.progress.analysisBatchError");
        }

        /// <summary>
        /// Esegue merge di un singolo episodio in background
        /// </summary>
        /// <param name="index">Indice del record nella lista</param>
        /// <param name="rewriteDone">True per rifare il mux di un episodio completato, riscrivendo il suo risultato; vale solo con
        /// la cartella di destinazione, perché con Sovrascrivi il sorgente è già stato sostituito</param>
        /// <returns>True se il merge è partito</returns>
        public bool MergeFile(int index, bool rewriteDone = false)
        {
            FileProcessingRecord record = this.GetRecord(index);
            return record != null && this.RunMerge(new List<FileProcessingRecord> { record }, rewriteDone, "web.progress.mergeEpisode", "",
                "web.progress.mergeCompleted", "", "web.merge.mergeError", "web.progress.mergeError");
        }

        /// <summary>
        /// Esegue merge di una selezione di episodi in background
        /// </summary>
        /// <param name="indices">Indici dei record da processare</param>
        /// <param name="rewriteDone">True per rifare il mux degli episodi completati, come in MergeFile</param>
        /// <returns>True se il merge è partito</returns>
        public bool MergeFiles(List<int> indices, bool rewriteDone = false)
        {
            List<FileProcessingRecord> selected = this.GetRecordsByIndices(indices);
            return selected.Count > 0 && this.RunMerge(selected, rewriteDone, "web.progress.mergeSelection", "web.merge.mergeSelectionStopped",
                "web.progress.mergeSelectionCompleted", "web.merge.mergeSelectionCompleted", "web.merge.mergeSelectionError", "web.progress.mergeSelectionError");
        }

        /// <summary>
        /// Esegue merge di tutti gli episodi analizzati o con il mux fallito, in background; gli episodi completati restano come sono
        /// </summary>
        /// <returns>True se il merge è partito</returns>
        public bool MergeAll()
        {
            List<FileProcessingRecord> analyzed;
            lock (this.StateLock)
            {
                analyzed = this._records.Where(record => record.Status == FileStatus.Analyzed || record.Status == FileStatus.MuxError).ToList();
            }
            return this.RunMerge(analyzed, false, "web.progress.mergeBatch", "web.merge.mergeBatchStopped",
                "web.progress.mergeBatchCompleted", "web.merge.mergeBatchCompleted", "web.merge.mergeBatchError", "web.progress.mergeBatchError");
        }

        /// <summary>
        /// Alterna lo stato skip di un episodio
        /// </summary>
        /// <param name="index">Indice del record nella lista</param>
        /// <returns>True se lo stato è cambiato</returns>
        public bool ToggleSkip(int index)
        {
            return this.ToggleSkip(new List<int> { index });
        }

        /// <summary>
        /// Alterna lo stato skip di una selezione di episodi
        /// </summary>
        /// <param name="indices">Indici dei record nella lista</param>
        /// <returns>True se lo stato di almeno un episodio è cambiato</returns>
        public bool ToggleSkip(List<int> indices)
        {
            if (this.BusyState)
                return false;
            bool changed = false;
            foreach (FileProcessingRecord record in this.GetRecordsByIndices(indices))
                changed |= this.ToggleSkipInternal(record);
            if (changed)
                this.NotifyRecordsChanged();
            return changed;
        }

        /// <summary>
        /// Aggiorna il delay manuale di un episodio
        /// </summary>
        /// <param name="index">Indice del record</param>
        /// <param name="audioDelayMs">Delay audio in ms</param>
        /// <param name="subDelayMs">Delay sottotitoli in ms</param>
        /// <returns>True se il delay è stato applicato</returns>
        public bool UpdateDelay(int index, int audioDelayMs, int subDelayMs)
        {
            if (this.BusyState)
                return false;
            FileProcessingRecord record = this.GetRecord(index);

            if (record == null)
            {
                return false;
            }

            record.ManualAudioDelayMs = audioDelayMs;
            record.ManualSubDelayMs = subDelayMs;
            this._pipeline.RecalculateDelays(record);
            this._pipeline.BuildMergeCommand(record);
            this.NotifyRecordsChanged();
            return true;
        }

        /// <summary>
        /// Sostituisce gli ingressi del mux di un record dati da chi pilota la card, e ne rifà il comando di mux: i sottotitoli esterni e il
        /// file di catena da cui prendere il Source
        /// </summary>
        /// <param name="index">Indice del record</param>
        /// <param name="subtitles">Sottotitoli esterni del record</param>
        /// <param name="chainSourcePath">File di catena, vuoto per il Source</param>
        /// <returns>True se applicati</returns>
        public bool SetMuxInputs(int index, List<ExternalSubtitle> subtitles, string chainSourcePath)
        {
            if (this.BusyState)
                return false;
            FileProcessingRecord record = this.GetRecord(index);
            if (record == null)
                return false;

            record.ExternalSubtitles = subtitles;
            record.ChainSourceFilePath = chainSourcePath ?? "";
            this._pipeline.BuildMergeCommand(record);
            this.NotifyRecordsChanged();
            return true;
        }

        /// <summary>
        /// Valida e applica atomicamente una EditMap manuale al record corrente
        /// </summary>
        /// <param name="index">Indice del record nella lista corrente</param>
        /// <param name="expectedEpisodeId">Identità episodio vista all'apertura della dialog</param>
        /// <param name="expectedSourcePath">Path Source visto all'apertura della dialog</param>
        /// <param name="expectedLanguagePath">Path Language visto all'apertura della dialog</param>
        /// <param name="editedMap">Copia della mappa modificata</param>
        /// <param name="sourceDurationMs">Durata indicizzata Source</param>
        /// <param name="languageDurationMs">Durata indicizzata Language</param>
        /// <param name="sourceTailToleranceMs">Durata dell'ultimo frame Source per riconoscere lo scope Tail</param>
        /// <param name="errorMessage">Errore di validazione o applicazione</param>
        /// <returns>True quando il record è stato sostituito con la versione ricalcolata</returns>
        public bool UpdateEditMap(int index, string expectedEpisodeId, string expectedSourcePath, string expectedLanguagePath, EditMap editedMap, double sourceDurationMs, double languageDurationMs, double sourceTailToleranceMs, out string errorMessage)
        {
            errorMessage = "";
            if (editedMap == null || editedMap.Operations == null || editedMap.Operations.Count == 0)
            {
                errorMessage = AppText.T("web.editMap.mapRequired");
                return false;
            }
            if (!double.IsFinite(sourceDurationMs) || sourceDurationMs <= 0.0 || !double.IsFinite(languageDurationMs) || languageDurationMs <= 0.0)
            {
                errorMessage = AppText.T("web.editMap.indexesUnavailable");
                return false;
            }
            lock (this._editMapLock)
            {
                FileProcessingRecord original;
                lock (this.StateLock)
                {
                    original = index >= 0 && index < this._records.Count ? this._records[index] : null;
                }
                if (original == null || !string.Equals(original.EpisodeId, expectedEpisodeId, StringComparison.Ordinal) || !string.Equals(original.SourceFilePath, expectedSourcePath, StringComparison.Ordinal) || !string.Equals(original.LangFilePath, expectedLanguagePath, StringComparison.Ordinal))
                {
                    errorMessage = AppText.T("web.editMap.recordChanged");
                    return false;
                }
                // Un episodio completato si corregge solo con la cartella di destinazione: con Sovrascrivi il sorgente è già il risultato
                if (original.Status == FileStatus.Analyzing || original.Status == FileStatus.Processing || original.Status == FileStatus.Encoding ||
                    original.Status == FileStatus.Skipped || (original.Status == FileStatus.Done && this._options.Overwrite))
                {
                    errorMessage = AppText.T("web.editMap.stateNotEditable");
                    return false;
                }
                if (this.IsBusy && original.Status != FileStatus.Analyzed && original.Status != FileStatus.Error && original.Status != FileStatus.MuxError)
                {
                    errorMessage = AppText.T("web.editMap.busyPendingNotEditable");
                    return false;
                }
                if (!File.Exists(original.SourceFilePath) || !File.Exists(original.LangFilePath))
                {
                    errorMessage = AppText.T("web.editMap.filesUnavailable");
                    return false;
                }

                EditMapProjection projection = EditMapTimelineHelper.BuildProjection(EditMapTimelineHelper.Clone(editedMap), sourceDurationMs, languageDurationMs, sourceTailToleranceMs);
                if (!projection.Validation.IsValid)
                {
                    errorMessage = AppText.F("web.editMap.structuralErrorCount", projection.Validation.Errors.Count);
                    return false;
                }

                FileProcessingRecord updated = this.CloneRecord(original);
                updated.DeepAnalysisMap = EditMapTimelineHelper.Clone(projection.Map);
                updated.DeepAnalysisApplied = true;
                updated.DeepAnalysisMapManuallyEdited = true;
                updated.StretchFactor = projection.Map.StretchFactor;
                updated.SpeedCorrectionApplied = !string.IsNullOrEmpty(projection.Map.StretchFactor);
                updated.SyncOffsetMs = projection.Map.InitialDelayMs;
                updated.ReopenForRemux();
                this._pipeline.RecalculateDelays(updated);
                this._pipeline.BuildMergeCommand(updated);
                if (updated.Status != FileStatus.Analyzed)
                {
                    errorMessage = !string.IsNullOrEmpty(updated.ErrorMessage) ? updated.ErrorMessage : AppText.T("web.editMap.rebuildFailed");
                    return false;
                }

                lock (this.StateLock)
                {
                    if (index < 0 || index >= this._records.Count || !object.ReferenceEquals(this._records[index], original))
                    {
                        errorMessage = AppText.T("web.editMap.changedWhileApplying");
                        return false;
                    }
                    this._records[index] = updated;
                }

                this.AppendLog(AppText.F("web.editMap.appliedLog", updated.EpisodeId, updated.DeepAnalysisMap.Operations.Count));
                this.EditMapApplied?.Invoke(this.CloneRecord(updated), sourceDurationMs, languageDurationMs, sourceTailToleranceMs);
                this.NotifyRecordsChanged();
                return true;
            }
        }

        /// <summary>
        /// Richiede stop cooperativo dell'operazione corrente
        /// </summary>
        public override void Stop()
        {
            lock (this.StateLock)
            {
                if (this._configurationPreparing)
                {
                    this.OperationCancellationState?.Cancel();
                    return;
                }
                this.StopRequested = true;
                if (this.OperationCancellationState != null)
                    this.OperationCancellationState.Cancel();
            }

            this.AppendLog(AppText.T("web.merge.stopRequested"));
        }

        /// <summary>
        /// Numero di file sorgente trovati dall'ultimo scan, comprese le righe scartate perche' senza file lingua
        /// </summary>
        public int ScannedFileCount
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._scannedFileCount;
                }
            }
        }

        /// <summary>
        /// Restituisce una copia della lista record corrente
        /// </summary>
        /// <returns>Lista di record</returns>
        public List<FileProcessingRecord> GetRecords()
        {
            List<FileProcessingRecord> result;
            lock (this.StateLock)
            {
                result = new List<FileProcessingRecord>();
                for (int i = 0; i < this._records.Count; i++)
                {
                    result.Add(this.CloneRecord(this._records[i]));
                }
            }

            return result;
        }

        /// <summary>
        /// Indica se lo scope remux espone il lato richiesto
        /// </summary>
        /// <param name="side">Nome del lato</param>
        /// <returns>True per source e language</returns>
        public bool SupportsSide(string side)
        {
            return string.Equals(side, "source", StringComparison.OrdinalIgnoreCase) || string.Equals(side, "language", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Risolve il file sorgente o quello di lingua di un record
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

        /// <summary>
        /// Risolutore per una richiesta di anteprima o audio vincolata a una sessione dell'editor EditMap
        /// </summary>
        /// <param name="sessionId">Identificativo della sessione</param>
        /// <param name="recordIndex">Indice del record della richiesta</param>
        /// <returns>Risolutore della sessione; l'orchestratore, che legge solo i Matroska originali, se la sessione è chiusa o il record
        /// ha cambiato file nel frattempo; null se il record non esiste</returns>
        public IMediaSourceResolver ResolveEditorMedia(Guid sessionId, int recordIndex)
        {
            FileProcessingRecord record = this.GetRecord(recordIndex);
            EditorMediaSession session;
            if (record == null)
                return null;
            lock (this._editorSessions)
                this._editorSessions.TryGetValue(sessionId, out session);
            // Una sessione aperta su file diversi da quelli del record (scan nel frattempo) non vale più
            if (session == null || session.GetOriginalPath("source") != record.SourceFilePath || session.GetOriginalPath("language") != record.LangFilePath)
                return this;
            return new EditorMediaSessionResolver(session, (index, side) => PipelineTrackSelectionResolver.ResolveDisplayAudio(record, string.Equals(side, "source", StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Apre la sessione dei Matroska letti dall'editor EditMap di un record: i container diversi da MKV passano da un temporaneo,
        /// condiviso con l'analisi o l'elaborazione che tengono già lo stesso file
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
            // Registrata prima di normalizzare: Clear durante l'apertura la rilascia come le altre
            lock (this._editorSessions)
                this._editorSessions[opened] = session;
            string error = session.Open(cancellation);
            // L'editor chiuso durante la normalizzazione ha annullato l'apertura: il temporaneo non deve restare
            if (error.Length > 0 || cancellation.IsCancellationRequested)
            {
                this.CloseEditorMedia(opened);
                return error;
            }
            sessionId = opened;
            return "";
        }

        /// <summary>
        /// Chiude una sessione dell'editor EditMap: l'ultimo lease di un file cancella il suo temporaneo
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
        /// Cerca un record per identità, come fa la conferma dell'editor EditMap: l'indice di un episodio cambia con lo scan
        /// </summary>
        /// <param name="episodeId">Identificativo dell'episodio</param>
        /// <param name="sourceFilePath">Percorso del file Source</param>
        /// <param name="langFilePath">Percorso del file Lang</param>
        /// <returns>Indice del record, -1 se non c'è</returns>
        public int FindRecordIndex(string episodeId, string sourceFilePath, string langFilePath)
        {
            lock (this.StateLock)
            {
                return this._records.FindIndex(record => string.Equals(record.EpisodeId, episodeId, StringComparison.Ordinal) &&
                    string.Equals(record.SourceFilePath, sourceFilePath, StringComparison.Ordinal) && string.Equals(record.LangFilePath, langFilePath, StringComparison.Ordinal));
            }
        }

        /// <summary>
        /// Restituisce un record per indice
        /// </summary>
        /// <param name="index">Indice nella lista</param>
        /// <returns>Record o null se indice non valido</returns>
        public FileProcessingRecord GetRecord(int index)
        {
            FileProcessingRecord result = null;
            lock (this.StateLock)
            {
                if (index >= 0 && index < this._records.Count)
                {
                    result = this._records[index];
                }
            }

            return result;
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Analizza in background i record dati, nell'ordine
        /// </summary>
        /// <param name="records">Record da analizzare</param>
        /// <param name="operationKey">Testo dell'operazione nell'avanzamento</param>
        /// <param name="completedKey">Stato finale dell'avanzamento senza stop</param>
        /// <param name="stoppedLogKey">Riga di log dello stop</param>
        /// <param name="errorLogKey">Riga di log di un errore, con il messaggio</param>
        /// <param name="errorProgressKey">Stato finale dell'avanzamento con un errore</param>
        /// <returns>True se l'analisi è partita</returns>
        private bool RunAnalysis(List<FileProcessingRecord> records, string operationKey, string completedKey, string stoppedLogKey, string errorLogKey, string errorProgressKey)
        {
            return this.TryRunExclusive(() =>
            {
                bool stopped = false;
                bool failed = false;
                try
                {
                    this.BeginProgress(AppText.T(operationKey), records.Count, false);
                    try
                    {
                        for (int i = 0; i < records.Count && !stopped; i++)
                        {
                            if (this.IsStopRequested())
                            {
                                stopped = true;
                                break;
                            }

                            this.UpdateProgress(records[i].SourceFileName, i + 1, i, 5, AppText.T("web.progress.analysis"), false, false);
                            this._pipeline.AnalyzeFile(records[i], this.OperationCancellationToken);
                            this.NotifyRecordsChanged();
                            this.UpdateProgress(records[i].SourceFileName, i + 1, i + 1, 100, AppText.T("web.progress.completed"), false, false);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        stopped = true;
                    }
                    catch (Exception ex)
                    {
                        failed = true;
                        this.AppendLog(AppText.F(errorLogKey, ex.Message));
                        this.CompleteProgress(AppText.T(errorProgressKey));
                    }

                    if (stopped)
                    {
                        this.AppendLog(AppText.T(stoppedLogKey));
                        this.CompleteProgress(AppText.T("web.progress.analysisStopped"));
                    }
                    else if (!failed)
                    {
                        this.CompleteProgress(AppText.T(completedKey));
                    }
                }
                finally
                {
                    this.SetBusy(false);
                    this.RaiseOperationCompleted(RemuxOperationKind.Analysis, !failed, stopped);
                }
            });
        }

        /// <summary>
        /// Esegue in background il merge dei record dati, nell'ordine; un record completato si rielabora solo con rewriteDone e con la
        /// cartella di destinazione, e torna analizzato soltanto qui, a operazione partita
        /// </summary>
        /// <param name="records">Record da processare</param>
        /// <param name="rewriteDone">True per riscrivere il risultato dei record completati</param>
        /// <param name="operationKey">Testo dell'operazione nell'avanzamento</param>
        /// <param name="stoppedLogKey">Riga di log dello stop, vuota per non scriverla</param>
        /// <param name="completedKey">Stato finale dell'avanzamento senza stop</param>
        /// <param name="completedLogKey">Riga di log della fine, vuota per non scriverla</param>
        /// <param name="errorLogKey">Riga di log di un errore, con il messaggio</param>
        /// <param name="errorProgressKey">Stato finale dell'avanzamento con un errore</param>
        /// <returns>True se il merge è partito</returns>
        private bool RunMerge(List<FileProcessingRecord> records, bool rewriteDone, string operationKey, string stoppedLogKey, string completedKey, string completedLogKey, string errorLogKey, string errorProgressKey)
        {
            return this.TryRunExclusive(() =>
            {
                bool stopped = false;
                bool failed = false;
                try
                {
                    this.BeginProgress(AppText.T(operationKey), records.Count, false);
                    try
                    {
                        for (int i = 0; i < records.Count && !this.IsStopRequested(); i++)
                        {
                            if (rewriteDone && records[i].Status == FileStatus.Done && !this._options.Overwrite)
                                records[i].ReopenForRemux();
                            this.UpdateProgress(records[i].SourceFileName, i + 1, i, 10, AppText.T("web.progress.merge"), false, false);
                            this._pipeline.MergeFile(records[i], this.OperationCancellationToken);
                            this.NotifyRecordsChanged();
                            this.UpdateProgress(records[i].SourceFileName, i + 1, i + 1, 100, AppText.T("web.progress.completed"), false, false);
                        }

                        // Lo stop si controlla anche dopo l'ultima coppia, che il controllo in testa al ciclo non rivede
                        stopped = this.IsStopRequested();
                        string logKey = stopped ? stoppedLogKey : completedLogKey;
                        if (logKey.Length > 0)
                            this.AppendLog(AppText.T(logKey));
                        this.CompleteProgress(AppText.T(stopped ? "web.progress.mergeStopped" : completedKey));
                    }
                    catch (Exception ex)
                    {
                        failed = true;
                        stopped = this.IsStopRequested();
                        this.AppendLog(AppText.F(errorLogKey, ex.Message));
                        this.CompleteProgress(AppText.T(errorProgressKey));
                    }
                }
                finally
                {
                    this.SetBusy(false);
                    this.RaiseOperationCompleted(RemuxOperationKind.Merge, !failed, stopped);
                }
            });
        }

        /// <summary>
        /// Avvisa chi pilota l'orchestratore della fine di un'operazione, a card già libera: può avviare subito la successiva
        /// </summary>
        /// <param name="kind">Tipo dell'operazione</param>
        /// <param name="succeeded">False se l'operazione si è interrotta per un errore; gli esiti per episodio stanno nei record</param>
        /// <param name="stopped">True se l'operazione è stata fermata</param>
        private void RaiseOperationCompleted(RemuxOperationKind kind, bool succeeded, bool stopped)
        {
            try
            {
                this.OperationCompleted?.Invoke(new RemuxOperationOutcome(kind, succeeded, stopped));
            }
            catch (Exception ex)
            {
                this.AppendLog(ex.Message);
            }
        }

        /// <summary>Collega anche la nuova pipeline creata da Clear, senza cambiare callback globali.</summary>
        private void ConnectPipeline()
        {
            this._pipeline.OnLogMessage += (section, _, text) =>
            {
                string prefix = ConsoleHelper.FormatSectionPrefix(section);
                this.AppendLog(!string.IsNullOrEmpty(prefix) ? prefix + text : text);
            };
            this._pipeline.OnFileUpdated += _ => this.NotifyRecordsChanged();
            this._pipeline.OnAnalysisMediaReady += (record, languageTracks, cancellation) =>
            {
                List<MediaSource> media = new List<MediaSource>
                {
                    new MediaSource(record.SourceFilePath, PipelineTrackSelectionResolver.ResolveDisplayAudio(record, true)),
                    new MediaSource(record.LangFilePath, new List<TrackInfo>(languageTracks))
                };
                // L'editor legge gli altri container da un proprio temporaneo: prepararne le cache sull'originale non serve
                media.RemoveAll(item => !MediaContainerFormats.IsMatroska(item.FilePath));
                CancellationTokenSource warmupCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation, this._audioCacheCancellation.Token);
                // La preparazione può finire dopo l'analisi: conta come lavoro, così la memoria non si restituisce mentre è in corso
                MemoryReleaseScheduler.EnterWork();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using (warmupCancellation)
                            await this.WarmAudioTimelinesAsync(media, this._audioExtractor, this._frameAccess, warmupCancellation.Token);
                    }
                    finally
                    {
                        MemoryReleaseScheduler.ExitWork();
                    }
                });
            };
        }

        /// <summary>Prepara prima le tracce iniziali dei due lati, poi le alternative, senza bloccare l'analisi video</summary>
        /// <param name="media">Snapshot dei file e delle tracce selezionabili</param>
        /// <param name="audioExtractor">Cache condivisa delle visualizzazioni</param>
        /// <param name="frameAccess">Cache condivisa degli indici</param>
        /// <param name="cancellation">Annullamento dell'analisi</param>
        /// <returns>Completamento della preparazione facoltativa</returns>
        private async Task WarmAudioTimelinesAsync(List<MediaSource> media, AudioEnvelopeExtractor audioExtractor, VideoFrameAccessService frameAccess, CancellationToken cancellation)
        {
            bool acquired = false;
            try
            {
                await this._audioWarmup.WaitAsync(cancellation);
                acquired = true;
                int trackCount = 0;
                foreach (MediaSource source in media)
                    trackCount = Math.Max(trackCount, source.AudioTracks.Count);
                for (int i = 0; i < trackCount; i++)
                {
                    foreach (bool highQuality in new bool[] { false, true })
                    {
                        foreach (MediaSource source in media)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            if (i >= source.AudioTracks.Count)
                                continue;
                            try
                            {
                                await MediaEndpoints.WarmAudioTimelineAsync(source.FilePath, source.AudioTracks[i].Id, highQuality, audioExtractor, frameAccess, cancellation);
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception exception)
                            {
                                if (!cancellation.IsCancellationRequested)
                                    this.AppendLog(AppText.F("web.merge.audioPreviewFailed", Path.GetFileName(source.FilePath), exception.Message));
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                if (acquired)
                    this._audioWarmup.Release();
            }
        }

        /// <summary>
        /// Restituisce record originali per una lista di indici, senza duplicati
        /// </summary>
        /// <param name="indices">Indici richiesti</param>
        /// <returns>Lista record originali</returns>
        private List<FileProcessingRecord> GetRecordsByIndices(List<int> indices)
        {
            List<FileProcessingRecord> result = new List<FileProcessingRecord>();

            if (indices == null)
            {
                return result;
            }

            lock (this.StateLock)
            {
                for (int i = 0; i < indices.Count; i++)
                {
                    if (indices[i] < 0 || indices[i] >= this._records.Count)
                    {
                        continue;
                    }

                    if (!result.Contains(this._records[indices[i]]))
                    {
                        result.Add(this._records[indices[i]]);
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Verifica se la nuova configurazione richiede un nuovo scan
        /// </summary>
        private bool ScanInputsChanged(Options previousOptions, Options newOptions)
        {
            bool result = false;

            if (previousOptions == null || newOptions == null)
            {
                return true;
            }

            if (!string.Equals(previousOptions.SourceFolder, newOptions.SourceFolder, StringComparison.Ordinal) ||
                !string.Equals(previousOptions.LanguageFolder, newOptions.LanguageFolder, StringComparison.Ordinal) ||
                !string.Equals(previousOptions.MatchPattern, newOptions.MatchPattern, StringComparison.Ordinal) ||
                previousOptions.Recursive != newOptions.Recursive)
            {
                result = true;
            }

            return result;
        }

        /// <summary>
        /// Verifica se la nuova configurazione invalida realmente i risultati di analisi
        /// </summary>
        private bool AnalysisOptionsChanged(Options previousOptions, Options newOptions)
        {
            bool result = false;

            if (previousOptions == null || newOptions == null)
            {
                return true;
            }

            // Le regole tracce restano fuori: l'analisi legge solo video e, con Deep, gli audio espliciti della coppia.
            // Conta soltanto il passaggio con/senza file lingua, che cambia il percorso dell'analisi.
            if (NeedsMerge(previousOptions) != NeedsMerge(newOptions) ||
                previousOptions.FrameSync != newOptions.FrameSync ||
                previousOptions.DeepAnalysis != newOptions.DeepAnalysis ||
                !string.Equals(previousOptions.SpeedCorrectionMode, newOptions.SpeedCorrectionMode, StringComparison.Ordinal) ||
                !string.Equals(previousOptions.ManualStretchFactor, newOptions.ManualStretchFactor, StringComparison.Ordinal) ||
                !string.Equals(previousOptions.AnalysisCropSourcePx, newOptions.AnalysisCropSourcePx, StringComparison.Ordinal) ||
                !string.Equals(previousOptions.AnalysisCropLanguagePx, newOptions.AnalysisCropLanguagePx, StringComparison.Ordinal))
            {
                result = true;
            }

            return result;
        }

        private static bool TrackSelectionsEqual(RemuxTrackSelection left, RemuxTrackSelection right)
        {
            if (left == null || right == null) return left == right;
            if (left.Pairs.Count != right.Pairs.Count) return false;
            Dictionary<string, RemuxPairTrackSelection> pairs = right.Pairs.ToDictionary(pair => pair.PairKey, StringComparer.Ordinal);
            return left.Pairs.All(pair => pairs.TryGetValue(pair.PairKey, out RemuxPairTrackSelection other) &&
                pair.SourceAudioIds.SetEquals(other.SourceAudioIds) && pair.SourceSubIds.SetEquals(other.SourceSubIds) &&
                pair.LangAudioIds.SetEquals(other.LangAudioIds) && pair.LangSubIds.SetEquals(other.LangSubIds));
        }

        /// <summary>Confronta l'input della coppia, non i risultati né la selezione di altre coppie.
        /// Il passaggio esplicito/legacy cambia anche l'autorità Source-fill e invalida i derivati.</summary>
        private static bool TrackSelectionChanged(FileProcessingRecord record, Options options)
        {
            RemuxPairTrackSelection previous = record.ExplicitTrackSelection;
            RemuxPairTrackSelection next = FindPairSelection(record, options);
            if (previous == null || next == null) return previous != next;
            return previous.PairKey != next.PairKey ||
                !previous.SourceAudioIds.SetEquals(next.SourceAudioIds) || !previous.SourceSubIds.SetEquals(next.SourceSubIds) ||
                !previous.LangAudioIds.SetEquals(next.LangAudioIds) || !previous.LangSubIds.SetEquals(next.LangSubIds);
        }

        private static RemuxPairTrackSelection FindPairSelection(FileProcessingRecord record, Options options) =>
            options.ExplicitTrackSelection?.Pairs.FirstOrDefault(pair =>
                pair.PairKey == RemuxPairTrackSelection.CreatePairKey(record.SourceFilePath, record.LangFilePath));

        /// <summary>Stessa regola di ProcessingPipeline: senza selezione esplicita né lingue target non c'è file lingua.</summary>
        private static bool NeedsMerge(Options options) =>
            options.ExplicitTrackSelection != null || (options.TargetLanguage?.Count > 0);

        /// <summary>Input di analisi propri della coppia, da valutare prima di riapplicare la selezione al record.
        /// Con Deep Analysis gli audio espliciti scelgono gli stream del raffinamento audio, mentre la selezione
        /// a regole usa l'inventario completo; un record Done segue la sua selezione per poter essere rielaborato.
        /// La mappa Deep incorpora anche il gain Source fill: conta solo se cambia su operazioni effettivamente riempite.</summary>
        private static bool PairAnalysisInputsChanged(FileProcessingRecord record, Options previousOptions, Options options)
        {
            if (record.Status == FileStatus.Done) return TrackSelectionChanged(record, options);
            if (record.Status != FileStatus.Analyzed && record.Status != FileStatus.Error && record.Status != FileStatus.MuxError) return false;
            if (SourceFillGainChanged(record, previousOptions, options)) return true;
            if (!options.DeepAnalysis) return false;
            RemuxPairTrackSelection previous = record.ExplicitTrackSelection;
            RemuxPairTrackSelection next = FindPairSelection(record, options);
            if (previous == null || next == null) return previous != next;
            return !previous.SourceAudioIds.SetEquals(next.SourceAudioIds) || !previous.LangAudioIds.SetEquals(next.LangAudioIds);
        }

        /// <summary>Ripete il criterio di AudioProcessingPlanner.ApplySourceFillGain, usato dall'analisi Deep, con le
        /// opzioni vecchie e nuove: lo stretch è quello della mappa o, in sua assenza, quello del record.</summary>
        private static bool SourceFillGainChanged(FileProcessingRecord record, Options previousOptions, Options options)
        {
            EditMap map = record.DeepAnalysisMap;
            if (map == null || map.Operations == null || previousOptions == null) return false;
            string stretchFactor = !string.IsNullOrEmpty(map.StretchFactor) ? map.StretchFactor : record.StretchFactor;
            double stretchRatio = 1.0;
            if (!string.IsNullOrEmpty(stretchFactor) &&
                !RemuxForge.Core.Analysis.Speed.SpeedCorrectionService.TryParseStretchFactor(stretchFactor, out stretchRatio, out _))
                stretchRatio = 1.0;
            bool gainChanged = Math.Abs(previousOptions.AudioSourceFillGainDb - options.AudioSourceFillGainDb) > 0.0001;
            foreach (EditOperation operation in map.Operations)
            {
                bool wasFilled = AudioProcessingPlanner.IsSourceFilledOperation(operation, previousOptions, stretchRatio);
                bool isFilled = AudioProcessingPlanner.IsSourceFilledOperation(operation, options, stretchRatio);
                if (wasFilled != isFilled || (isFilled && gainChanged)) return true;
            }
            return false;
        }

        /// <summary>Firma di valore della preview editor: piano concreto e input audio che non sono tutti
        /// materializzati nel piano (formato, scope, flag e gain). Nessun probe o fallback di tracce.</summary>
        public static string GetEditMapPreviewSignature(FileProcessingRecord record, Options options)
        {
            return JsonSerializer.Serialize(new
            {
                record?.AudioProcessingPreview,
                record?.DeepAnalysisMap,
                record?.SyncOffsetMs,
                record?.AudioDelayApplied,
                record?.SubDelayApplied,
                record?.StretchFactor,
                options?.AudioFormat,
                options?.AudioProcessingScope,
                options?.AudioDownsample24To16,
                options?.AudioPeakNormalize,
                options?.AudioPeakTargetDb,
                options?.AudioFixedGain,
                options?.AudioFixedGainDb,
                options?.AudioSourceFillLanguage,
                options?.AudioSourceFillThresholdMs,
                options?.AudioSourceFillStart,
                options?.AudioSourceFillEnd,
                options?.AudioSourceFillInsertSilence,
                options?.AudioSourceFillGainDb,
                options?.AudioDelay,
                options?.SubtitleDelay,
                options?.DeepAnalysis,
                options?.FrameSync,
                options?.SpeedCorrectionMode,
                options?.ManualStretchFactor
            });
        }

        /// <summary>
        /// Verifica se la nuova configurazione richiede soltanto di ricostruire render e preview
        /// </summary>
        private bool RenderOptionsChanged(Options previousOptions, Options newOptions)
        {
            bool result = false;

            if (previousOptions == null || newOptions == null)
            {
                return true;
            }

            if (!this.StringListsEqual(previousOptions.TargetLanguage, newOptions.TargetLanguage) ||
                !TrackSelectionsEqual(previousOptions.ExplicitTrackSelection, newOptions.ExplicitTrackSelection) ||
                previousOptions.SkipPairsWithoutSelectedLangTracks != newOptions.SkipPairsWithoutSelectedLangTracks ||
                !this.StringListsEqual(previousOptions.AudioCodec, newOptions.AudioCodec) ||
                previousOptions.SubOnly != newOptions.SubOnly ||
                previousOptions.AudioOnly != newOptions.AudioOnly ||
                !this.StringListsEqual(previousOptions.KeepSourceAudioLangs, newOptions.KeepSourceAudioLangs) ||
                !this.StringListsEqual(previousOptions.KeepSourceAudioCodec, newOptions.KeepSourceAudioCodec) ||
                !this.StringListsEqual(previousOptions.KeepSourceSubtitleLangs, newOptions.KeepSourceSubtitleLangs) ||
                previousOptions.SubtitleCanvasRewrite != newOptions.SubtitleCanvasRewrite ||
                previousOptions.CopyLangChapters != newOptions.CopyLangChapters ||
                !string.Equals(previousOptions.ExternalSubtitleFolder, newOptions.ExternalSubtitleFolder, StringComparison.Ordinal) ||
                !string.Equals(previousOptions.ExternalSubtitleTimeBase, newOptions.ExternalSubtitleTimeBase, StringComparison.Ordinal) ||
                !string.Equals(previousOptions.ExternalSubtitleCharset, newOptions.ExternalSubtitleCharset, StringComparison.Ordinal) ||
                previousOptions.AudioDelay != newOptions.AudioDelay ||
                previousOptions.SubtitleDelay != newOptions.SubtitleDelay ||
                previousOptions.AudioSourceFillThresholdMs != newOptions.AudioSourceFillThresholdMs ||
                previousOptions.AudioSourceFillStart != newOptions.AudioSourceFillStart ||
                previousOptions.AudioSourceFillEnd != newOptions.AudioSourceFillEnd ||
                previousOptions.AudioSourceFillInsertSilence != newOptions.AudioSourceFillInsertSilence ||
                Math.Abs(previousOptions.AudioSourceFillGainDb - newOptions.AudioSourceFillGainDb) > 0.0001 ||
                previousOptions.Overwrite != newOptions.Overwrite ||
                !string.Equals(previousOptions.AudioSourceFillLanguage, newOptions.AudioSourceFillLanguage, StringComparison.Ordinal) ||
                !string.Equals(previousOptions.DestinationFolder, newOptions.DestinationFolder, StringComparison.Ordinal) ||
                !string.Equals(previousOptions.AudioFormat, newOptions.AudioFormat, StringComparison.Ordinal) ||
                !string.Equals(previousOptions.AudioProcessingScope, newOptions.AudioProcessingScope, StringComparison.Ordinal) ||
                previousOptions.AudioDownsample24To16 != newOptions.AudioDownsample24To16 ||
                previousOptions.AudioPeakNormalize != newOptions.AudioPeakNormalize ||
                Math.Abs(previousOptions.AudioPeakTargetDb - newOptions.AudioPeakTargetDb) > 0.0001 ||
                previousOptions.AudioFixedGain != newOptions.AudioFixedGain ||
                Math.Abs(previousOptions.AudioFixedGainDb - newOptions.AudioFixedGainDb) > 0.0001 ||
                !string.Equals(previousOptions.EncodingProfileName, newOptions.EncodingProfileName, StringComparison.Ordinal) ||
                !string.Equals(previousOptions.MkvMergePath, newOptions.MkvMergePath, StringComparison.Ordinal))
            {
                result = true;
            }

            return result;
        }

        /// <summary>
        /// Confronta due liste stringa preservando ordine e valori
        /// </summary>
        private bool StringListsEqual(List<string> left, List<string> right)
        {
            bool result = false;

            if (left == null || right == null)
            {
                return left == right;
            }

            if (left.Count == right.Count)
            {
                result = true;
                for (int i = 0; i < left.Count; i++)
                {
                    if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
                    {
                        result = false;
                        break;
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Applica la logica skip/unskip su un record
        /// </summary>
        /// <param name="record">Record da aggiornare</param>
        /// <returns>True se lo stato è cambiato</returns>
        private bool ToggleSkipInternal(FileProcessingRecord record)
        {
            bool changed = false;
            if (record.Status == FileStatus.Skipped)
            {
                // In merge mode, consenti unskip solo se c'è un file lingua associato
                if (this._options.TargetLanguage.Count == 0 || !string.IsNullOrEmpty(record.LangFilePath))
                {
                    record.Status = FileStatus.Pending;
                    record.SkipReason = "";
                    changed = true;
                }
            }
            else if (record.Status == FileStatus.Pending || record.Status == FileStatus.Analyzed || record.Status == FileStatus.Error || record.Status == FileStatus.MuxError)
            {
                record.SetManualSkip("");
                record.SkipCode = FileProcessingRecord.SKIP_BY_USER;
                changed = true;
            }
            this._pipeline.ApplyTrackSelections(new[] { record });
            return changed;
        }

        /// <summary>
        /// Imposta lo stato busy e notifica
        /// </summary>
        /// <param name="busy">Stato busy</param>
        private void SetBusy(bool busy)
        {
            CancellationTokenSource cancellation = null;
            lock (this.StateLock)
            {
                this.BusyState = busy;
                this.StopRequested = false;
                if (!busy)
                {
                    cancellation = this.OperationCancellationState;
                    this.OperationCancellationState = null;
                }
            }
            if (cancellation != null)
                cancellation.Dispose();

            this.NotifyProgressChanged();
        }

        /// <summary>
        /// Crea uno snapshot UI di un record senza condividere liste mutabili
        /// </summary>
        /// <param name="record">Record originale</param>
        /// <returns>Copia per lettura UI</returns>
        private FileProcessingRecord CloneRecord(FileProcessingRecord record)
        {
            FileProcessingRecord result = new FileProcessingRecord();

            result.EpisodeId = record.EpisodeId;
            result.SourceFileName = record.SourceFileName;
            result.SourceSize = record.SourceSize;
            result.SourceAudioLangs = new List<string>(record.SourceAudioLangs);
            result.SourceSubLangs = new List<string>(record.SourceSubLangs);
            result.LangFileName = record.LangFileName;
            result.LangSize = record.LangSize;
            result.LangAudioLangs = new List<string>(record.LangAudioLangs);
            result.LangSubLangs = new List<string>(record.LangSubLangs);
            result.ResultFileName = record.ResultFileName;
            result.ResultSize = record.ResultSize;
            result.ResultAudioLangs = new List<string>(record.ResultAudioLangs);
            result.ResultSubLangs = new List<string>(record.ResultSubLangs);
            result.AudioDelayApplied = record.AudioDelayApplied;
            result.SubDelayApplied = record.SubDelayApplied;
            result.FrameSyncTimeMs = record.FrameSyncTimeMs;
            result.FrameSyncResult = record.FrameSyncResult;
            result.MergeTimeMs = record.MergeTimeMs;
            result.Success = record.Success;
            result.SpeedCorrectionTimeMs = record.SpeedCorrectionTimeMs;
            result.StretchFactor = record.StretchFactor;
            result.SpeedCorrectionApplied = record.SpeedCorrectionApplied;
            result.SkipReason = record.SkipReason;
            result.SkipCode = record.SkipCode;
            result.Status = record.Status;
            result.ManualAudioDelayMs = record.ManualAudioDelayMs;
            result.ManualSubDelayMs = record.ManualSubDelayMs;
            result.ExternalSubtitles = record.ExternalSubtitles.Select(external => external.Clone()).ToList();
            result.ChainSourceFilePath = record.ChainSourceFilePath;
            result.AnalysisLog = new List<string>(record.AnalysisLog);
            result.ErrorMessage = record.ErrorMessage;
            result.ErrorFromPreview = record.ErrorFromPreview;
            result.SourceFilePath = record.SourceFilePath;
            result.LangFilePath = record.LangFilePath;
            result.SyncOffsetMs = record.SyncOffsetMs;
            result.MergeCommand = record.MergeCommand;
            result.EncodingProfileName = record.EncodingProfileName;
            result.EncodingTimeMs = record.EncodingTimeMs;
            result.EncodedSize = record.EncodedSize;
            result.EncodingCommand = record.EncodingCommand;
            result.ResultFilePath = record.ResultFilePath;
            result.SourceAudioTracks = new List<TrackInfo>(record.SourceAudioTracks);
            result.SourceSubTracks = new List<TrackInfo>(record.SourceSubTracks);
            result.KeptSourceAudioIds = new List<int>(record.KeptSourceAudioIds);
            result.KeptSourceSubIds = new List<int>(record.KeptSourceSubIds);
            result.ImportedAudioTracks = new List<TrackInfo>(record.ImportedAudioTracks);
            result.ImportedSubTracks = new List<TrackInfo>(record.ImportedSubTracks);
            result.DisplayAudioFormat = record.DisplayAudioFormat;
            result.DeepAnalysisMap = EditMapTimelineHelper.Clone(record.DeepAnalysisMap);
            result.DeepAnalysisTimeMs = record.DeepAnalysisTimeMs;
            result.DeepAnalysisApplied = record.DeepAnalysisApplied;
            result.DeepAnalysisMapManuallyEdited = record.DeepAnalysisMapManuallyEdited;
            result.DeepAnalysisResult = record.DeepAnalysisResult;
            result.DeepAnalysisDiagnosticsPath = record.DeepAnalysisDiagnosticsPath;
            result.AudioProcessingPreview = this.CloneAudioProcessingPlan(record.AudioProcessingPreview);
            result.CopyTrackSelectionStateFrom(record);

            return result;
        }

        /// <summary>
        /// Clona il piano audio preview evitando condivisione delle liste mutabili
        /// </summary>
        /// <param name="source">Piano audio originale</param>
        /// <returns>Copia del piano o null</returns>
        private AudioProcessingPlan CloneAudioProcessingPlan(AudioProcessingPlan source)
        {
            AudioProcessingPlan result;
            if (source == null)
            {
                return null;
            }

            result = new AudioProcessingPlan();
            for (int i = 0; i < source.SourceTracks.Count; i++)
            {
                result.SourceTracks.Add(this.CloneAudioTrackProcessingPlan(source.SourceTracks[i]));
            }
            for (int i = 0; i < source.LangTracks.Count; i++)
            {
                result.LangTracks.Add(this.CloneAudioTrackProcessingPlan(source.LangTracks[i]));
            }

            return result;
        }

        /// <summary>
        /// Clona il piano di una traccia audio
        /// </summary>
        /// <param name="source">Piano traccia originale</param>
        /// <returns>Copia del piano traccia</returns>
        private AudioTrackProcessingPlan CloneAudioTrackProcessingPlan(AudioTrackProcessingPlan source)
        {
            AudioTrackProcessingPlan result = new AudioTrackProcessingPlan();
            result.IsSource = source.IsSource;
            result.Track = source.Track;
            result.GenericProcessing = source.GenericProcessing;
            result.GenericRenderRequired = source.GenericRenderRequired;
            result.TimelinePolicyRenderRequired = source.TimelinePolicyRenderRequired;
            result.StretchRender = source.StretchRender;
            result.StretchFactor = source.StretchFactor;
            result.StretchRatio = source.StretchRatio;
            result.AudioTempo = source.AudioTempo;
            result.AudioTempoFilter = source.AudioTempoFilter;
            result.InitialTimelineOffsetMs = source.InitialTimelineOffsetMs;
            result.DeepEditRender = source.DeepEditRender;
            result.SourceFillConfigured = source.SourceFillConfigured;
            result.SourceFillHasWork = source.SourceFillHasWork;
            result.ActualSourceFill = source.ActualSourceFill;
            result.RenderRequired = source.RenderRequired;
            result.BypassAudioDelay = source.BypassAudioDelay;
            result.SourceFillTrack = source.SourceFillTrack;
            result.SourceFillPlan = this.CloneAudioSourceFillPlan(source.SourceFillPlan);
            result.ErrorMessage = source.ErrorMessage;
            result.WarningMessage = source.WarningMessage;
            return result;
        }

        /// <summary>
        /// Clona il dettaglio source-fill del piano audio
        /// </summary>
        /// <param name="source">Piano source-fill originale</param>
        /// <returns>Copia del piano source-fill o null</returns>
        private AudioSourceFillPlan CloneAudioSourceFillPlan(AudioSourceFillPlan source)
        {
            AudioSourceFillPlan result;
            if (source == null)
            {
                return null;
            }

            result = new AudioSourceFillPlan();
            result.StartFillMs = source.StartFillMs;
            result.EndFillMs = source.EndFillMs;
            result.SourceDurationMs = source.SourceDurationMs;
            result.StretchRatio = source.StretchRatio;
            result.LangTempo = source.LangTempo;
            result.SourceInitialTimelineOffsetMs = source.SourceInitialTimelineOffsetMs;
            result.LangInitialTimelineOffsetMs = source.LangInitialTimelineOffsetMs;
            result.InitialSilenceMs = source.InitialSilenceMs;
            result.InitialTrimMs = source.InitialTrimMs;
            result.InsertOperations = new List<EditOperation>(source.InsertOperations);
            result.SourceFilledOperations = new List<EditOperation>(source.SourceFilledOperations);
            return result;
        }

        /// <summary>
        /// Inizializza lo stato avanzamento
        /// </summary>
        /// <param name="operation">Nome operazione</param>
        /// <param name="total">Numero totale elementi</param>
        /// <param name="indeterminate">True se durata non determinabile</param>
        private void BeginProgress(string operation, int total, bool indeterminate)
        {
            lock (this.StateLock)
            {
                this.ProgressState.IsActive = true;
                this.ProgressState.Operation = operation;
                this.ProgressState.CurrentEpisode = "";
                this.ProgressState.CurrentStatus = "";
                this.ProgressState.CurrentIndex = 0;
                this.ProgressState.Total = total;
                this.ProgressState.Completed = 0;
                this.ProgressState.CurrentPercent = 0;
                this.ProgressState.GlobalPercent = 0;
                this.ProgressState.CurrentIndeterminate = indeterminate;
                this.ProgressState.GlobalIndeterminate = indeterminate || total <= 0;
            }

            this.NotifyProgressChanged();
        }

        /// <summary>
        /// Aggiorna lo stato avanzamento
        /// </summary>
        private void UpdateProgress(string currentEpisode, int currentIndex, int completed, int currentPercent, string currentStatus, bool currentIndeterminate, bool globalIndeterminate)
        {
            int globalPercent = 0;
            lock (this.StateLock)
            {
                if (this.ProgressState.Total > 0)
                {
                    globalPercent = completed * 100 / this.ProgressState.Total;
                }

                this.ProgressState.CurrentEpisode = currentEpisode != null ? currentEpisode : "";
                this.ProgressState.CurrentStatus = currentStatus != null ? currentStatus : "";
                this.ProgressState.CurrentIndex = currentIndex;
                this.ProgressState.Completed = completed;
                this.ProgressState.CurrentPercent = this.ClampPercent(currentPercent);
                this.ProgressState.GlobalPercent = this.ClampPercent(globalPercent);
                this.ProgressState.CurrentIndeterminate = currentIndeterminate;
                this.ProgressState.GlobalIndeterminate = globalIndeterminate || this.ProgressState.Total <= 0;
            }

            this.NotifyProgressChanged();
        }

        /// <summary>
        /// Marca lo stato avanzamento come completato
        /// </summary>
        /// <param name="status">Stato finale</param>
        private void CompleteProgress(string status)
        {
            lock (this.StateLock)
            {
                this.ProgressState.IsActive = false;
                this.ProgressState.CurrentStatus = status != null ? status : "";
                this.ProgressState.CurrentPercent = 100;
                this.ProgressState.CurrentIndeterminate = false;
                this.ProgressState.GlobalIndeterminate = false;

                if (this.ProgressState.Total > 0)
                {
                    this.ProgressState.Completed = this.ProgressState.Total;
                    this.ProgressState.GlobalPercent = 100;
                }
            }

            this.NotifyProgressChanged();
        }

        /// <summary>
        /// Aggiorna il progresso episodio usando substep strutturati del Core
        /// </summary>
        private void UpdateProgressFromPipelineStep(LogSection section, int percent, string status)
        {
            if (this._configurationPreparing) return;
            int mappedPercent = this.MapPipelineStepPercent(section, percent);

            if (!this.BusyState)
            {
                return;
            }

            this.UpdateCurrentProgress(mappedPercent, status);
        }

        /// <summary>
        /// Mappa percentuali locali dei servizi su una progressione episodio stabile
        /// </summary>
        private int MapPipelineStepPercent(LogSection section, int percent)
        {
            int clamped = this.ClampPercent(percent);
            int result = clamped;

            if (section == LogSection.Speed || section == LogSection.FrameSync || section == LogSection.Deep)
            {
                result = 5 + clamped * 85 / 100;
            }
            else if (section == LogSection.Conv)
            {
                result = 10 + clamped * 50 / 100;
            }
            else if (section == LogSection.Merge)
            {
                result = 60 + clamped * 40 / 100;
            }

            return this.ClampPercent(result);
        }

        /// <summary>
        /// Aggiorna solo la barra episodio mantenendo globale e contatori batch
        /// </summary>
        private void UpdateCurrentProgress(int currentPercent, string currentStatus)
        {
            int globalPercent;
            lock (this.StateLock)
            {
                if (!this.ProgressState.IsActive)
                {
                    return;
                }

                if (currentPercent < this.ProgressState.CurrentPercent)
                {
                    currentPercent = this.ProgressState.CurrentPercent;
                }

                this.ProgressState.CurrentPercent = this.ClampPercent(currentPercent);
                this.ProgressState.CurrentStatus = currentStatus != null ? currentStatus : "";
                this.ProgressState.CurrentIndeterminate = false;

                if (this.ProgressState.Total > 0)
                {
                    globalPercent = ((this.ProgressState.Completed * 100) + this.ProgressState.CurrentPercent) / this.ProgressState.Total;
                    this.ProgressState.GlobalPercent = this.ClampPercent(globalPercent);
                    this.ProgressState.GlobalIndeterminate = false;
                }
            }

            this.NotifyProgressChanged();
        }

        /// <summary>
        /// Limita una percentuale al range valido
        /// </summary>
        private int ClampPercent(int value)
        {
            if (value < 0)
            {
                return 0;
            }

            if (value > 100)
            {
                return 100;
            }

            return value;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Opzioni correnti
        /// </summary>
        public Options CurrentOptions
        {
            get
            {
                return this._options;
            }
        }

        #endregion
    }
}
