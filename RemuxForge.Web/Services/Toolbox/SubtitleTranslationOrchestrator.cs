using RemuxForge.Core.Ai;
using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using RemuxForge.Core.Toolbox.Common;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Card «Traduzione sottotitoli AI»: elenco dei lavori, passo Lavoro con i file preparati e il glossario caricato, analisi
    /// A1/A2 in background col glossario proposto, approvazione ed export del glossario, job di traduzione a blocchi con ripresa,
    /// archivio del lavoro, registri delle chiamate
    /// </summary>
    public sealed class SubtitleTranslationOrchestrator : ToolboxListOrchestratorBase<TranslationFileRecord>
    {
        #region Costanti

        /// <summary>
        /// Prefisso delle chiavi di testo della card
        /// </summary>
        private const string TEXT_PREFIX = "web.toolbox.subtitleTranslation";

        /// <summary>
        /// Estensione del file di «Esporta glossario»
        /// </summary>
        private const string GLOSSARY_EXTENSION = ".glossary.xlsx";

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Lavori su disco
        /// </summary>
        private readonly TranslationTaskStore _store;

        /// <summary>
        /// Job su disco
        /// </summary>
        private readonly TranslationJobStore _jobStore;

        /// <summary>
        /// Esporta e importa lavori
        /// </summary>
        private readonly TranslationTaskArchive _archive;

        /// <summary>
        /// Provider del modello, registrato o reale
        /// </summary>
        private readonly TranslationModelProviderFactory _providerFactory;

        /// <summary>
        /// Configurazione dell'accesso AI
        /// </summary>
        private readonly AiCredentialService _credentialService;

        /// <summary>
        /// Documenti preparati dei file del lavoro aperto, per identificativo
        /// </summary>
        private readonly Dictionary<string, SubtitleTranslationDocument> _documents;

        /// <summary>
        /// Registro delle chiamate del lavoro aperto
        /// </summary>
        private readonly List<TranslationCallRecord> _calls;

        /// <summary>
        /// Stati dei file del job del giro, per identificativo
        /// </summary>
        private readonly Dictionary<string, TranslationJobFileState> _jobFiles;

        /// <summary>
        /// Registro delle chiamate del job del giro
        /// </summary>
        private readonly List<TranslationCallRecord> _jobCalls;

        /// <summary>
        /// Lavoro aperto, null nell'elenco dei lavori
        /// </summary>
        private TranslationTask _task;

        /// <summary>
        /// Job del giro del lavoro aperto, null prima dell'avvio del giro
        /// </summary>
        private TranslationJob _job;

        /// <summary>
        /// Frase dell'attesa durante l'analisi
        /// </summary>
        private string _phrase;

        /// <summary>
        /// Riga secondaria dell'attesa durante l'analisi
        /// </summary>
        private string _detail;

        /// <summary>
        /// Chiamate al modello in corso, anche più di una coi file in parallelo
        /// </summary>
        private readonly Dictionary<TranslationModelRequest, LiveCall> _liveCalls;

        /// <summary>
        /// Chiamata in corso con l'evento più recente, null senza chiamate
        /// </summary>
        private LiveCall _liveLatest;

        /// <summary>
        /// Ultima stima della traduzione, valida finché il lavoro non cambia
        /// </summary>
        private TranslationEstimate _translationEstimate;

        /// <summary>
        /// Stato del lavoro a cui si riferisce la stima della traduzione
        /// </summary>
        private string _translationEstimateKey;

        /// <summary>
        /// True con la card aperta da un Project sull'impostazione della traduzione: il lavoro mostrato non è su disco e non si salva
        /// </summary>
        private bool _draft;

        /// <summary>
        /// Lavoro aperto prima che un Project ci caricasse la sua impostazione, vuoto se nessuno: si riapre all'uscita
        /// </summary>
        private string _taskBeforeProject;

        /// <summary>
        /// Byte del glossario caricato nell'impostazione del Project, null senza caricamento
        /// </summary>
        private byte[] _draftGlossary;

        #endregion

        #region Eventi

        /// <summary>
        /// Analisi conclusa o fermata: l'esito sta nell'analisi del lavoro
        /// </summary>
        public event Action<TranslationAnalysis> OnAnalysisFinished;

        /// <summary>
        /// L'accesso ha rifiutato la ricerca web e l'analisi prosegue senza
        /// </summary>
        public event Action OnWebSearchRejected;

        /// <summary>
        /// Una fase del giro è finita, o il giro si è fermato nella fase
        /// </summary>
        public event Action<TranslationPhaseResult> OnPhaseFinished;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="store">Lavori su disco</param>
        /// <param name="jobStore">Job su disco</param>
        /// <param name="providerFactory">Provider del modello</param>
        /// <param name="credentialService">Configurazione dell'accesso AI</param>
        public SubtitleTranslationOrchestrator(TranslationTaskStore store, TranslationJobStore jobStore, TranslationModelProviderFactory providerFactory, AiCredentialService credentialService) :
            base(TEXT_PREFIX)
        {
            this._store = store;
            this._jobStore = jobStore;
            this._archive = new TranslationTaskArchive(store, jobStore, AppSettingsService.Instance.ConfigFolder);
            this._jobFiles = new Dictionary<string, TranslationJobFileState>(StringComparer.Ordinal);
            this._jobCalls = new List<TranslationCallRecord>();
            this._job = null;
            this._providerFactory = providerFactory;
            this._credentialService = credentialService;
            this._documents = new Dictionary<string, SubtitleTranslationDocument>(StringComparer.Ordinal);
            this._calls = new List<TranslationCallRecord>();
            this._task = null;
            this._phrase = "";
            this._detail = "";
            this._liveCalls = new Dictionary<TranslationModelRequest, LiveCall>();
            this._liveLatest = null;
            this._translationEstimate = null;
            this._translationEstimateKey = "";
            this._draft = false;
            this._taskBeforeProject = "";
            this._draftGlossary = null;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Elenca i lavori salvati, dal più recente; un'analisi rimasta in corso da una chiusura dell'app diventa fermata, tranne
        /// quella del lavoro aperto, che vive in memoria
        /// </summary>
        /// <returns>Lavori</returns>
        public List<TranslationTask> ListTasks()
        {
            List<TranslationTask> tasks = this._store.List();
            lock (this.StateLock)
            {
                foreach (TranslationTask task in tasks)
                {
                    if (this._task == null || this._task.Id != task.Id)
                        this.StopStaleAnalysis(task);
                }
            }

            return tasks;
        }

        /// <summary>
        /// Apre un lavoro nuovo, salvato alla prima modifica, con modello e livello predefiniti per tutti i passi
        /// </summary>
        public void NewTask()
        {
            lock (this.StateLock)
            {
                if (this.IsBusy)
                    return;

                this.Records.Clear();
                this._documents.Clear();
                this._calls.Clear();
                this.ClearJob();
                this.EndDraft();
                TranslationTaskSettings defaults = new TranslationTaskSettings();
                this._task = this._store.Create();
                this._task.Models = defaults.Models;
                this._task.ReasoningEfforts = defaults.ReasoningEfforts;
            }

            this.AppendLog(AppText.T(TEXT_PREFIX + ".taskCreated"));
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Apre un lavoro salvato e ne prepara i file, con la tabella degli stili allineata ai file prima dell'analisi; un'analisi
        /// rimasta in corso da una chiusura dell'app diventa fermata, e
        /// un file bloccato dall'analisi che è cambiato sul disco resta rifiutato col motivo. Col job si leggono gli stati dei file e
        /// il registro, e un file da tradurre col sorgente mancante o cambiato diventa bloccato
        /// </summary>
        /// <param name="id">Identificativo del lavoro</param>
        public void OpenTask(string id)
        {
            TranslationTask task = this._store.Load(id);
            List<TranslationCallRecord> calls = this._store.ReadCalls(id);
            TranslationJob job = this.LoadJob(task);
            Dictionary<string, TranslationJobFileState> jobFiles = new Dictionary<string, TranslationJobFileState>(StringComparer.Ordinal);
            List<TranslationCallRecord> jobCalls = new List<TranslationCallRecord>();
            if (job != null)
            {
                foreach (string fileId in job.FileIds)
                    jobFiles[fileId] = this._jobStore.LoadFile(job.Id, fileId);
                jobCalls = this._jobStore.ReadCalls(job.Id);
            }

            // I file si leggono prima del lock, sul lavoro appena letto da disco
            Dictionary<string, SubtitleTranslationDocument> documents = new Dictionary<string, SubtitleTranslationDocument>(StringComparer.Ordinal);
            foreach (TranslationTaskFile file in task.Files)
            {
                SubtitleTranslationDocument document = TranslationFilePreparer.Prepare(file, task.Styles, task.Stretches, task.Analysis != null);
                if (document != null)
                    documents[file.Id] = document;
            }

            lock (this.StateLock)
            {
                if (this.IsBusy)
                    return;

                this.StopStaleAnalysis(task);
                this.Records.Clear();
                this._documents.Clear();
                this._calls.Clear();
                this._calls.AddRange(calls);
                this.ClearJob();
                this.EndDraft();
                this._task = task;
                this._job = job;
                foreach (KeyValuePair<string, TranslationJobFileState> state in jobFiles)
                    this._jobFiles[state.Key] = state.Value;
                this._jobCalls.AddRange(jobCalls);

                foreach (TranslationTaskFile file in task.Files)
                    this.Records.Add(new TranslationFileRecord(file));
                foreach (KeyValuePair<string, SubtitleTranslationDocument> document in documents)
                    this._documents[document.Key] = document.Value;
                if (this.SyncStyles())
                    this._store.Save(task);
                if (job != null)
                {
                    // Una chiusura brusca fra il salvataggio dell'ultimo file e quello del job lascia in pausa un job già concluso
                    if (job.Status == TranslationJobStatus.Paused && this.FinishCompletedTranslation())
                    {
                        this._jobStore.Save(job);
                        this._store.Save(task);
                    }
                    this.BlockChangedSources();
                }
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".taskOpened", DisplayLabel(task)));
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Torna all'elenco dei lavori
        /// </summary>
        public void CloseTask()
        {
            lock (this.StateLock)
            {
                if (this.IsBusy)
                    return;

                this.Records.Clear();
                this._documents.Clear();
                this._calls.Clear();
                this.ClearJob();
                this.EndDraft();
                this._task = null;
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Carica nella card l'impostazione della traduzione di un Project, al passo Lavoro e senza aprire né creare lavori: il lavoro
        /// mostrato vive solo in memoria, con i sottotitoli che l'estrazione scriverà come file. Il lavoro aperto prima si riapre all'uscita
        /// </summary>
        /// <param name="settings">Impostazione salvata nel Project, null per una nuova</param>
        /// <param name="plannedFiles">Sottotitoli che l'estrazione della corsia scriverà</param>
        /// <param name="logLine">Riga di log</param>
        public void LoadProjectSettings(TranslationTaskSettings settings, List<string> plannedFiles, string logLine)
        {
            TranslationTaskSettings saved = settings ?? new TranslationTaskSettings();
            lock (this.StateLock)
            {
                if (this.IsBusy)
                    return;
                if (!this._draft)
                    this._taskBeforeProject = this._task?.Id ?? "";
                this.Records.Clear();
                this._documents.Clear();
                this._calls.Clear();
                this.ClearJob();
                this._task = this._store.Create();
                this._task.Name = saved.Name;
                this._task.SourceLanguage = saved.SourceLanguage;
                this._task.TargetLanguage = saved.TargetLanguage;
                this._task.Context = saved.Context;
                this._task.Options.ReviewMode = saved.ReviewMode;
                this._task.Options.MaxParallelFiles = saved.MaxParallelFiles;
                this._task.Models = saved.Models;
                this._task.ReasoningEfforts = saved.ReasoningEfforts;
                this._draft = true;
                this._draftGlossary = null;
                // I file non esistono ancora: la riga ha formato e codifica, battute ed escluse arrivano con il lavoro vero
                foreach (string path in plannedFiles)
                {
                    TranslationFileRecord record = this.CreateRecord(path, 0);
                    if (saved.FileEncodings.TryGetValue(path, out string encoding))
                        record.File.Encoding = encoding;
                    this.Records.Add(record);
                }
            }

            if (saved.GlossaryContent != null)
                this.ImportGlossary(saved.GlossaryFileName, saved.GlossaryContent);
            this.AppendLog(logLine);
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Esce dall'impostazione del Project: torna il lavoro aperto prima, o l'elenco dei lavori
        /// </summary>
        public void LeaveProjectSettings()
        {
            string previous;
            lock (this.StateLock)
            {
                if (!this._draft || this.IsBusy)
                    return;
                previous = this._taskBeforeProject;
                this.Records.Clear();
                this._documents.Clear();
                this.EndDraft();
                this._task = null;
            }

            if (previous.Length > 0 && this._store.List().Exists(task => task.Id == previous))
                this.OpenTask(previous);
            else
                this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Impostazione mostrata dalla card aperta da un Project: campi del lavoro, modelli, glossario caricato e codifiche per file
        /// </summary>
        /// <returns>Impostazione, null fuori dal Project</returns>
        public TranslationTaskSettings GetSettings()
        {
            lock (this.StateLock)
            {
                if (!this._draft)
                    return null;
                TranslationTaskSettings settings = new TranslationTaskSettings
                {
                    Name = this._task.Name,
                    SourceLanguage = this._task.SourceLanguage,
                    TargetLanguage = this._task.TargetLanguage,
                    Context = this._task.Context,
                    ReviewMode = this._task.Options.ReviewMode,
                    Models = this._task.Models,
                    ReasoningEfforts = this._task.ReasoningEfforts,
                    MaxParallelFiles = this._task.Options.MaxParallelFiles,
                    GlossaryFileName = this._task.ImportedGlossary?.FileName ?? "",
                    GlossaryContent = this._task.ImportedGlossary != null ? this._draftGlossary : null
                };
                foreach (TranslationFileRecord record in this.Records)
                {
                    if (record.File.Encoding != SubtitleTranslationDocument.DEFAULT_ENCODING)
                        settings.FileEncodings[record.InputPath] = record.File.Encoding;
                }
                return settings;
            }
        }

        /// <summary>
        /// Cancella il lavoro di un Project insieme al Project: lo chiude se è aperto, poi toglie lavoro e job dal disco
        /// </summary>
        /// <param name="taskId">Lavoro</param>
        /// <param name="projectId">Project proprietario</param>
        /// <returns>True se il lavoro non c'è più</returns>
        public bool DeleteOwnedTask(string taskId, string projectId)
        {
            TranslationTask task = this._store.List().Find(item => item.Id == taskId);
            if (task == null)
                return true;
            if (task.Owner == null || task.Owner.Id != projectId)
                return false;
            if (this.CurrentTask?.Id == taskId)
                this.CloseTask();

            lock (this.StateLock)
            {
                if (this.IsBusy || (this._task != null && this._task.Id == taskId))
                    return false;
                if (!string.IsNullOrEmpty(task.JobId))
                    this._jobStore.Delete(task.JobId);
                this._jobStore.DeleteOfTask(task.Id);
                this._store.Delete(task.Id);
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".taskDeleted", DisplayName(task)));
            this.NotifyRecordsChanged();
            return true;
        }

        /// <summary>
        /// Crea e apre un lavoro da un'impostazione salvata, coi file e il proprietario, con gli stessi passi della card: lavoro
        /// nuovo, nome, lingue e contesto, revisione AI, modelli, file con le loro codifiche, glossario caricato. Il proprietario
        /// arriva per ultimo, a elenco completo: da lì l'elenco dei file non cambia più
        /// </summary>
        /// <param name="settings">Impostazione del lavoro</param>
        /// <param name="files">Sottotitoli sorgente</param>
        /// <param name="owner">Project che crea il lavoro</param>
        /// <param name="glossary">Esito del caricamento del glossario dell'impostazione, null senza glossario</param>
        /// <returns>Lavoro creato e aperto, null con la card occupata</returns>
        public TranslationTask CreateTask(TranslationTaskSettings settings, IEnumerable<string> files, TranslationTaskOwner owner, out GlossaryImportResult glossary)
        {
            glossary = null;
            this.NewTask();

            TranslationTask task;
            lock (this.StateLock)
            {
                task = this._task;
                if (this.IsBusy || task == null || task.Files.Count > 0 || task.Owner != null)
                    return null;
            }

            this.SetTaskData(settings.Name, settings.SourceLanguage, settings.TargetLanguage, settings.Context);
            this.SetReviewMode(settings.ReviewMode);
            this.SetModels(settings.Models, settings.ReasoningEfforts, settings.MaxParallelFiles);
            this.AddFiles(files);
            foreach (TranslationFileRecord record in this.GetRecords())
            {
                string encoding;
                if (settings.FileEncodings.TryGetValue(record.InputPath, out encoding))
                    this.SetEncoding(record, encoding);
            }
            if (settings.GlossaryContent != null)
                glossary = this.ImportGlossary(settings.GlossaryFileName, settings.GlossaryContent);

            lock (this.StateLock)
            {
                if (!ReferenceEquals(this._task, task))
                    return null;

                task.Owner = owner;
                this._store.Save(task);
            }

            this.NotifyRecordsChanged();
            return task;
        }

        /// <summary>
        /// Cancella un lavoro con tutto il suo stato su disco; mai con la card occupata, il lavoro aperto o un lavoro di un Project
        /// </summary>
        /// <param name="task">Lavoro dell'elenco</param>
        /// <returns>True se il lavoro è cancellato</returns>
        public bool DeleteTask(TranslationTask task)
        {
            lock (this.StateLock)
            {
                if (this.IsBusy || task.Owner != null || (this._task != null && this._task.Id == task.Id))
                    return false;

                if (!string.IsNullOrEmpty(task.JobId))
                    this._jobStore.Delete(task.JobId);
                this._jobStore.DeleteOfTask(task.Id);
                this._store.Delete(task.Id);
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".taskDeleted", DisplayName(task)));
            this.NotifyRecordsChanged();
            return true;
        }

        /// <summary>
        /// Cambia nome, lingue e contesto del lavoro; le lingue si bloccano con l'analisi
        /// </summary>
        /// <param name="name">Nome</param>
        /// <param name="sourceLanguage">Lingua d'origine ISO 639-2</param>
        /// <param name="targetLanguage">Lingua d'arrivo ISO 639-2</param>
        /// <param name="context">Campo serie/contesto</param>
        public void SetTaskData(string name, string sourceLanguage, string targetLanguage, string context)
        {
            lock (this.StateLock)
            {
                if (this._task == null || this.IsBusy)
                    return;

                bool locked = this._task.Analysis != null || this._task.Glossary != null;
                this._task.Name = (name ?? "").Trim();
                this._task.Context = context ?? "";
                if (!locked)
                {
                    this._task.SourceLanguage = sourceLanguage ?? "";
                    this._task.TargetLanguage = targetLanguage ?? "";
                }

                this.SaveTask();
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Cambia la modalità della revisione AI, fino all'avvio del giro
        /// </summary>
        /// <param name="mode">Nessuna o completa</param>
        public void SetReviewMode(TranslationReviewMode mode)
        {
            lock (this.StateLock)
            {
                if (this._task == null || this.IsBusy || this._job != null)
                    return;

                this._task.Options.ReviewMode = mode;
                this.SaveTask();
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Cambia la codifica di un file non UTF-8 e lo prepara di nuovo
        /// </summary>
        /// <param name="record">Riga del file</param>
        /// <param name="encoding">Codifica scelta</param>
        public void SetEncoding(TranslationFileRecord record, string encoding)
        {
            lock (this.StateLock)
            {
                if (this._task == null || this.IsBusy || this.FilesLocked)
                    return;

                record.File.Encoding = string.IsNullOrEmpty(encoding) ? SubtitleTranslationDocument.DEFAULT_ENCODING : encoding;
                // Il sottotitolo dell'impostazione di un Project non esiste ancora: si prepara quando nasce il lavoro
                if (!this._draft)
                {
                    this.PrepareFile(record.File);
                    this.SyncStyles();
                }
                this.SaveTask();
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".encodingChanged", Path.GetFileName(record.InputPath), record.File.Encoding));
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Salva modelli e livelli di ragionamento dei passi e i file tradotti in parallelo. Col job i modelli e i livelli di
        /// traduzione e revisione restano quelli congelati nel job e non cambiano; l'analisi e i file in parallelo sì.
        /// Il log riporta i modelli solo quando uno cambia, con quelli che il giro usa davvero
        /// </summary>
        /// <param name="models">Modello per passo</param>
        /// <param name="efforts">Livello per passo</param>
        /// <param name="parallelFiles">File in parallelo, da TranslationTaskOptions.MIN_PARALLEL_FILES a MAX_PARALLEL_FILES</param>
        public void SetModels(TranslationPhaseModels models, TranslationPhaseModels efforts, int parallelFiles)
        {
            TranslationPhaseModels used;
            bool changed;
            lock (this.StateLock)
            {
                if (this._task == null || this.IsBusy || parallelFiles < TranslationTaskOptions.MIN_PARALLEL_FILES || parallelFiles > TranslationTaskOptions.MAX_PARALLEL_FILES)
                    return;

                if (this._job != null)
                {
                    TranslationPhaseModels current = this._task.Models;
                    TranslationPhaseModels currentEfforts = this._task.ReasoningEfforts;
                    models = new TranslationPhaseModels { Analysis = models.Analysis, Translation = current.Translation, Review = current.Review };
                    efforts = new TranslationPhaseModels { Analysis = efforts.Analysis, Translation = currentEfforts.Translation, Review = currentEfforts.Review };
                }

                TranslationPhaseModels savedModels = this._task.Models;
                TranslationPhaseModels savedEfforts = this._task.ReasoningEfforts;
                changed = models.Analysis != savedModels.Analysis || models.Translation != savedModels.Translation || models.Review != savedModels.Review ||
                    efforts.Analysis != savedEfforts.Analysis || efforts.Translation != savedEfforts.Translation || efforts.Review != savedEfforts.Review;
                used = this._job == null ? models
                    : new TranslationPhaseModels { Analysis = models.Analysis, Translation = this._job.Models.Translation, Review = this._job.Models.Review };
                this._task.Models = models;
                this._task.ReasoningEfforts = efforts;
                this._task.Options.MaxParallelFiles = parallelFiles;
                this.SaveTask();
            }

            if (changed)
                this.AppendLog(AppText.F(TEXT_PREFIX + ".modelsChanged", used.Analysis, used.Translation, used.Review));
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Avvia l'analisi, o la riprende dalle chiamate mancanti dopo una fermata o un errore; senza il modello dell'analisi non
        /// parte. L'esito arriva con OnAnalysisFinished
        /// </summary>
        /// <returns>Motivo per cui l'analisi non parte, null se è partita</returns>
        public TranslationRefusal StartAnalysis()
        {
            lock (this.StateLock)
            {
                if (this._task != null && string.IsNullOrEmpty(this._task.Models.Analysis))
                    return ModelMissing("analysis");
                if (!this.CanStartAnalysis || !this.TryRunExclusive(() => this.AnalyzeAsync().GetAwaiter().GetResult()))
                    return TranslationRefusal.NotAllowed();
            }

            return null;
        }

        /// <summary>
        /// Carica un glossario .xlsx come già deciso: sostituisce quello caricato prima e, con un'analisi conclusa, rifà la fusione
        /// senza chiamate sulle proposte dell'analisi, comprese quelle scartate dal caricamento precedente
        /// </summary>
        /// <param name="path">File .xlsx</param>
        /// <returns>Esito della lettura</returns>
        public GlossaryImportResult ImportGlossary(string path)
        {
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException))
                    throw;
                return new GlossaryImportResult().Fail(GlossaryFile.FILE_INVALID, "", ex.Message);
            }

            return this.ImportGlossary(Path.GetFileName(path), bytes);
        }

        /// <summary>
        /// Carica un glossario .xlsx dai suoi byte, come Importa glossario
        /// </summary>
        /// <param name="name">Nome del file senza percorso</param>
        /// <param name="bytes">Byte del file</param>
        /// <returns>Esito della lettura</returns>
        private GlossaryImportResult ImportGlossary(string name, byte[] bytes)
        {
            GlossaryImportResult result;
            int discarded = 0;

            lock (this.StateLock)
            {
                if (this._task == null || this.IsBusy || !this.CanImportGlossary)
                    return new GlossaryImportResult();

                result = GlossaryFile.Import(bytes, this._task.SourceLanguage, this._task.TargetLanguage);
                if (result.Glossary == null)
                    return result;

                GlossaryBuilder builder = new GlossaryBuilder(this._task.SourceLanguage, this._task.TargetLanguage);
                Glossary next = result.Glossary;
                if (this._task.Glossary != null && this._task.Analysis != null && this._task.Analysis.Status == TranslationAnalysisStatus.Completed)
                {
                    Glossary restored = builder.RestoreProposals(this._task.Glossary, this._task.Analysis.DiscardedForImport);
                    this._task.Analysis.DiscardedForImport = new List<GlossaryDiscard>();
                    next = builder.ReplaceImported(result.Glossary, restored, this._task.Analysis.DiscardedForImport);
                    discarded = this._task.Analysis.CountDiscardedEntries();
                }

                next.SourceLanguage = this._task.SourceLanguage;
                next.TargetLanguage = this._task.TargetLanguage;
                next.Revision = this._task.Glossary != null ? this._task.Glossary.Revision : 0;
                next.Status = GlossaryStatus.Draft;
                builder.SetEpisodes(next, this.GetEpisodes(), this.KindsSettled);
                this._task.Glossary = next;
                this._task.ImportedGlossary = new ImportedGlossaryInfo
                {
                    FileName = name,
                    Sha256 = TranslationFilePreparer.ComputeSha256(bytes),
                    ImportedAt = DateTimeOffset.Now,
                    TermCount = result.Glossary.Terms.FindAll(t => t.Origin == GlossaryOrigin.Import).Count,
                    CharacterCount = result.Glossary.Characters.FindAll(c => c.Origin == GlossaryOrigin.Import).Count,
                    AddressingCount = result.Glossary.Addressing.FindAll(a => a.Origin == GlossaryOrigin.Import).Count
                };
                this._draftGlossary = this._draft ? bytes : null;
                this.SaveTask();
            }

            if (discarded > 0)
                this.AppendLog(AppText.Count(TEXT_PREFIX + ".discardedForImport", discarded));
            this.AppendLog(AppText.F(TEXT_PREFIX + ".glossaryImported", name, this._task.ImportedGlossary.TermCount, this._task.ImportedGlossary.CharacterCount));
            this.NotifyRecordsChanged();
            return result;
        }

        /// <summary>
        /// Toglie dal glossario del lavoro le voci caricate. Senza analisi conclusa il glossario era solo quello caricato e se ne
        /// va con i suoi testi; con l'analisi conclusa tornano le proposte e i testi che il caricamento aveva scartato
        /// </summary>
        public void RemoveImportedGlossary()
        {
            lock (this.StateLock)
            {
                if (this._task == null || this.IsBusy || this._task.ImportedGlossary == null || !this.CanImportGlossary)
                    return;

                if (this._task.Analysis == null || this._task.Analysis.Status != TranslationAnalysisStatus.Completed)
                {
                    this._task.Glossary = null;
                }
                else
                {
                    GlossaryBuilder builder = new GlossaryBuilder(this._task.SourceLanguage, this._task.TargetLanguage);
                    Glossary restored = builder.RestoreProposals(this._task.Glossary, this._task.Analysis.DiscardedForImport);
                    restored.Status = GlossaryStatus.Draft;
                    builder.SetEpisodes(restored, this.GetEpisodes(), this.KindsSettled);
                    this._task.Glossary = restored;
                    this._task.Analysis.DiscardedForImport = new List<GlossaryDiscard>();
                }

                this._task.ImportedGlossary = null;
                this.SaveTask();
            }

            this.AppendLog(AppText.T(TEXT_PREFIX + ".glossaryRemoved"));
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Salva le modifiche fatte al glossario dalla pagina; un glossario approvato torna in bozza e le voci rimaste senza le
        /// maiuscole esatte le prendono dalle battute. Dopo l'avvio del giro il glossario resta com'è, salvo nella pausa della
        /// traduzione
        /// </summary>
        /// <param name="change">Modifica, eseguita sotto il lock dello stato</param>
        public void ChangeGlossary(Action<Glossary> change)
        {
            lock (this.StateLock)
            {
                if (this._task == null || this._task.Glossary == null || this.IsBusy || this.GlossaryLocked)
                    return;

                change(this._task.Glossary);
                this._task.Glossary.Status = GlossaryStatus.Draft;
                new GlossaryBuilder(this._task.SourceLanguage, this._task.TargetLanguage).SetEpisodes(this._task.Glossary, this.GetEpisodes(), this.KindsSettled);
                this.SaveTask();
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Approva il glossario e abilita il passo Traduzione, senza avviare il giro: lo avvia StartJob. Un glossario già approvato
        /// senza job, rimasto da una chiusura dell'app o da un avvio non riuscito, resta com'è. Nella pausa della traduzione il
        /// glossario cambiato passa al job e le battute tradotte coi termini cambiati tornano da fare. Senza il modello della
        /// traduzione, quello della revisione se la modalità lo usa o l'accesso configurato il glossario non si approva. Gli stati
        /// dei file si salvano prima del job e il lavoro per ultimo: dopo una chiusura brusca il glossario resta da approvare e
        /// l'approvazione si rifà
        /// </summary>
        /// <returns>Motivo per cui il glossario non si approva, null se è approvato</returns>
        public TranslationRefusal ApproveGlossary()
        {
            bool approved = false;
            int? reopened = null;
            lock (this.StateLock)
            {
                if (!this.CanApprove)
                    return TranslationRefusal.NotAllowed();
                TranslationRefusal refusal = this.CheckModel(TranslationJobPhase.Translation) ?? this.CheckModel(TranslationJobPhase.Review);
                if (refusal != null)
                    return refusal;
                if (!this.IsAccessConfigured)
                    return new TranslationRefusal(AppText.T(TEXT_PREFIX + ".notifyTranslationFailed"), AppText.T("ai.error.notConfigured"));

                Glossary glossary = this._task.Glossary;
                if (glossary.Status == GlossaryStatus.Draft)
                {
                    glossary.Status = GlossaryStatus.Approved;
                    glossary.Revision++;
                    glossary.ApprovedAt = DateTimeOffset.Now;
                    if (this._task.ReachedStep < TranslationTaskStep.Translation)
                        this._task.ReachedStep = TranslationTaskStep.Translation;
                    if (this._job != null)
                    {
                        reopened = TranslationRunner.Reopen(this._job, this._jobFiles.Values, glossary);
                        this._job.Glossary = ConfigJsonFile.Clone(glossary);
                        foreach (string fileId in this._job.FileIds)
                            this._jobStore.SaveFile(this._job.Id, this._jobFiles[fileId]);
                        this._jobStore.Save(this._job);
                    }
                    this.SaveTask();
                    approved = true;
                }
            }

            if (approved)
            {
                this.AppendLog(AppText.F(TEXT_PREFIX + ".glossaryApproved", this._task.Glossary.Revision));
                if (reopened.HasValue)
                    this.AppendLog(AppText.Count(TEXT_PREFIX + ".glossaryReopened", reopened.Value));
                this.NotifyRecordsChanged();
            }
            return null;
        }

        /// <summary>
        /// Scrive il glossario corrente in un file .xlsx nella cartella scelta, senza sovrascrivere: la copia si prende sotto il
        /// lock, la scrittura del file sta fuori
        /// </summary>
        /// <param name="folder">Cartella di destinazione</param>
        /// <returns>File scritto</returns>
        public string ExportGlossary(string folder)
        {
            Glossary glossary;
            string name;

            lock (this.StateLock)
            {
                if (this._task == null || this._task.Glossary == null)
                    return "";

                glossary = ConfigJsonFile.Clone(this._task.Glossary);
                name = DisplayName(this._task);
            }

            string path = new OutputPathAllocator(new string[0]).Reserve(Path.Combine(folder, TranslationTaskArchive.ToFileName(name) + GLOSSARY_EXTENSION));
            using (StagedOutputFile staged = new StagedOutputFile(path))
            {
                GlossaryFile.Export(glossary, staged.TempPath);
                staged.Commit();
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".glossaryExported", path));
            return path;
        }

        /// <summary>
        /// Testata del job del giro di un lavoro; un job lasciato da una chiusura dell'app torna in uno stato da cui il giro
        /// prosegue, tranne quello che la card sta traducendo. Un job illeggibile o di una versione più recente dà l'eccezione col
        /// motivo
        /// </summary>
        /// <param name="task">Lavoro</param>
        /// <returns>Job, null senza job</returns>
        public TranslationJob LoadJob(TranslationTask task)
        {
            if (string.IsNullOrEmpty(task.JobId))
                return null;

            lock (this.StateLock)
            {
                if (this._job != null && this._job.Id == task.JobId)
                    return this._job;
            }

            TranslationJob job = this._jobStore.Load(task.JobId);
            lock (this.StateLock)
            {
                if (!this.IsBusy && job.RecoverAfterCrash())
                    this._jobStore.Save(job);
            }

            return job;
        }

        /// <summary>
        /// True se un job dell'elenco ha file non conclusi, bloccati compresi: la ripresa ricontrolla i sorgenti. Dagli stati dei file
        /// salvati; uno stato illeggibile dà l'eccezione col motivo
        /// </summary>
        /// <param name="job">Job del giro di un lavoro dell'elenco</param>
        /// <returns>True se resta lavoro che «Riprendi» può fare</returns>
        public bool HasFilesToTranslate(TranslationJob job)
        {
            foreach (string fileId in job.FileIds)
            {
                TranslationFileStatus status = this._jobStore.LoadFile(job.Id, fileId).TranslationStatus;
                if (status != TranslationFileStatus.Completed)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Avvia il giro col glossario approvato congelato nel job e la modalità della revisione AI, o lo riprende nella fase in
        /// cui si è fermato: traduzione dal primo blocco da fare, revisione dai blocchi da rivedere.
        /// La ripresa ricontrolla i sorgenti, letti fuori dal lock su copie dei file, e una traduzione coi soli file bloccati non parte
        /// e chiude subito la fase. Senza il modello della fase non parte. L'esito arriva con OnPhaseFinished
        /// </summary>
        /// <returns>Motivo per cui il giro non parte, null se è partito o se la fase si è chiusa sui file bloccati</returns>
        public TranslationRefusal StartJob()
        {
            TranslationJob blocked = null;
            TranslationTask task;
            TranslationJob job;
            IReadOnlyList<TranslationTaskStyle> styles;
            IReadOnlyList<TranslationTaskStretch> stretches;
            Dictionary<string, TranslationTaskFile> copies = new Dictionary<string, TranslationTaskFile>(StringComparer.Ordinal);
            lock (this.StateLock)
            {
                if (!this.CanStartJob)
                    return TranslationRefusal.NotAllowed();
                TranslationRefusal refusal = this.CheckModel(this._job != null ? this._job.Phase : TranslationJobPhase.Translation);
                if (refusal != null)
                    return refusal;

                task = this._task;
                job = this._job;
                styles = this._task.Styles;
                stretches = this._task.Stretches;
                if (job != null)
                {
                    foreach (string fileId in job.FileIds)
                        copies[fileId] = ConfigJsonFile.Clone(this._task.Files.Find(f => f.Id == fileId));
                }
            }

            Dictionary<string, SubtitleTranslationDocument> documents = new Dictionary<string, SubtitleTranslationDocument>(StringComparer.Ordinal);
            foreach (TranslationTaskFile copy in copies.Values)
            {
                SubtitleTranslationDocument document = TranslationFilePreparer.Prepare(copy, styles, stretches, true);
                if (document != null)
                    documents[copy.Id] = document;
            }

            lock (this.StateLock)
            {
                // Fra le due prese del lock un'altra scheda può aver avviato o cambiato il giro
                if (!this.CanStartJob || !ReferenceEquals(this._task, task) || !ReferenceEquals(this._job, job))
                    return TranslationRefusal.NotAllowed();

                if (this._job == null)
                {
                    this.CreateJob();
                }
                else
                {
                    foreach (string fileId in this._job.FileIds)
                    {
                        TranslationTaskFile copy;
                        SubtitleTranslationDocument document;
                        TranslationTaskFile file = this._task.Files.Find(f => f.Id == fileId);

                        // Un file ricominciato nel frattempo ha già il documento del sorgente nuovo
                        if (!copies.TryGetValue(fileId, out copy) || file.SourceSha256 != copy.SourceSha256)
                            continue;

                        file.RejectedReason = copy.RejectedReason;
                        if (documents.TryGetValue(fileId, out document))
                        {
                            this._documents[fileId] = document;
                        }
                        else
                        {
                            this._documents.Remove(fileId);
                        }
                    }
                    this.BlockChangedSources();
                    if (this._job.Phase == TranslationJobPhase.Translation && !this._job.FileIds.Exists(id =>
                        this._jobFiles[id].TranslationStatus != TranslationFileStatus.Completed && this._jobFiles[id].TranslationStatus != TranslationFileStatus.Blocked))
                        blocked = this._job;
                }

                if (blocked == null && !this.TryRunExclusive(() => this.RunJobAsync().GetAwaiter().GetResult()))
                    return TranslationRefusal.NotAllowed();
            }

            if (blocked != null)
            {
                this.NotifyRecordsChanged();
                this.OnPhaseFinished?.Invoke(new TranslationPhaseResult { Job = blocked, Phase = TranslationJobPhase.Translation });
            }
            return null;
        }

        /// <summary>
        /// Ricomincia da capo un file bloccato dal sorgente cambiato, finché il giro è nella traduzione: scarta il suo stato, lo
        /// riprepara e ricalcola l'hash. Il job si salva prima dello stato: dopo una chiusura brusca fra i due il file resta bloccato
        /// e si ricomincia di nuovo
        /// </summary>
        /// <param name="fileId">File del job</param>
        public void RestartFile(string fileId)
        {
            string name;
            lock (this.StateLock)
            {
                TranslationJobFileState state;
                if (this._task == null || this._job == null || this.IsBusy || this._job.Phase != TranslationJobPhase.Translation || !this._jobFiles.TryGetValue(fileId, out state) ||
                    state.TranslationStatus != TranslationFileStatus.Blocked || state.BlockedReason != TranslationFilePreparer.REJECTION_SOURCE_CHANGED)
                    return;

                TranslationTaskFile file = this._task.Files.Find(f => f.Id == fileId);
                SubtitleTranslationDocument document = TranslationFilePreparer.Prepare(file, this._task.Styles, this._task.Stretches, false);
                if (document == null)
                {
                    state.BlockedReason = file.RejectedReason;
                    this._jobStore.SaveFile(this._job.Id, state);
                    return;
                }

                this._documents[fileId] = document;
                state = TranslationRunner.RestartFile(this._job, file, document);
                this._jobFiles[fileId] = state;
                this._jobStore.Save(this._job);
                this._jobStore.SaveFile(this._job.Id, state);
                this.SaveTask();
                name = Path.GetFileName(file.Path);
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".fileRestarted", name));
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Toglie dal job un file bloccato, mai l'ultimo; con tutti gli altri file conclusi la traduzione è finita e il giro
        /// riparte con la revisione AI. Le tratte di cui il file aveva la prima occorrenza passano agli altri file con la revisione
        /// che resta da fare. Il job si salva senza il file prima che il suo stato si cancelli: una chiusura brusca lascia al più
        /// uno stato che nessuno legge
        /// </summary>
        /// <param name="fileId">File del job</param>
        public void ExcludeFile(string fileId)
        {
            string name;
            bool review = false;
            lock (this.StateLock)
            {
                TranslationJobFileState state;
                if (this._task == null || this._job == null || this.IsBusy || this._job.FileIds.Count < 2 || !this._jobFiles.TryGetValue(fileId, out state) ||
                    state.TranslationStatus != TranslationFileStatus.Blocked || this._task.Glossary.Status != GlossaryStatus.Approved)
                    return;

                // Il file che prende un blocco da fare riporta il giro alla revisione AI, e la revisione dell'utente va approvata di
                // nuovo. Gli stati dei file si salvano prima del job
                TranslationJobPhase phase = this._job.Phase;
                foreach (TranslationJobFileState master in TranslationReviewer.RemoveFile(this._job, this._jobFiles, state))
                    this._jobStore.SaveFile(this._job.Id, master);
                if (phase == TranslationJobPhase.UserReview && this._job.Phase == TranslationJobPhase.Review)
                {
                    if (this._task.ReachedStep > TranslationTaskStep.Review)
                        this._task.ReachedStep = TranslationTaskStep.Review;
                    review = true;
                }
                if (this.FinishCompletedTranslation())
                    review = true;
                this._jobStore.Save(this._job);
                this.SaveTask();
                this._jobStore.DeleteFile(this._job.Id, fileId);
                name = Path.GetFileName(this._task.Files.Find(f => f.Id == fileId).Path);
            }

            this.AppendLog(AppText.F(TEXT_PREFIX + ".fileExcluded", name));
            this.NotifyRecordsChanged();
            if (review)
                this.StartJob();
        }

        /// <summary>
        /// Righe della griglia della revisione di un file: tempi, originale, traduzione, stato e avvisi di ogni battuta da tradurre
        /// </summary>
        /// <param name="fileId">File del job</param>
        /// <returns>Righe in ordine di tempo, vuote senza job o senza il documento del file</returns>
        public List<TranslationReviewRow> GetReviewRows(string fileId)
        {
            List<TranslationReviewRow> rows = new List<TranslationReviewRow>();
            lock (this.StateLock)
            {
                TranslationJobFileState state;
                SubtitleTranslationDocument document;
                if (this._job == null || fileId == null || !this._jobFiles.TryGetValue(fileId, out state) || !this._documents.TryGetValue(fileId, out document))
                    return rows;

                Dictionary<int, TranslatedCueState> translations = new Dictionary<int, TranslatedCueState>();
                foreach (TranslatedCueState translation in state.Translations)
                    translations[translation.Id] = translation;
                Dictionary<int, SharedStretch> shared = SharedStretch.MapFile(this._job.SharedStretches, fileId);

                List<SubtitleCue> timed = new List<SubtitleCue>(document.Cues);
                timed.Sort(SubtitleCue.CompareByTime);
                foreach (SubtitleCue cue in timed)
                {
                    if (!cue.Id.HasValue)
                        continue;

                    TranslatedCueState translation;
                    translations.TryGetValue(cue.Id.Value, out translation);
                    SharedStretch stretch;
                    TranslationReviewRow row = new TranslationReviewRow();
                    row.Id = cue.Id.Value;
                    row.StartMs = cue.StartMs;
                    row.EndMs = cue.EndMs;
                    row.Source = cue.CleanText;
                    row.Text = translation != null ? translation.Text : null;
                    row.ToReview = translation == null || translation.Status == TranslatedCueStatus.ToReview;

                    // Motivo dello stato da rivedere in parole dell'utente, il più recente: quello del servizio, una parola sola, o i
                    // codici dell'ultimo rifiuto del validatore; poi la revisione AI non riuscita sul blocco della battuta
                    if (row.ToReview && translation != null)
                    {
                        List<string> codes = translation.GetReasonCodes();
                        row.ToReviewReason = codes.Count > 0 ? string.Join(" · ", codes.ConvertAll(c => AppText.T(TranslationValidationIssue.REASON_KEY_PREFIX + c))) : null;
                    }
                    if (translation != null && translation.NotReviewedReason != null)
                    {
                        string reason = AppText.F(TEXT_PREFIX + ".reviewNotDoneReason", AppText.T(TranslationValidationIssue.REASON_KEY_PREFIX + translation.NotReviewedReason));
                        row.ToReview = true;
                        row.ToReviewReason = row.ToReviewReason != null ? row.ToReviewReason + " · " + reason : reason;
                    }
                    row.Signals = translation != null ? new List<TranslationCueSignal>(translation.Signals) : new List<TranslationCueSignal>();
                    row.CorrectionBefore = translation != null && translation.AiCorrection != null ? translation.AiCorrection.Before : null;
                    row.CorrectionReason = translation != null && translation.AiCorrection != null ? translation.AiCorrection.Explanation : null;
                    row.SharedStretch = shared.TryGetValue(cue.Id.Value, out stretch) ? stretch.Index : null;
                    rows.Add(row);
                }
            }

            return rows;
        }

        /// <summary>
        /// Salva la modifica a mano di una battuta: stesso validatore delle consegne, avvisi del glossario ricalcolati, segnale
        /// «Modificata a mano» al posto della correzione della revisione AI; un testo con errori non si salva. In una tratta
        /// condivisa la modifica va in tutte le copie. Il lavoro esportato torna da rivedere finché non si esporta di nuovo
        /// </summary>
        /// <param name="fileId">File del job</param>
        /// <param name="id">Battuta</param>
        /// <param name="text">Testo scritto dall'utente</param>
        /// <returns>Messaggi degli errori, vuoto se la modifica è salvata o non cambia il testo</returns>
        public string EditCue(string fileId, int id, string text)
        {
            lock (this.StateLock)
            {
                TranslationJobFileState state;
                SubtitleTranslationDocument document;
                if (!this.CanEditCues || !this._jobFiles.TryGetValue(fileId, out state) || !this._documents.TryGetValue(fileId, out document))
                    return "";

                SubtitleCue cue = null;
                foreach (SubtitleCue candidate in document.Cues)
                {
                    if (candidate.Id == id)
                        cue = candidate;
                }
                CueValidationResult result = new TranslationValidator(document.Format, this._job.Glossary).ValidateEdit(cue, text);
                if (result.HasErrors)
                {
                    List<string> errors = new List<string>();
                    foreach (TranslationValidationIssue issue in result.Issues)
                    {
                        if (issue.Severity == IssueSeverity.Error)
                            errors.Add(AppText.F(issue.UiKey, new List<string>(issue.Args.Values).ToArray()));
                    }
                    return string.Join(" · ", errors);
                }

                List<TranslationJobFileState> changed = TranslationReviewer.ApplyUserEdit(this._job, state, this._jobFiles.Values, id, result);
                if (changed.Count == 0)
                    return "";

                foreach (TranslationJobFileState saved in changed)
                    this._jobStore.SaveFile(this._job.Id, saved);
                this._jobStore.Save(this._job);
            }

            this.NotifyRecordsChanged();
            return "";
        }

        /// <summary>
        /// Approva la revisione dell'utente: il lavoro raggiunge il passo Esporta
        /// </summary>
        public void ApproveReview()
        {
            lock (this.StateLock)
            {
                if (!this.CanEditCues)
                    return;

                if (this._task.ReachedStep < TranslationTaskStep.Export)
                    this._task.ReachedStep = TranslationTaskStep.Export;
                this.SaveTask();
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Approva la revisione dell'utente e scrive i sottotitoli tradotti, come ApproveReview e ExportSubtitles di fila; il lavoro
        /// resta aperto
        /// </summary>
        /// <param name="outputFolder">Cartella di uscita, vuota per accanto ai sorgenti</param>
        /// <returns>Righe coi percorsi scritti o il motivo, null se l'export non può partire</returns>
        public List<TranslationExportRow> ApproveAndExport(string outputFolder)
        {
            this.ApproveReview();
            return this.ExportSubtitles(outputFolder);
        }

        /// <summary>
        /// Battute senza testo tradotto nei file del job, che l'export scrive col testo originale
        /// </summary>
        /// <returns>Battute non tradotte, zero senza job</returns>
        public int CountUntranslated()
        {
            int untranslated = 0;
            foreach (TranslationExportRow row in this.GetExportRows(""))
                untranslated += row.Untranslated;
            return untranslated;
        }

        /// <summary>
        /// Righe della griglia del passo Esporta: nome d'uscita voluto, battute tradotte e senza testo tradotto
        /// </summary>
        /// <param name="outputFolder">Cartella di uscita, vuota per accanto ai sorgenti</param>
        /// <returns>Righe nell'ordine del job, vuote senza job</returns>
        public List<TranslationExportRow> GetExportRows(string outputFolder)
        {
            List<TranslationExportRow> rows = new List<TranslationExportRow>();
            lock (this.StateLock)
            {
                if (this._task == null || this._job == null)
                    return rows;

                string folder = outputFolder ?? "";
                foreach (string fileId in this._job.FileIds)
                {
                    TranslationJobFileState state = this._jobFiles[fileId];
                    TranslationTaskFile file = this._task.Files.Find(f => f.Id == fileId);
                    TranslationExportRow row = new TranslationExportRow();
                    row.FileId = fileId;
                    row.FileName = Path.GetFileName(file.Path);
                    row.OutputPath = TranslationExporter.GetOutputPath(file.Path, this._task.SourceLanguage, this._task.TargetLanguage, folder);
                    row.Translated = state.Translations.FindAll(t => t.Text != null).Count;
                    row.Untranslated = state.Cues.Count - row.Translated;
                    row.Error = this._documents.ContainsKey(fileId) ? "" : AppText.T(TEXT_PREFIX + ".fileRejected." + file.RejectedReason);
                    rows.Add(row);
                }
            }

            return rows;
        }

        /// <summary>
        /// Scrive i sottotitoli tradotti nella cartella data, con la card occupata: il file dell'export precedente, non cambiato, si
        /// sovrascrive, un altro nome occupato prende il suffisso prima della lingua; un file non scritto tiene il motivo nella sua
        /// riga e gli altri proseguono. Con tutti i file scritti il lavoro è esportato. Le battute restano modificabili, e un nuovo
        /// export riscrive i file
        /// </summary>
        /// <param name="outputFolder">Cartella di uscita, vuota per accanto ai sorgenti</param>
        /// <returns>Righe coi percorsi scritti o il motivo, null se l'export non può partire o la cartella non va bene</returns>
        public List<TranslationExportRow> ExportSubtitles(string outputFolder)
        {
            List<TranslationExportRow> rows;
            List<TranslationRunFile> files = new List<TranslationRunFile>();
            List<string> inputs = new List<string>();
            string jobId;
            lock (this.StateLock)
            {
                if (!this.CanEditCues || (!string.IsNullOrEmpty(outputFolder) && OutputPathAllocator.ValidateFolder(outputFolder).Length > 0))
                    return null;

                jobId = this._job.Id;
                rows = this.GetExportRows(outputFolder);
                foreach (TranslationTaskFile file in this._task.Files)
                    inputs.Add(file.Path);
                foreach (TranslationExportRow row in rows)
                {
                    SubtitleTranslationDocument document;
                    files.Add(this._documents.TryGetValue(row.FileId, out document) ? new TranslationRunFile(this._jobFiles[row.FileId], document, row.FileName) : null);
                }
                this.BusyState = true;
            }

            this.SetBusy(true, AppText.T(TEXT_PREFIX + ".subtitlesExporting"));
            try
            {
                OutputPathAllocator allocator = new OutputPathAllocator(inputs);
                int written = 0;
                for (int i = 0; i < rows.Count; i++)
                {
                    if (files[i] == null)
                        continue;
                    try
                    {
                        List<string> warnings = new List<string>();
                        rows[i].OutputPath = TranslationExporter.Export(files[i], rows[i].OutputPath, allocator, warnings);
                        lock (this.StateLock)
                        {
                            this._jobStore.SaveFile(jobId, files[i].State);
                        }
                        rows[i].Written = true;
                        written++;
                        this.AppendLog(AppText.F(TEXT_PREFIX + ".subtitleExported", rows[i].FileName, rows[i].OutputPath));
                        foreach (string warning in warnings)
                            this.AppendLog(warning);
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is IOException || ex is UnauthorizedAccessException))
                            throw;
                        rows[i].Error = ex.Message;
                        this.AppendLog(AppText.F(TEXT_PREFIX + ".subtitleNotExported", rows[i].FileName, ex.Message));
                    }
                }

                // Esportato solo con tutti i file scritti
                lock (this.StateLock)
                {
                    this._job.Exported = written == rows.Count;
                    this._jobStore.Save(this._job);
                }
                this.AppendLog(AppText.Count(TEXT_PREFIX + ".subtitlesExported", written));
                return rows;
            }
            finally
            {
                this.SetBusy(false, "");
                this.NotifyRecordsChanged();
            }
        }

        /// <summary>
        /// True se il lavoro si può esportare: fermato da riprendere o nella revisione dell'utente e senza file bloccati, perché
        /// l'archivio porta tutti i sorgenti; la card libera la controlla chi esporta. Gli stati dei file vengono dal job aperto o dal disco; uno stato
        /// illeggibile non si esporta
        /// </summary>
        /// <param name="task">Lavoro aperto o dell'elenco</param>
        /// <param name="job">Job del giro del lavoro</param>
        /// <returns>True se «Esporta lavoro» è attivo</returns>
        public bool CanExportTask(TranslationTask task, TranslationJob job)
        {
            if (task == null || job == null ||
                !((job.Status == TranslationJobStatus.Paused) || (job.Phase == TranslationJobPhase.UserReview && job.Status == TranslationJobStatus.Idle)))
                return false;

            lock (this.StateLock)
            {
                if (this._job != null && this._job.Id == job.Id)
                    return !this.HasBlockedFiles;
            }

            try
            {
                return !job.FileIds.Exists(id => this._jobStore.LoadFile(job.Id, id).TranslationStatus == TranslationFileStatus.Blocked);
            }
            catch (Exception ex)
            {
                if (!(ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException))
                    throw;
                return false;
            }
        }

        /// <summary>
        /// Scrive l'archivio del lavoro nella cartella scelta, con la card occupata durante la scrittura
        /// </summary>
        /// <param name="task">Lavoro aperto o dell'elenco</param>
        /// <param name="folder">Cartella di destinazione</param>
        /// <returns>File scritto, vuoto se il lavoro non si può esportare</returns>
        public string ExportTask(TranslationTask task, string folder)
        {
            lock (this.StateLock)
            {
                if (this.IsBusy || !this.CanExportTask(task, this.LoadJob(task)))
                    return "";
                this.BusyState = true;
            }

            return this.RunReserved(AppText.T(TEXT_PREFIX + ".archiveExporting"), () =>
            {
                string path = this._archive.Export(this._store.Load(task.Id), folder, DisplayName(task));
                this.AppendLog(AppText.F(TEXT_PREFIX + ".taskExported", path));
                return path;
            });
        }

        /// <summary>
        /// Controlla un archivio prima dell'import: il primo controllo che fallisce dà l'eccezione col motivo
        /// </summary>
        /// <param name="zipPath">Archivio scelto</param>
        /// <returns>Contenuto controllato, col lavoro già presente se c'è</returns>
        public TranslationArchiveInspection InspectArchive(string zipPath)
        {
            return this._archive.Inspect(zipPath);
        }

        /// <summary>
        /// Importa un archivio dall'elenco dei lavori: sorgenti nella cartella scelta, lavoro e job nella configurazione
        /// </summary>
        /// <param name="zipPath">Archivio scelto</param>
        /// <param name="sourceFolder">Cartella dei sorgenti</param>
        /// <param name="replaceExisting">True se l'utente ha confermato la sostituzione del lavoro presente</param>
        /// <returns>Lavoro importato, null con la card occupata o un lavoro aperto</returns>
        public TranslationTask ImportTask(string zipPath, string sourceFolder, bool replaceExisting)
        {
            lock (this.StateLock)
            {
                if (this.IsBusy || this._task != null)
                    return null;
                this.BusyState = true;
            }

            return this.RunReserved(AppText.T(TEXT_PREFIX + ".archiveImporting"), () =>
            {
                TranslationTask task = this._archive.Import(zipPath, sourceFolder, replaceExisting);
                this.AppendLog(AppText.F(TEXT_PREFIX + ".taskImported", DisplayName(task), sourceFolder));
                return task;
            });
        }

        /// <summary>
        /// Stima della traduzione prima dell'approvazione del glossario, che avvia il giro, per caratteri come le chiamate B la
        /// manderebbero, con le tratte condivise contate una volta sola e la cache come la usa l'accesso configurato
        /// </summary>
        /// <returns>Stima, null col job già creato, senza glossario o con file non preparati</returns>
        public TranslationEstimate EstimateTranslation()
        {
            lock (this.StateLock)
            {
                if (this._task == null || this._job != null || this._task.Glossary == null || this._documents.Count != this._task.Files.Count)
                    return null;

                AiConnectionMode accessMode = this.AccessMode;
                string key = this._task.Id + "|" + this._task.UpdatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture) + "|" + accessMode;
                if (this._translationEstimate != null && this._translationEstimateKey == key)
                    return this._translationEstimate;

                // Tratte e stati dei file come li crea l'avvio del giro, senza salvarli
                List<SharedStretch> stretches = SharedStretchDetector.Detect(this.GetDocuments());
                List<TranslationRunFile> files = new List<TranslationRunFile>();
                foreach (TranslationTaskFile file in this._task.Files)
                    files.Add(new TranslationRunFile(TranslationRunner.CreateFileState(file, this._documents[file.Id], SharedStretch.MapFile(stretches, file.Id).Keys), this._documents[file.Id],
                        Path.GetFileName(file.Path)));

                this._translationEstimate = TranslationRunner.Estimate(this._task.Glossary, this._task.Context, files, stretches, this._task.Options.ReviewMode, accessMode);
                this._translationEstimateKey = key;
                return this._translationEstimate;
            }
        }

        /// <summary>
        /// Righe della griglia del passo Traduzione: stato, blocchi, battute, segnali e token per file del job
        /// </summary>
        /// <returns>Righe nell'ordine del job, vuote senza job</returns>
        public List<TranslationJobFileRow> GetTranslationRows()
        {
            List<TranslationJobFileRow> rows = new List<TranslationJobFileRow>();
            lock (this.StateLock)
            {
                if (this._task == null || this._job == null)
                    return rows;

                foreach (string fileId in this._job.FileIds)
                {
                    TranslationJobFileState state = this._jobFiles[fileId];
                    TranslationJobFileRow row = new TranslationJobFileRow();
                    row.FileId = fileId;
                    row.FileName = Path.GetFileName(this._task.Files.Find(f => f.Id == fileId).Path);
                    row.Status = state.TranslationStatus;
                    row.BlockedReason = state.BlockedReason;
                    row.CuesTotal = state.Cues.Count;
                    foreach (TranslationBlock block in state.Blocks)
                    {
                        if (block.Status == TranslationBlockStatus.Split)
                            continue;
                        row.BlocksTotal++;
                        if (block.Status == TranslationBlockStatus.Done)
                            row.BlocksDone++;
                    }

                    foreach (TranslatedCueState translation in state.Translations)
                    {
                        if (translation.Status == TranslatedCueStatus.Accepted)
                        {
                            row.CuesDone++;
                        }
                        else
                        {
                            row.ToReview++;
                        }

                        if (translation.Signals.Contains(TranslationCueSignal.Retried))
                            row.Retried++;
                    }

                    // Token reali dal registro: una misura che manca su tutte le righe del file resta non disponibile
                    foreach (TranslationCallRecord call in this._jobCalls)
                    {
                        if (call.FileId != fileId || call.Usage == null)
                            continue;
                        if (call.Usage.InputTokens.HasValue)
                            row.InputTokens = (row.InputTokens ?? 0) + call.Usage.InputTokens.Value;
                        if (call.Usage.CachedTokens.HasValue)
                            row.CachedTokens = (row.CachedTokens ?? 0) + call.Usage.CachedTokens.Value;
                        if (call.Usage.OutputTokens.HasValue)
                            row.OutputTokens = (row.OutputTokens ?? 0) + call.Usage.OutputTokens.Value;
                    }
                    rows.Add(row);
                }
            }

            return rows;
        }

        /// <summary>
        /// Righe del registro delle chiamate del job del giro
        /// </summary>
        /// <returns>Chiamate in ordine di registro</returns>
        public List<TranslationCallRecord> GetJobCalls()
        {
            lock (this.StateLock)
            {
                return new List<TranslationCallRecord>(this._jobCalls);
            }
        }

        /// <summary>
        /// Chiamate del giro scartate da Stop, limite d'uso o chiusura
        /// </summary>
        /// <returns>Numeri delle chiamate scartate, vuoti senza job</returns>
        public HashSet<int> GetDiscardedCalls()
        {
            lock (this.StateLock)
            {
                return this._job != null ? this._job.GetDiscardedCalls(this._jobFiles.Values, this._jobCalls) : new HashSet<int>();
            }
        }

        /// <summary>
        /// Righe del registro delle chiamate del lavoro aperto
        /// </summary>
        /// <returns>Chiamate in ordine di registro</returns>
        public List<TranslationCallRecord> GetCalls()
        {
            lock (this.StateLock)
            {
                return new List<TranslationCallRecord>(this._calls);
            }
        }

        /// <summary>
        /// Nome del lavoro per elenchi, log e file, con un ripiego per il lavoro senza nome
        /// </summary>
        /// <param name="task">Lavoro</param>
        /// <returns>Nome da mostrare</returns>
        public static string DisplayName(TranslationTask task)
        {
            return string.IsNullOrEmpty(task.Name) ? AppText.F(TEXT_PREFIX + ".unnamedTask", task.CreatedAt.ToLocalTime().ToString("g")) : task.Name;
        }

        /// <summary>
        /// Nome del lavoro per elenco e log, col Project proprietario se c'è
        /// </summary>
        /// <param name="task">Lavoro</param>
        /// <returns>Nome da mostrare</returns>
        public static string DisplayLabel(TranslationTask task)
        {
            return task.Owner == null ? DisplayName(task) : AppText.F(TEXT_PREFIX + ".ownedBy", DisplayName(task), task.Owner.Name);
        }

        #endregion

        #region Metodi protected

        /// <summary>
        /// Crea la riga e il file del lavoro per un sottotitolo scelto
        /// </summary>
        /// <param name="inputPath">Percorso del file</param>
        /// <param name="size">Dimensione</param>
        /// <returns>Riga del file</returns>
        protected override TranslationFileRecord CreateRecord(string inputPath, long size)
        {
            // Un'estensione che non è un sottotitolo resta nella riga come rifiuto, alla preparazione
            SubtitleTranslationFormat format;
            TranslationFilePreparer.TryGetFormat(inputPath, out format);

            TranslationTaskFile file = new TranslationTaskFile();
            file.Id = "f" + this._task.NextFileNumber.ToString(CultureInfo.InvariantCulture);
            file.Path = inputPath;
            file.Format = format;
            file.SizeBytes = size;
            file.AddedAt = DateTimeOffset.Now;
            this._task.NextFileNumber++;
            this._task.Files.Add(file);
            return new TranslationFileRecord(file);
        }

        /// <summary>
        /// Prepara i file senza documento, quelli appena aggiunti e quelli rifiutati prima, allinea la tabella degli stili e salva
        /// il lavoro
        /// </summary>
        protected override void OnFilesAdded()
        {
            foreach (TranslationFileRecord record in this.Records)
            {
                if (!this._documents.ContainsKey(record.File.Id))
                    this.PrepareFile(record.File);
            }

            this.SyncStyles();
            this.SaveTask();
        }

        /// <summary>
        /// Allinea i file del lavoro alle righe rimaste, e la tabella degli stili ai file, e salva
        /// </summary>
        protected override void OnRecordsRemoved()
        {
            this._task.Files.RemoveAll(f => !this.Records.Exists(r => ReferenceEquals(r.File, f)));
            foreach (string id in new List<string>(this._documents.Keys))
            {
                if (!this._task.Files.Exists(f => f.Id == id))
                    this._documents.Remove(id);
            }

            this.SyncStyles();
            this.SaveTask();
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Analisi del glossario, nel thread dell'operazione: le A1 mancanti, la fusione del codice, la A2 sui conflitti e la
        /// fusione col glossario caricato. Il thread dedicato è il confine fra il worker sincrono e le chiamate asincrone: nessuna
        /// eccezione ne esce, e la card si libera sempre
        /// </summary>
        /// <returns>Task dell'analisi</returns>
        private async Task AnalyzeAsync()
        {
            TranslationTask task = null;
            TranslationAnalysis analysis = null;
            ITranslationModelProvider provider = null;
            bool webSearch = false;

            this.SetBusy(true, AppText.T(TEXT_PREFIX + ".analysisProgress"));
            try
            {
                List<GlossaryEpisode> episodes;
                bool classify;
                lock (this.StateLock)
                {
                    task = this._task;
                    classify = task.Stretches == null;
                    if (task.Analysis == null)
                        task.Analysis = new TranslationAnalysis();
                    analysis = task.Analysis;
                    analysis.Status = TranslationAnalysisStatus.Running;
                    analysis.Stop = null;
                    if (task.ReachedStep < TranslationTaskStep.Glossary)
                        task.ReachedStep = TranslationTaskStep.Glossary;
                    this._phrase = AppText.T(TEXT_PREFIX + ".analysisPreparing");
                    this._detail = "";
                    this._store.Save(task);
                }
                this.NotifyRecordsChanged();

                CancellationToken cancellation = this.OperationCancellationToken;
                provider = this.CreateProvider(analysis.WebSearchRejected ? new string[] { TranslationProviderCapabilities.WEB_SEARCH } : null);
                webSearch = provider.Capabilities.WebSearch;

                // I tipi prima di tutto il resto: il glossario legge solo le battute da tradurre
                if (classify)
                    await this.ClassifyAsync(provider, cancellation);

                GlossaryBuilder builder = new GlossaryBuilder(task.SourceLanguage, task.TargetLanguage);
                GlossaryAnalysisPlan plan;
                lock (this.StateLock)
                {
                    episodes = this.GetEpisodes();
                    plan = builder.PlanAnalysis(task.Context, task.ImportedGlossary != null && task.Glossary != null
                        ? task.Glossary.CopyWhere(origin => origin == GlossaryOrigin.Import) : null, episodes);

                    // Parziali fatti su ingressi che non ci sono più, come contesto o glossario caricato cambiati o il passaggio fra
                    // chiamata unica e una per file: si scartano e la ripresa li rifà
                    analysis.Partials.RemoveAll(p => !plan.IsCurrent(p));
                }

                // Stima delle A1 rifatta sui tipi appena riconosciuti, che tolgono le battute da non tradurre
                if (classify)
                {
                    string tools = builder.CreateTools(webSearch).ToJsonString();
                    long tokens = 0;
                    for (int i = 0; i < plan.Units.Count; i++)
                        tokens += TranslationRequestBuilder.EstimateTokens(builder.AnalysisInstructions + tools + plan.Messages[i]);
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".analysisEstimateAfterKinds", plan.Units.Count, tokens.ToString("N0", CultureInfo.CurrentCulture)));
                }

                for (int i = 0; i < plan.Units.Count; i++)
                {
                    List<GlossaryEpisode> unit = plan.Units[i];
                    string fileId = plan.FileIds[i];
                    if (analysis.Partials.Exists(p => p.FileId == fileId))
                        continue;

                    cancellation.ThrowIfCancellationRequested();
                    string fileName = unit.Count == 1 ? unit[0].FileName : AppText.Count(TEXT_PREFIX + ".filesCount", unit.Count);
                    lock (this.StateLock)
                    {
                        this._phrase = AppText.F(TEXT_PREFIX + ".analysisEpisode", i + 1, plan.Units.Count);
                        this._detail = task.Models.Analysis + (webSearch ? " · " + AppText.T(TEXT_PREFIX + ".webSearchActive") : "");
                    }
                    this.ReportProgress(i, plan.Units.Count, fileName);
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".analysisStarted", fileName));

                    Glossary partial = (await this.RunDeliveryCallsAsync(provider, TranslationCallKind.A1, fileId, plan.Cues[i], builder.AnalysisInstructions, plan.Messages[i],
                        builder.CreateTools(true), false, (response, input) => builder.ReadResponse(response, input, null), cancellation)).Glossary;

                    // La ricerca rifiutata resta spenta per il resto dell'analisi, anche alla ripresa
                    if (webSearch && !provider.Capabilities.WebSearch)
                    {
                        webSearch = false;
                        this.NoteWebSearchRejected(analysis);
                    }

                    lock (this.StateLock)
                    {
                        analysis.Partials.Add(new GlossaryPartial { FileId = fileId, Glossary = partial, InputSha256 = plan.Fingerprints[i] });
                        this._store.Save(task);
                    }
                    this.AppendLog(AppText.F(TEXT_PREFIX + ".partialDelivered", fileName, partial.Terms.Count, partial.Characters.Count));
                }

                // Fusione dei parziali in ordine di lavoro, poi A2 solo sui conflitti
                List<GlossaryPartial> partials = new List<GlossaryPartial>();
                foreach (string fileId in plan.FileIds)
                    partials.Add(analysis.Partials.Find(p => p.FileId == fileId));

                GlossaryMergeResult merge = builder.MergePartials(partials, episodes, plan.Candidates);
                Glossary merged = merge.Agreed;
                int calls = plan.Units.Count;
                if (merge.HasConflicts)
                {
                    int conflicts = merge.TermConflicts.Count + merge.CharacterConflicts.Count + merge.AddressingConflicts.Count;
                    calls++;
                    lock (this.StateLock)
                    {
                        this._phrase = AppText.T(TEXT_PREFIX + ".analysisMerge");
                        this._detail = task.Models.Analysis + " · " + AppText.Count(TEXT_PREFIX + ".conflictsCount", conflicts);
                    }
                    this.ReportProgress(plan.Units.Count, calls, AppText.T(TEXT_PREFIX + ".analysisMerge"));
                    this.AppendLog(AppText.Count(TEXT_PREFIX + ".mergeStarted", conflicts));

                    string message = builder.CreateMergeMessage(task.Context, plan.Loaded, plan.Candidates, episodes, merge, partials);
                    Glossary resolution = (await this.RunDeliveryCallsAsync(provider, TranslationCallKind.A2, TranslationSessionKey.NO_FILE, null, builder.MergeInstructions, message,
                        builder.CreateTools(false), false, (response, input) => builder.ReadResponse(response, input, merge), cancellation)).Glossary;
                    int outside;
                    merged = builder.ApplyResolution(merge, resolution, out outside);
                    if (outside > 0)
                        this.AppendLog(AppText.Count(TEXT_PREFIX + ".mergeOutside", outside));
                }

                lock (this.StateLock)
                {
                    List<GlossaryDiscard> discarded = new List<GlossaryDiscard>();
                    Glossary glossary = builder.MergeWithImported(merged, task.Glossary, discarded);
                    glossary.SourceLanguage = task.SourceLanguage;
                    glossary.TargetLanguage = task.TargetLanguage;
                    builder.SetEpisodes(glossary, episodes, true);
                    task.Glossary = glossary;
                    analysis.DiscardedForImport = discarded;
                    analysis.Status = TranslationAnalysisStatus.Completed;
                    analysis.CompletedAt = DateTimeOffset.Now;
                    this._store.Save(task);
                }

                // Tutte le chiamate fatte: la barra arriva in fondo coi conteggi veri
                this.ReportProgress(calls, calls, "");
                int entries = analysis.CountDiscardedEntries();
                if (entries > 0)
                    this.AppendLog(AppText.Count(TEXT_PREFIX + ".discardedForImport", entries));
                this.AppendLog(AppText.F(TEXT_PREFIX + ".glossaryProposed", task.Glossary.Terms.Count, task.Glossary.Characters.Count, task.Glossary.Addressing.Count));
            }
            catch (Exception ex)
            {
                // Le eccezioni che non sono dell'accesso restano errori del servizio: il worker non deve chiudere l'app
                TranslationStop stop = TranslationStop.Create(ex, this.StopRequested || this.OperationCancellationToken.IsCancellationRequested);

                // L'accesso può aver spento la ricerca web prima dell'errore: alla ripresa resta spenta
                if (provider != null && webSearch && !provider.Capabilities.WebSearch)
                    this.NoteWebSearchRejected(analysis);

                if (analysis != null)
                {
                    lock (this.StateLock)
                    {
                        analysis.Status = TranslationAnalysisStatus.Stopped;
                        analysis.Stop = stop;
                    }

                    // Un salvataggio non riuscito non deve chiudere l'app: la fermata resta in memoria e all'apertura diventa Crash
                    try
                    {
                        lock (this.StateLock)
                        {
                            this._store.Save(task);
                        }
                    }
                    catch (Exception saveError)
                    {
                        this.AppendLog(AppText.F(TEXT_PREFIX + ".taskNotSaved", saveError.Message));
                    }
                }
                this.AppendLog(stop.Reason == TranslationStopReason.Stop ? AppText.T(TEXT_PREFIX + ".analysisStopped") : AppText.F(TEXT_PREFIX + ".analysisFailed", stop.Message));
            }
            finally
            {
                this.SetBusy(false, "");
                this.NotifyRecordsChanged();
                if (analysis != null)
                    this.OnAnalysisFinished?.Invoke(analysis);
            }
        }

        /// <summary>
        /// Crea il job col glossario approvato congelato, i modelli, la modalità della revisione AI, le tratte fra i file e lo stato
        /// di ogni file; chiamato sotto StateLock
        /// </summary>
        private void CreateJob()
        {
            TranslationJob job = this._jobStore.Create(this._task.Id);
            job.AccessMode = this.AccessMode;
            job.Models = new TranslationPhaseModels
            {
                Analysis = this._task.Models.Analysis,
                Translation = this._task.Models.Translation,
                Review = this._task.Models.Review
            };
            job.ReasoningEfforts = new TranslationPhaseModels
            {
                Analysis = this._task.ReasoningEfforts.Analysis,
                Translation = this._task.ReasoningEfforts.Translation,
                Review = this._task.ReasoningEfforts.Review
            };
            job.Glossary = ConfigJsonFile.Clone(this._task.Glossary);
            job.GlossaryRevisionAtStart = this._task.Glossary.Revision;
            job.ReviewMode = this._task.Options.ReviewMode;
            job.Status = TranslationJobStatus.Idle;
            job.SharedStretches = SharedStretchDetector.Detect(this.GetDocuments());
            foreach (TranslationTaskFile file in this._task.Files)
            {
                job.FileIds.Add(file.Id);
                this._jobFiles[file.Id] = TranslationRunner.CreateFileState(file, this._documents[file.Id], SharedStretch.MapFile(job.SharedStretches, file.Id).Keys);
            }

            // Prima la testata, che dice il lavoro del job, poi gli stati dei file e infine il lavoro: una chiusura brusca
            // lascia al più un job che il lavoro non riporta, e la cancellazione del lavoro lo trova dalla testata
            this._jobStore.Save(job);
            foreach (string fileId in job.FileIds)
                this._jobStore.SaveFile(job.Id, this._jobFiles[fileId]);

            this._job = job;
            this._task.JobId = job.Id;
            this.SaveTask();
        }

        /// <summary>
        /// Riconoscimento dei tipi del lavoro, primo passo dell'analisi: sui file letti
        /// senza tipi il codice decide le unità senza lettere nella scrittura del lavoro e il modello dell'analisi le altre in una
        /// chiamata A0; poi stili e tratte prendono i tipi, i file si ripreparano e il glossario prende le «Maiuscole esatte» che
        /// mancano
        /// </summary>
        /// <param name="provider">Provider del modello</param>
        /// <param name="cancellation">Annullamento dell'operazione</param>
        /// <returns>Task del riconoscimento</returns>
        private async Task ClassifyAsync(ITranslationModelProvider provider, CancellationToken cancellation)
        {
            SubtitleKindClassifier classifier;
            SubtitleKindPlan plan;
            lock (this.StateLock)
            {
                classifier = new SubtitleKindClassifier(this._task.SourceLanguage);
                plan = classifier.Plan(this.GetDocuments(), this._task.Context);
                this._phrase = AppText.T(TEXT_PREFIX + ".classificationProgress");
                this._detail = plan.Message != null ? this._task.Models.Analysis : "";
            }
            this.NotifyRecordsChanged();

            if (plan.Message != null)
            {
                await this.RunDeliveryCallsAsync(provider, TranslationCallKind.A0, TranslationSessionKey.NO_FILE, null, classifier.Instructions, plan.Message,
                    new JsonArray(plan.Tool.DeepClone()), true, (response, input) => classifier.ReadResponse(response, input, plan), cancellation);
            }

            lock (this.StateLock)
            {
                this._task.Stretches = plan.Apply(this._task.Styles);
                foreach (TranslationTaskFile file in this._task.Files)
                    this.PrepareFile(file);
                if (this._task.Glossary != null)
                    new GlossaryBuilder(this._task.SourceLanguage, this._task.TargetLanguage).SetEpisodes(this._task.Glossary, this.GetEpisodes(), true);
                this.SaveTask();
            }

            // Unità per tipo: una tratta con tratti di tipo diverso conta per ognuno dei suoi tipi
            int[] counts = new int[Enum.GetValues<TranslationStyleKind>().Length];
            foreach (SubtitleKindUnit unit in plan.Units)
            {
                foreach (TranslationStyleKind kind in new HashSet<TranslationStyleKind>(unit.LineKinds ?? new List<TranslationStyleKind> { unit.Kind.Value }))
                    counts[(int)kind]++;
            }
            this.AppendLog(AppText.F(TEXT_PREFIX + ".classificationDone", counts[(int)TranslationStyleKind.Dialogue], counts[(int)TranslationStyleKind.Song],
                counts[(int)TranslationStyleKind.Sign], counts[(int)TranslationStyleKind.NotTranslatable]));
        }

        /// <summary>
        /// Giro del job, nel thread dell'operazione: dalla fase in cui si trova, traduzione e revisione AI si susseguono; si ferma
        /// alla revisione dell'utente o a una fermata, con lo stato del job e il motivo. Nessuna eccezione ne esce, e la card si
        /// libera sempre
        /// </summary>
        /// <returns>Task del giro</returns>
        private async Task RunJobAsync()
        {
            TranslationJob job = null;
            TranslationStop stop = null;
            ITranslationModelProvider provider = null;
            TranslationJobPhase phase = TranslationJobPhase.Translation;

            this.SetBusy(true, AppText.T(TEXT_PREFIX + ".jobProgress"));
            try
            {
                List<TranslationRunFile> files = new List<TranslationRunFile>();
                int parallel;
                string context;
                lock (this.StateLock)
                {
                    job = this._job;
                    phase = job.Phase;
                    job.Status = TranslationJobStatus.Running;
                    job.Pause = null;
                    job.AccessMode = this.AccessMode;
                    parallel = this._task.Options.MaxParallelFiles;
                    context = this._task.Context;
                    foreach (string fileId in job.FileIds)
                    {
                        TranslationJobFileState state = this._jobFiles[fileId];
                        SubtitleTranslationDocument document;
                        if (state.TranslationStatus != TranslationFileStatus.Blocked && this._documents.TryGetValue(fileId, out document))
                            files.Add(new TranslationRunFile(state, document, Path.GetFileName(this._task.Files.Find(f => f.Id == fileId).Path)));
                    }
                    this._jobStore.Save(job);
                }
                this.NotifyRecordsChanged();

                // Un solo provider per tutti i file e tutte le fasi: la pausa dei 429 vale per tutti
                provider = this.CreateProvider(job.DisabledCapabilities);
                while (stop == null)
                {
                    if (phase == TranslationJobPhase.Translation)
                    {
                        this.AppendLog(AppText.Count(TEXT_PREFIX + ".translationStarted", files.FindAll(f => f.State.TranslationStatus != TranslationFileStatus.Completed).Count, parallel));
                        int stretches;
                        lock (this.StateLock)
                        {
                            stretches = job.SharedStretches.FindAll(s => s.Status == TranslationBlockStatus.Pending).Count;
                        }
                        if (stretches > 0)
                            this.AppendLog(AppText.Count(TEXT_PREFIX + ".sharedStretchesStarted", stretches));
                        TranslationRunner runner = new TranslationRunner(this._jobStore, job, files, this._jobCalls, this.StateLock, context);
                        this.AttachRunner(runner, TEXT_PREFIX + ".jobProgress", TEXT_PREFIX + ".blockOfFile", null);
                        stop = await runner.RunAsync(provider, parallel, this.OperationCancellationToken);
                        if (stop != null)
                            break;

                        bool completed;
                        lock (this.StateLock)
                        {
                            completed = job.FileIds.TrueForAll(id => this._jobFiles[id].TranslationStatus == TranslationFileStatus.Completed);
                            if (completed)
                            {
                                this.FinishTranslation();
                                this._jobStore.Save(job);
                                this.SaveTask();
                            }
                        }
                        if (!completed)
                        {
                            // File bloccati: la traduzione resta da finire, il giro si ferma senza fermata
                            this.AppendLog(AppText.T(TEXT_PREFIX + ".translationBlocked"));
                            this.OnPhaseFinished?.Invoke(new TranslationPhaseResult { Job = job, Phase = TranslationJobPhase.Translation });
                            break;
                        }
                        this.AppendLog(AppText.T(TEXT_PREFIX + ".translationCompleted"));
                        this.OnPhaseFinished?.Invoke(new TranslationPhaseResult { Job = job, Phase = TranslationJobPhase.Translation });
                        phase = job.Phase;
                    }
                    else
                    {
                        // Blocchi scelti una volta e salvati: alla ripresa la scelta non cambia, salvo i blocchi delle tratte passate a un
                        // altro file
                        TranslationReviewer reviewer = new TranslationReviewer(this._jobStore, job, files, this._jobCalls, this.StateLock, context);
                        lock (this.StateLock)
                        {
                            if (this._task.ReachedStep < TranslationTaskStep.Review)
                                this._task.ReachedStep = TranslationTaskStep.Review;
                            foreach (TranslationRunFile file in files)
                                this._jobStore.SaveFile(job.Id, file.State);
                            this.SaveTask();
                        }

                        int blocks = reviewer.BlockCount;
                        if (blocks > 0)
                        {
                            this.AppendLog(AppText.Count(TEXT_PREFIX + ".reviewStarted", blocks));
                            this.AttachRunner(reviewer, TEXT_PREFIX + ".reviewPhrase", TEXT_PREFIX + ".blockOfFile", job.Models.Review);
                            stop = await reviewer.RunAsync(provider, parallel, this.OperationCancellationToken);
                            if (stop != null)
                                break;
                        }

                        // Fase finita solo con tutti i file del job; la conclusione dice le battute che la revisione AI non ha potuto rivedere
                        int corrected = 0;
                        int notReviewed = 0;
                        bool reviewed;
                        lock (this.StateLock)
                        {
                            reviewed = job.FileIds.TrueForAll(id => this._jobFiles[id].ReviewBlocks != null
                                && !this._jobFiles[id].ReviewBlocks.Exists(b => b.Status == TranslationReviewBlockStatus.Pending || b.Status == TranslationReviewBlockStatus.Diagnosed));
                            if (reviewed)
                            {
                                foreach (TranslationRunFile file in files)
                                {
                                    corrected += file.State.Translations.FindAll(t => t.Signals.Contains(TranslationCueSignal.CorrectedByAi)).Count;
                                    notReviewed += file.State.Translations.FindAll(t => t.NotReviewedReason != null).Count;
                                }
                                job.Phase = TranslationJobPhase.UserReview;
                                this._jobStore.Save(job);
                            }
                        }
                        if (!reviewed)
                        {
                            this.AppendLog(AppText.T(TEXT_PREFIX + ".reviewBlocked"));
                            this.OnPhaseFinished?.Invoke(new TranslationPhaseResult { Job = job, Phase = TranslationJobPhase.Review });
                            break;
                        }
                        this.AppendLog(blocks == 0 ? AppText.T(TEXT_PREFIX + ".reviewNothing") : notReviewed > 0
                            ? AppText.Count(TEXT_PREFIX + ".reviewCompletedPartial", notReviewed, AppText.Count(TEXT_PREFIX + ".correctedCount", corrected))
                            : AppText.Count(TEXT_PREFIX + ".reviewCompleted", corrected));
                        this.OnPhaseFinished?.Invoke(new TranslationPhaseResult { Job = job, Phase = TranslationJobPhase.Review, ReviewBlocks = blocks, Corrected = corrected, NotReviewed = notReviewed });
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                // Le eccezioni che non sono dell'accesso restano errori del servizio: il worker non deve chiudere l'app
                stop = TranslationStop.Create(ex, this.StopRequested || this.OperationCancellationToken.IsCancellationRequested);
            }
            finally
            {
                if (job != null)
                {
                    lock (this.StateLock)
                    {
                        if (provider != null)
                            job.DisabledCapabilities = provider.Capabilities.DisabledCapabilities;
                        // Nella revisione dell'utente il giro aspetta l'utente: un errore dopo il passaggio di fase non lascia il job
                        // fermato
                        phase = job.Phase;
                        bool waiting = phase == TranslationJobPhase.UserReview;
                        job.Status = stop != null && !waiting ? TranslationJobStatus.Paused : TranslationJobStatus.Idle;
                        job.Pause = waiting ? null : stop;
                        this._phrase = "";
                        this._detail = "";

                        // Una fase finita lascia la barra piena; Stop e pausa lasciano il punto raggiunto
                        if (stop == null)
                            this.ProgressState.CurrentPercent = 100;
                    }

                    // Un salvataggio non riuscito non deve chiudere l'app: la fermata resta in memoria e all'apertura diventa Crash
                    try
                    {
                        lock (this.StateLock)
                        {
                            this._jobStore.Save(job);
                        }
                    }
                    catch (Exception saveError)
                    {
                        this.AppendLog(AppText.F(TEXT_PREFIX + ".taskNotSaved", saveError.Message));
                    }

                    if (stop != null)
                    {
                        string name = phase == TranslationJobPhase.Review ? "review" : "translation";
                        this.AppendLog(stop.Reason == TranslationStopReason.Stop ? AppText.T(TEXT_PREFIX + "." + name + "Stopped") : AppText.F(TEXT_PREFIX + "." + name + "Paused", stop.Message));
                    }
                }

                this.SetBusy(false, "");
                this.NotifyRecordsChanged();
                if (job != null && stop != null)
                    this.OnPhaseFinished?.Invoke(new TranslationPhaseResult { Job = job, Phase = phase, Stop = stop });
            }
        }

        /// <summary>
        /// Controlla il modello della fase che parte, quello del job se c'è; la revisione lo chiede solo se la modalità manda i
        /// blocchi al modello. Chiamato sotto StateLock
        /// </summary>
        /// <param name="phase">Fase che parte: traduzione o revisione AI</param>
        /// <returns>Motivo per cui la fase non parte, null se il modello c'è</returns>
        private TranslationRefusal CheckModel(TranslationJobPhase phase)
        {
            TranslationPhaseModels models = this._job != null ? this._job.Models : this._task.Models;
            TranslationReviewMode reviewMode = this._job != null ? this._job.ReviewMode : this._task.Options.ReviewMode;
            if (phase == TranslationJobPhase.Review && !TranslationReviewer.ReviewsBlocks(reviewMode))
                return null;

            string model = phase == TranslationJobPhase.Review ? models.Review : models.Translation;
            return string.IsNullOrEmpty(model) ? ModelMissing(phase == TranslationJobPhase.Review ? "review" : "translation") : null;
        }

        /// <summary>
        /// Rifiuto per il modello di una fase non scelto
        /// </summary>
        /// <param name="phase">Nome della fase nelle chiavi dei testi: analysis, translation o review</param>
        /// <returns>Rifiuto col nome della fase</returns>
        private static TranslationRefusal ModelMissing(string phase)
        {
            return new TranslationRefusal(AppText.T(TEXT_PREFIX + ".notifyModelMissing"), AppText.F(TEXT_PREFIX + ".modelMissing", AppText.T(TEXT_PREFIX + ".models.phase." + phase)));
        }

        /// <summary>
        /// Crea il provider di un'operazione, con le chiamate in corso legate all'attesa
        /// </summary>
        /// <param name="disabledCapabilities">Capacità già spente, null se nessuna</param>
        /// <returns>Provider dell'operazione</returns>
        private ITranslationModelProvider CreateProvider(IEnumerable<string> disabledCapabilities)
        {
            ITranslationModelProvider provider = this._providerFactory.Create(disabledCapabilities);
            provider.CallProgress += this.HandleCallProgress;
            provider.CallFinished += this.HandleCallFinished;
            return provider;
        }

        /// <summary>
        /// Lega una fase al log, alla pagina e alle barre: l'operazione della fase, la Globale con le unità fatte, la File con l'unità
        /// del file, o la tratta ripetuta nel primo giro della traduzione; la revisione mostra anche blocco e modello nell'attesa
        /// </summary>
        /// <param name="runner">Fase del giro</param>
        /// <param name="operationKey">Chiave del testo dell'operazione della fase</param>
        /// <param name="unitKey">Chiave del testo dell'unità del file</param>
        /// <param name="model">Modello per la riga dell'attesa, null fuori dalla revisione</param>
        private void AttachRunner(TranslationPhaseRunner runner, string operationKey, string unitKey, string model)
        {
            lock (this.StateLock)
            {
                this.ProgressState.Operation = AppText.T(operationKey);
                this.ProgressState.CurrentStatus = this.ProgressState.Operation;
            }
            runner.Log += this.AppendLog;
            runner.Changed += this.NotifyRecordsChanged;
            runner.Progress += (done, total, fileName, number, count) =>
            {
                lock (this.StateLock)
                {
                    this.ProgressState.Total = total;
                    this.ProgressState.Completed = done;
                    this.ProgressState.CurrentIndex = done;
                    this.ProgressState.GlobalPercent = total > 0 ? done * 100 / total : 0;
                    this.ProgressState.GlobalIndeterminate = false;
                    TranslationRunner translation = runner as TranslationRunner;
                    this.ProgressState.CurrentEpisode = AppText.F(translation != null && translation.SharedStretchPass ? TEXT_PREFIX + ".stretchOfFile" : unitKey, number, count, fileName);
                    this.ProgressState.CurrentPercent = count > 0 ? (number - 1) * 100 / count : 0;
                    this.ProgressState.CurrentIndeterminate = false;
                    if (model != null)
                    {
                        this._phrase = AppText.T(TEXT_PREFIX + ".reviewPhrase");
                        this._detail = AppText.F(TEXT_PREFIX + ".reviewDetail", number, count, fileName, model);
                    }
                }
                this.NotifyProgressChanged();
            };
        }

        /// <summary>
        /// Chiude la traduzione conclusa: il giro passa alla revisione AI, e il passo raggiunto segue la fase; chiamato sotto
        /// StateLock
        /// </summary>
        private void FinishTranslation()
        {
            this._job.Phase = TranslationJobPhase.Review;
            if (this._task.ReachedStep < TranslationTaskStep.Review)
                this._task.ReachedStep = TranslationTaskStep.Review;
        }

        /// <summary>
        /// Chiude fuori dal giro la traduzione coi file tutti conclusi: il job passa alla revisione AI, fermo e senza fermata;
        /// chiamato sotto StateLock
        /// </summary>
        /// <returns>True se la traduzione è chiusa</returns>
        private bool FinishCompletedTranslation()
        {
            if (this._job.Phase != TranslationJobPhase.Translation || !this._job.FileIds.TrueForAll(id => this._jobFiles[id].TranslationStatus == TranslationFileStatus.Completed))
                return false;

            this.FinishTranslation();
            this._job.Status = TranslationJobStatus.Idle;
            this._job.Pause = null;
            return true;
        }

        /// <summary>
        /// Allinea gli stati dei file del job ai sorgenti appena preparati e salva quelli cambiati; chiamato sotto StateLock
        /// </summary>
        private void BlockChangedSources()
        {
            foreach (string fileId in this._job.FileIds)
            {
                TranslationJobFileState state = this._jobFiles[fileId];
                TranslationTaskFile file = this._task.Files.Find(f => f.Id == fileId);
                if (TranslationRunner.CheckSource(this._job, state, file, this._documents.ContainsKey(fileId)))
                    this._jobStore.SaveFile(this._job.Id, state);
            }
        }

        /// <summary>
        /// Ferma e salva un'analisi rimasta in corso da una chiusura dell'app; chiamato sotto StateLock, mai sul lavoro aperto
        /// </summary>
        /// <param name="task">Lavoro letto da disco</param>
        private void StopStaleAnalysis(TranslationTask task)
        {
            if (task.Analysis == null || task.Analysis.Status != TranslationAnalysisStatus.Running)
                return;

            task.Analysis.Status = TranslationAnalysisStatus.Stopped;
            task.Analysis.Stop = new TranslationStop { Reason = TranslationStopReason.Crash };
            this._store.Save(task);
        }

        /// <summary>
        /// Dimentica il job del lavoro chiuso; chiamato sotto StateLock
        /// </summary>
        private void ClearJob()
        {
            this._job = null;
            this._jobFiles.Clear();
            this._jobCalls.Clear();
        }

        /// <summary>
        /// Evento dello stream di una chiamata: la chiamata diventa quella mostrata nell'attesa, e la pagina si aggiorna solo se il
        /// testo cambia
        /// </summary>
        /// <param name="request">Chiamata della traduzione</param>
        /// <param name="stream">Stato dello stream</param>
        private void HandleCallProgress(TranslationModelRequest request, AiStreamProgress stream)
        {
            string text = stream.Describe(request.Request.Model);
            bool changed;
            lock (this.StateLock)
            {
                LiveCall call;
                if (!this._liveCalls.TryGetValue(request, out call))
                {
                    TranslationTaskFile file = this._task != null ? this._task.Files.Find(f => f.Id == request.FileId) : null;
                    call = new LiveCall(file != null ? Path.GetFileName(file.Path) : "");
                    this._liveCalls[request] = call;
                }

                changed = !ReferenceEquals(this._liveLatest, call) || !string.Equals(call.Text, text, StringComparison.Ordinal);
                call.Text = text;
                call.UpdatedAt = DateTime.UtcNow;
                this._liveLatest = call;
                this.ProgressState.CurrentStatus = this.DescribeLiveCall();
            }

            if (changed)
                this.NotifyProgressChanged();
        }

        /// <summary>
        /// Fine di una chiamata: se era quella mostrata, l'attesa passa alla chiamata in corso con l'evento più recente; in ogni caso
        /// la riga si aggiorna, perché il nome del file compare solo con più chiamate in corso
        /// </summary>
        /// <param name="request">Chiamata della traduzione</param>
        private void HandleCallFinished(TranslationModelRequest request)
        {
            lock (this.StateLock)
            {
                LiveCall call;
                if (!this._liveCalls.Remove(request, out call))
                    return;

                if (ReferenceEquals(this._liveLatest, call))
                {
                    this._liveLatest = null;
                    foreach (LiveCall running in this._liveCalls.Values)
                    {
                        if (this._liveLatest == null || running.UpdatedAt > this._liveLatest.UpdatedAt)
                            this._liveLatest = running;
                    }
                }

                this.ProgressState.CurrentStatus = this._liveLatest != null ? this.DescribeLiveCall() : this.ProgressState.Operation;
            }

            this.NotifyProgressChanged();
        }

        /// <summary>
        /// Testo della chiamata mostrata: evento dello stream e modello, col nome del file quando le chiamate in corso sono più di
        /// una; chiamato sotto StateLock
        /// </summary>
        /// <returns>Testo per l'attesa e per la barra del file</returns>
        private string DescribeLiveCall()
        {
            string file = this._liveCalls.Count > 1 && this._liveLatest.FileName.Length > 0 ? this._liveLatest.FileName + ": " : "";
            return file + this._liveLatest.Text;
        }

        /// <summary>
        /// Segna la ricerca web rifiutata dall'accesso: resta spenta per il resto dell'analisi, anche alla ripresa
        /// </summary>
        /// <param name="analysis">Analisi in corso</param>
        private void NoteWebSearchRejected(TranslationAnalysis analysis)
        {
            lock (this.StateLock)
            {
                if (analysis.WebSearchRejected)
                    return;
                analysis.WebSearchRejected = true;
            }

            this.AppendLog(AppText.T(TEXT_PREFIX + ".webSearchRejected"));
            this.OnWebSearchRejected?.Invoke();
        }

        /// <summary>
        /// Sequenza di chiamate di A0, A1 o A2 col modello dell'analisi: al massimo tre richieste con risposta, coi giri di
        /// correzione, e una riga di registro per tentativo di trasporto
        /// </summary>
        /// <typeparam name="T">Esito della lettura di una risposta</typeparam>
        /// <param name="provider">Provider del modello</param>
        /// <param name="kind">A0, A1 o A2</param>
        /// <param name="fileId">File della chiamata, TranslationSessionKey.NO_FILE su più file</param>
        /// <param name="cues">Battute mandate, null se la chiamata non ne manda</param>
        /// <param name="instructions">Instructions della chiamata</param>
        /// <param name="message">Messaggio iniziale</param>
        /// <param name="tools">Tool offerti</param>
        /// <param name="forceTool">True per forzare il tool della consegna, l'ultimo dei tool</param>
        /// <param name="read">Lettura di una risposta, che accoda all'ingresso gli item e gli esiti per il giro di correzione</param>
        /// <param name="cancellation">Annullamento dell'operazione</param>
        /// <returns>Consegna valida</returns>
        private async Task<T> RunDeliveryCallsAsync<T>(ITranslationModelProvider provider, TranslationCallKind kind, string fileId, int? cues, string instructions, string message,
            JsonArray tools, bool forceTool, Func<AiResponseResult, JsonArray, T> read, CancellationToken cancellation) where T : TranslationDelivery
        {
            JsonArray input = new JsonArray(TranslationRequestBuilder.CreateUserMessage(message));
            List<string> errors = new List<string>();

            for (int round = 1; round <= TranslationRequestBuilder.MAX_ROUNDS; round++)
            {
                int currentRound = round;
                TranslationModelRequest request = new TranslationModelRequest();
                request.Kind = kind;
                request.TaskId = this._task.Id;
                request.FileId = fileId;
                request.Request.Model = this._task.Models.Analysis;
                request.Request.ReasoningEffort = this._task.ReasoningEfforts.Analysis ?? "";
                request.Request.Instructions = instructions;
                request.Request.Input = input;
                request.Request.Tools = tools.DeepClone().AsArray();
                if (forceTool)
                    request.Request.ToolChoice = TranslationRequestBuilder.CreateForcedToolChoice(tools, tools.Count - 1);

                // I tentativi falliti si registrano subito; quello riuscito dopo la validazione, con l'esito della consegna
                // Anche il tentativo interrotto da Stop ha la sua riga, senza tipo d'errore: il consumo è reale
                request.TrackAttempts(attempt =>
                {
                    TranslationCallRecord failed = this.CreateCallRecord(attempt, kind, fileId, cues, currentRound);
                    failed.MarkFailed(attempt.Error);
                    this.RecordCall(failed);
                });

                AiResponseResult response = await provider.SendAsync(request, cancellation);
                TranslationCallRecord record = this.CreateCallRecord(request.DeliveredAttempt, kind, fileId, cues, round);
                record.HttpStatus = response.HttpStatus;

                if (response.Status == AiResponseStatus.Incomplete)
                {
                    record.MarkIncomplete(response, TranslationCallOutcome.Reduced);
                    this.RecordCall(record);
                    throw new AiServiceException(AiErrorKind.InvalidResponse, AppText.T("ai.error.incomplete"));
                }

                T delivery = read(response, input);
                record.Usage = new TranslationCallUsage(response.Usage, delivery.WebSearchCalls);
                record.Outcome = delivery.Errors.Count == 0 ? TranslationCallOutcome.Accepted : TranslationCallOutcome.PartiallyRejected;
                if (delivery.Errors.Count > 0)
                    record.Rejections.Add(new TranslationCallRejection { Reasons = delivery.Errors });
                this.RecordCall(record);

                if (delivery.WebSearchCalls > 0)
                {
                    lock (this.StateLock)
                    {
                        this._task.Analysis.WebSearchUsed = true;
                    }
                }
                if (delivery.Errors.Count == 0)
                    return delivery;

                errors = delivery.Errors;
                this.AppendLog(AppText.F(TEXT_PREFIX + ".deliveryRejected", AppText.T(TEXT_PREFIX + ".calls.kind." + kind), round,
                    string.Join(", ", TranslationValidationIssue.ReadCodes(errors).ConvertAll(c => AppText.T(TranslationValidationIssue.REASON_KEY_PREFIX + c)))));
            }

            throw new AiServiceException(AiErrorKind.InvalidResponse, AppText.F(TEXT_PREFIX + ".deliveryInvalid", TranslationRequestBuilder.MAX_ROUNDS,
                string.Join(", ", TranslationValidationIssue.ReadCodes(errors).ConvertAll(c => AppText.T(TranslationValidationIssue.REASON_KEY_PREFIX + c)))));
        }

        /// <summary>
        /// Riga del registro di un tentativo di trasporto
        /// </summary>
        /// <param name="attempt">Tentativo arrivato al servizio</param>
        /// <param name="kind">Tipo di chiamata</param>
        /// <param name="fileId">File della chiamata</param>
        /// <param name="cues">Battute mandate</param>
        /// <param name="round">Giro di correzione</param>
        /// <returns>Riga da completare con l'esito</returns>
        private TranslationCallRecord CreateCallRecord(TranslationTransportAttempt attempt, TranslationCallKind kind, string fileId, int? cues, int round)
        {
            TranslationCallRecord record = TranslationCallRecord.FromAttempt(attempt, kind, fileId == TranslationSessionKey.NO_FILE ? null : fileId);
            record.RequestedIds = cues;
            record.Round = round;
            return record;
        }

        /// <summary>
        /// Accoda una riga al registro delle chiamate del lavoro, su disco e nel pannello
        /// </summary>
        /// <param name="record">Riga da registrare</param>
        private void RecordCall(TranslationCallRecord record)
        {
            lock (this.StateLock)
            {
                record.CallSeq = this._calls.Count > 0 ? this._calls[this._calls.Count - 1].CallSeq + 1 : 1;
                this._store.AppendCall(this._task.Id, record);
                this._calls.Add(record);
                this._task.Analysis.CallSeqs.Add(record.CallSeq);
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Salva il lavoro aperto; quello dell'impostazione di un Project vive solo in memoria
        /// </summary>
        private void SaveTask()
        {
            if (!this._draft)
                this._store.Save(this._task);
        }

        /// <summary>
        /// Chiude l'impostazione di un Project; da chiamare sotto StateLock
        /// </summary>
        private void EndDraft()
        {
            this._draft = false;
            this._taskBeforeProject = "";
            this._draftGlossary = null;
        }

        /// <summary>
        /// Prepara un file del lavoro prima dell'analisi, coi tipi riconosciuti e le impronte aggiornate, e ne tiene il documento
        /// </summary>
        /// <param name="file">File del lavoro</param>
        private void PrepareFile(TranslationTaskFile file)
        {
            SubtitleTranslationDocument document = TranslationFilePreparer.Prepare(file, this._task.Styles, this._task.Stretches, false);
            if (document != null)
            {
                this._documents[file.Id] = document;
            }
            else
            {
                this._documents.Remove(file.Id);
            }
        }

        /// <summary>
        /// Allinea la tabella degli stili ai file letti finché i tipi non sono riconosciuti: una combinazione nuova entra senza tipo,
        /// una che non compare più esce solo con tutti i file letti, perché un file rifiutato per poco non la perda
        /// </summary>
        /// <returns>True se la tabella è cambiata</returns>
        private bool SyncStyles()
        {
            if (this._task.Stretches != null)
                return false;

            List<SubtitleStyleUsage> usages = this.GetStyleUsages();
            bool changed = false;
            foreach (SubtitleStyleUsage usage in usages)
            {
                if (this._task.Styles.Exists(s => usage.Is(s.Name, s.Actor, s.Effect)))
                    continue;

                this._task.Styles.Add(new TranslationTaskStyle { Name = usage.Name, Actor = usage.Actor, Effect = usage.Effect });
                changed = true;
            }
            if (this._documents.Count == this._task.Files.Count)
                changed |= this._task.Styles.RemoveAll(s => !usages.Exists(u => u.Is(s.Name, s.Actor, s.Effect))) > 0;

            return changed;
        }

        /// <summary>
        /// Uso di ogni combinazione di stile, attore ed effetto sommato sui file letti, nell'ordine dei file e della prima riga
        /// </summary>
        /// <returns>Combinazioni coi totali</returns>
        private List<SubtitleStyleUsage> GetStyleUsages()
        {
            List<SubtitleStyleUsage> usages = new List<SubtitleStyleUsage>();
            foreach (TranslationTaskFile file in this._task.Files)
            {
                SubtitleTranslationDocument document;
                if (!this._documents.TryGetValue(file.Id, out document))
                    continue;

                foreach (SubtitleStyleUsage usage in document.Styles)
                {
                    SubtitleStyleUsage total = usages.Find(u => u.Is(usage.Name, usage.Actor, usage.Effect));
                    if (total == null)
                    {
                        total = new SubtitleStyleUsage(usage.Name, usage.Actor, usage.Effect);
                        usages.Add(total);
                    }
                    total.Texts.AddRange(usage.Texts);
                }
            }

            return usages;
        }

        /// <summary>
        /// Documenti dei file preparati, nell'ordine del lavoro
        /// </summary>
        /// <returns>Identificativo e documento di ogni file valido</returns>
        private List<KeyValuePair<string, SubtitleTranslationDocument>> GetDocuments()
        {
            List<KeyValuePair<string, SubtitleTranslationDocument>> documents = new List<KeyValuePair<string, SubtitleTranslationDocument>>();
            foreach (TranslationTaskFile file in this._task.Files)
            {
                SubtitleTranslationDocument document;
                if (this._documents.TryGetValue(file.Id, out document))
                    documents.Add(new KeyValuePair<string, SubtitleTranslationDocument>(file.Id, document));
            }

            return documents;
        }

        /// <summary>
        /// File preparati del lavoro, nell'ordine del lavoro, con le etichette dei messaggi
        /// </summary>
        /// <returns>File validi</returns>
        private List<GlossaryEpisode> GetEpisodes()
        {
            List<GlossaryEpisode> episodes = new List<GlossaryEpisode>();
            foreach (TranslationTaskFile file in this._task.Files)
            {
                SubtitleTranslationDocument document;
                if (this._documents.TryGetValue(file.Id, out document))
                    episodes.Add(new GlossaryEpisode(file.Id, "ep" + (episodes.Count + 1).ToString(CultureInfo.InvariantCulture), Path.GetFileName(file.Path), document.Cues));
            }

            return episodes;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Lavoro aperto, null nell'elenco dei lavori
        /// </summary>
        public TranslationTask CurrentTask
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._task;
                }
            }
        }

        /// <summary>
        /// L'elenco dei file cambia solo con un lavoro aperto della card e prima dell'analisi: quello di un Project nasce completo
        /// </summary>
        protected override bool AcceptsListChanges
        {
            get { return this._task != null && this._task.Analysis == null && this._task.Owner == null && !this._draft; }
        }

        /// <summary>
        /// True con i tipi del lavoro riconosciuti; chiamato sotto StateLock
        /// </summary>
        private bool KindsSettled
        {
            get
            {
                return this._task.Stretches != null;
            }
        }

        /// <summary>
        /// True con la card aperta da un Project sulla sua impostazione
        /// </summary>
        public bool InProject
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._draft;
                }
            }
        }

        /// <summary>
        /// True quando l'analisi è partita: la lista dei file e le lingue non cambiano più
        /// </summary>
        public bool FilesLocked
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._task != null && this._task.Analysis != null;
                }
            }
        }

        /// <summary>
        /// True se l'analisi può partire, riprendere o riprovare: con tutti i file del lavoro letti, anche alla ripresa
        /// </summary>
        public bool CanStartAnalysis
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._task != null && !this.IsBusy && !string.IsNullOrEmpty(this._task.SourceLanguage) && !string.IsNullOrEmpty(this._task.TargetLanguage) &&
                        this._documents.Count > 0 && !this._task.Files.Exists(f => !string.IsNullOrEmpty(f.RejectedReason)) &&
                        (this._task.Analysis == null || this._task.Analysis.Status == TranslationAnalysisStatus.Stopped);
                }
            }
        }

        /// <summary>
        /// True se il glossario si può caricare o togliere: fino all'approvazione e prima del giro, con le lingue scelte
        /// </summary>
        public bool CanImportGlossary
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._task != null && this._job == null && !string.IsNullOrEmpty(this._task.SourceLanguage) && !string.IsNullOrEmpty(this._task.TargetLanguage) &&
                        (this._task.Glossary == null || this._task.Glossary.Status != GlossaryStatus.Approved) &&
                        (this._task.Analysis == null || this._task.Analysis.Status != TranslationAnalysisStatus.Running);
                }
            }
        }

        /// <summary>
        /// True se il glossario proposto si può approvare, o quello approvato avviare, finché il giro non c'è, o se quello cambiato
        /// nella pausa della traduzione si può approvare di nuovo: nessun termine con originale o resa vuota
        /// </summary>
        public bool CanApprove
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._task != null && !this.IsBusy && this._task.Analysis != null && this._task.Analysis.Status == TranslationAnalysisStatus.Completed &&
                        this._task.Glossary != null && !this.GlossaryLocked && (this._job == null || this._task.Glossary.Status == GlossaryStatus.Draft) &&
                        !this._task.Glossary.Terms.Exists(t => t.IsIncomplete());
                }
            }
        }

        /// <summary>
        /// True se il glossario non si modifica: col giro avviato, salvo nella pausa della traduzione
        /// </summary>
        public bool GlossaryLocked
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._job != null && !(this._job.Phase == TranslationJobPhase.Translation && this._job.Status == TranslationJobStatus.Paused);
                }
            }
        }

        /// <summary>
        /// Job del giro del lavoro aperto, null prima dell'avvio del giro
        /// </summary>
        public TranslationJob Job
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._job;
                }
            }
        }

        /// <summary>
        /// True se il giro può partire o riprendere: glossario approvato e file preparati; col job, la traduzione con file non
        /// conclusi, anche bloccati, o la revisione AI senza lavoro in corso né file bloccati
        /// </summary>
        public bool CanStartJob
        {
            get
            {
                lock (this.StateLock)
                {
                    if (this._task == null || this.IsBusy || this._task.Glossary == null || this._task.Glossary.Status != GlossaryStatus.Approved)
                        return false;

                    if (this._job == null)
                        return this._documents.Count == this._task.Files.Count && this._task.Files.Count > 0;

                    if (this._job.Phase == TranslationJobPhase.Review)
                        return this._job.Status != TranslationJobStatus.Running && !this.HasBlockedFiles;

                    return this._job.Phase == TranslationJobPhase.Translation && this._job.FileIds.Exists(id => this._jobFiles[id].TranslationStatus != TranslationFileStatus.Completed);
                }
            }
        }

        /// <summary>
        /// True se un file del job è bloccato dal sorgente mancante o cambiato: dopo la traduzione il giro aspetta che l'utente lo
        /// ricominci o lo tolga
        /// </summary>
        public bool HasBlockedFiles
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._job != null && this._job.FileIds.Exists(id => this._jobFiles[id].TranslationStatus == TranslationFileStatus.Blocked);
                }
            }
        }

        /// <summary>
        /// True nella revisione dell'utente con la card libera: le battute si modificano e i sottotitoli si esportano
        /// </summary>
        public bool CanEditCues
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._job != null && !this.IsBusy && this._job.Phase == TranslationJobPhase.UserReview && this._job.Status == TranslationJobStatus.Idle;
                }
            }
        }

        /// <summary>
        /// Modalità dell'accesso configurato
        /// </summary>
        private AiConnectionMode AccessMode
        {
            get { return this._credentialService.Load().Mode; }
        }

        /// <summary>
        /// True se il giro può chiamare il modello con l'accesso configurato
        /// </summary>
        public bool IsAccessConfigured
        {
            get { return this._providerFactory.IsAccessConfigured; }
        }

        /// <summary>
        /// Frase dell'attesa durante l'analisi
        /// </summary>
        public string Phrase
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._phrase;
                }
            }
        }

        /// <summary>
        /// Riga secondaria dell'attesa: con una chiamata in corso il suo ultimo evento e il modello, preceduti dal file quando le
        /// chiamate in corso sono più di una
        /// </summary>
        public string Detail
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._liveLatest == null ? this._detail : this.DescribeLiveCall();
                }
            }
        }

        /// <summary>
        /// Inizio della chiamata mostrata nell'attesa, in UTC; null senza chiamate in corso
        /// </summary>
        public DateTime? CallStartedAt
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._liveLatest != null ? this._liveLatest.StartedAt : null;
                }
            }
        }

        #endregion

        #region Classi annidate

        /// <summary>
        /// Chiamata al modello in corso, per la riga secondaria dell'attesa
        /// </summary>
        private sealed class LiveCall
        {
            /// <summary>
            /// Costruttore
            /// </summary>
            /// <param name="fileName">Nome del file, vuoto per le chiamate su più file</param>
            public LiveCall(string fileName)
            {
                this.FileName = fileName;
                this.StartedAt = DateTime.UtcNow;
                this.UpdatedAt = this.StartedAt;
                this.Text = "";
            }

            /// <summary>
            /// Nome del file, vuoto per le chiamate su più file
            /// </summary>
            public string FileName { get; }

            /// <summary>
            /// Inizio della chiamata, in UTC
            /// </summary>
            public DateTime StartedAt { get; }

            /// <summary>
            /// Ultimo evento, in UTC
            /// </summary>
            public DateTime UpdatedAt { get; set; }

            /// <summary>
            /// Ultimo evento col modello, nella lingua dell'interfaccia
            /// </summary>
            public string Text { get; set; }
        }

        #endregion
    }

    /// <summary>
    /// Motivo per cui un comando della traduzione non parte, con titolo e testo del toast
    /// </summary>
    public sealed class TranslationRefusal
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="title">Titolo</param>
        /// <param name="message">Motivo</param>
        public TranslationRefusal(string title, string message)
        {
            this.Title = title;
            this.Message = message;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Rifiuto di un comando che lo stato del lavoro o la card occupata non permettono
        /// </summary>
        /// <returns>Rifiuto</returns>
        public static TranslationRefusal NotAllowed()
        {
            return new TranslationRefusal(AppText.T("web.toolbox.subtitleTranslation.notifyNotAllowed"), "");
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Titolo del toast
        /// </summary>
        public string Title { get; }

        /// <summary>
        /// Motivo, vuoto se il titolo basta
        /// </summary>
        public string Message { get; }

        #endregion
    }

    /// <summary>
    /// Fine di una fase del giro, o fermata del giro nella fase del job
    /// </summary>
    public sealed class TranslationPhaseResult
    {
        #region Proprietà

        /// <summary>
        /// Job del giro
        /// </summary>
        public TranslationJob Job { get; set; }

        /// <summary>
        /// Fase finita o fermata
        /// </summary>
        public TranslationJobPhase Phase { get; set; }

        /// <summary>
        /// Blocchi scelti dalla revisione AI
        /// </summary>
        public int ReviewBlocks { get; set; }

        /// <summary>
        /// Battute corrette dalla revisione AI
        /// </summary>
        public int Corrected { get; set; }

        /// <summary>
        /// Battute che la revisione AI non ha potuto rivedere
        /// </summary>
        public int NotReviewed { get; set; }

        /// <summary>
        /// Fermata del giro nella fase, null per la fase conclusa
        /// </summary>
        public TranslationStop Stop { get; set; }

        #endregion
    }

    /// <summary>
    /// Riga della griglia dei file: un file del lavoro
    /// </summary>
    public sealed class TranslationFileRecord : ToolboxRecord
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="file">File del lavoro</param>
        public TranslationFileRecord(TranslationTaskFile file) : base(file.Path, file.SizeBytes)
        {
            this.File = file;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// File del lavoro
        /// </summary>
        public TranslationTaskFile File { get; }

        #endregion
    }
}
