using RemuxForge.Core.Configuration;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Metadata;
using RemuxForge.Core.Models;
using RemuxForge.Core.Rename;
using RemuxForge.Core.Toolbox.Common;
using System;
using System.Collections.Generic;
using System.IO;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Orchestratore WebUI della rinomina: elenco dei video, pila dei metodi con la sua anteprima, lettura dei dati tecnici quando la
    /// pila li chiede e rinomina del lotto in background
    /// </summary>
    public sealed class RenameOrchestrator : ToolboxBatchOrchestratorBase<RenameRecord>
    {
        #region Variabili di classe

        /// <summary>
        /// Metodi applicati in ordine a ogni nome
        /// </summary>
        private readonly List<RenameMethod> _methods;

        /// <summary>
        /// Pila della card messa da parte mentre la card mostra i file di un Project, null fuori dal Project
        /// </summary>
        private List<RenameMethod> _methodsBeforeProject;

        /// <summary>
        /// Titolo dell'abbinamento unico del Project, per il metodo Catalogo
        /// </summary>
        private string _projectCatalogTitle;

        /// <summary>
        /// Valori del catalogo per nome previsto dei file del Project, per il metodo Catalogo
        /// </summary>
        private Dictionary<string, Dictionary<string, string>> _projectCatalogValues;

        /// <summary>
        /// Nome previsto del file dell'episodio su cui il Project ha aperto la card, vuoto altrimenti
        /// </summary>
        private string _focusPath;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public RenameOrchestrator() : base("web.toolbox.rename")
        {
            this._methods = new List<RenameMethod>();
            this._methodsBeforeProject = null;
            this._projectCatalogTitle = "";
            this._projectCatalogValues = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            this._focusPath = "";
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Restituisce una copia della pila dei metodi
        /// </summary>
        /// <returns>Metodi nell'ordine di applicazione</returns>
        public List<RenameMethod> GetMethods()
        {
            lock (this.StateLock)
            {
                return new List<RenameMethod>(this._methods);
            }
        }

        /// <summary>
        /// Accoda un metodo alla pila
        /// </summary>
        /// <param name="method">Metodo da accodare</param>
        public void AddMethod(RenameMethod method)
        {
            this.ChangeMethods(() => this._methods.Add(method));
            this.ReadMediaInfo(null);
        }

        /// <summary>
        /// Legge in background i dati tecnici dei file non ancora letti, se la pila o il metodo che si sta impostando usano un
        /// segnaposto tecnico; ogni file si legge una volta sola
        /// </summary>
        /// <param name="pending">Metodo non ancora accodato, null per la sola pila</param>
        public void ReadMediaInfo(RenameMethod pending)
        {
            lock (this.StateLock)
            {
                List<RenameMethod> methods = new List<RenameMethod>(this._methods);

                if (pending != null)
                    methods.Add(pending);
                if (!this.IsBusy && RenameMediaPlaceholders.UsesAny(methods) && this.Records.Exists(r => r.IsMediaInfoPending))
                    this.TryRunExclusive(this.ReadWorker);
            }
        }

        /// <summary>
        /// Toglie un metodo dalla pila
        /// </summary>
        /// <param name="index">Posizione del metodo</param>
        public void RemoveMethod(int index)
        {
            this.ChangeMethods(() =>
            {
                if (index >= 0 && index < this._methods.Count)
                    this._methods.RemoveAt(index);
            });
        }

        /// <summary>
        /// Duplica un metodo subito dopo di sé
        /// </summary>
        /// <param name="index">Posizione del metodo</param>
        public void DuplicateMethod(int index)
        {
            this.ChangeMethods(() =>
            {
                if (index >= 0 && index < this._methods.Count)
                    this._methods.Insert(index + 1, this._methods[index].Clone());
            });
        }

        /// <summary>
        /// Scambia un metodo con il vicino sopra o sotto
        /// </summary>
        /// <param name="index">Posizione del metodo</param>
        /// <param name="offset">-1 per salire, 1 per scendere</param>
        public void MoveMethod(int index, int offset)
        {
            this.ChangeMethods(() =>
            {
                int other = index + offset;
                if (index < 0 || index >= this._methods.Count || other < 0 || other >= this._methods.Count)
                    return;

                RenameMethod moved = this._methods[index];
                this._methods[index] = this._methods[other];
                this._methods[other] = moved;
            });
        }

        /// <summary>
        /// Anteprima dell'elenco con la pila e, in coda, il metodo che si sta impostando
        /// </summary>
        /// <param name="pending">Metodo non ancora accodato, null per la sola pila</param>
        /// <returns>Una riga per file, nell'ordine dell'elenco</returns>
        public List<RenameRow> GetRows(RenameMethod pending)
        {
            lock (this.StateLock)
            {
                List<RenameMethod> methods = new List<RenameMethod>(this._methods);
                List<RenamePreviewItem> preview;
                List<RenameRow> rows = new List<RenameRow>();

                if (pending != null)
                    methods.Add(pending);

                preview = RenameEngine.GeneratePreview(this.BuildEntries(), methods);
                for (int i = 0; i < preview.Count; i++)
                    rows.Add(new RenameRow(this.Records[i], preview[i]));

                return rows;
            }
        }

        /// <summary>
        /// Mostra i file di un Project al posto dell'elenco della card, che resta bloccato: ogni riga ha il nome che il Project darà al file
        /// e il file reale, se esiste già, da cui leggere i dati tecnici. La pila della card si mette da parte e prende il posto la pila
        /// del Project
        /// </summary>
        /// <param name="files">Nome previsto e file reale di ogni episodio, vuoto se il file non esiste ancora</param>
        /// <param name="methods">Pila del Project con i valori del catalogo</param>
        /// <param name="catalogTitle">Titolo dell'abbinamento unico del Project</param>
        /// <param name="catalogValues">Valori del catalogo per nome previsto</param>
        /// <param name="focusPath">Nome previsto dell'episodio su cui la card si apre, vuoto in configurazione</param>
        /// <param name="logLine">Riga di log, vuota per nessuna</param>
        public void LoadProjectFiles(List<(string Planned, string Current)> files, List<RenameMethod> methods, string catalogTitle,
            Dictionary<string, Dictionary<string, string>> catalogValues, string focusPath, string logLine)
        {
            lock (this.StateLock)
            {
                if (this.IsBusy)
                    return;
                if (this._methodsBeforeProject == null)
                    this._methodsBeforeProject = new List<RenameMethod>(this._methods);
                this.Records.Clear();
                foreach ((string planned, string current) in files)
                {
                    FileInfo info = new FileInfo(current.Length > 0 ? current : planned);
                    this.Records.Add(new RenameRecord(planned, info.Exists ? info.Length : 0) { CurrentPath = current });
                }
                this._methods.Clear();
                this._methods.AddRange(methods);
                this._projectCatalogTitle = catalogTitle;
                this._projectCatalogValues = catalogValues;
                this._focusPath = focusPath;
                if (RenameMediaPlaceholders.UsesAny(this._methods) && this.Records.Exists(r => r.IsMediaInfoPending))
                    this.TryRunExclusive(this.ReadWorker);
            }

            if (logLine.Length > 0)
                this.AppendLog(logLine);
            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Cambia l'abbinamento del Project nei metodi Catalogo della pila e in quello che si sta impostando
        /// </summary>
        /// <param name="catalogTitle">Titolo dell'abbinamento unico del Project</param>
        /// <param name="catalogValues">Valori del catalogo per nome previsto</param>
        public void SetProjectCatalog(string catalogTitle, Dictionary<string, Dictionary<string, string>> catalogValues)
        {
            this.ChangeMethods(() =>
            {
                this._projectCatalogTitle = catalogTitle;
                this._projectCatalogValues = catalogValues;
                foreach (RenameMethod method in this._methods.FindAll(item => item.MethodType == RenameMethodType.Catalog))
                {
                    method.CatalogTitle = catalogTitle;
                    method.CatalogValues = new Dictionary<string, Dictionary<string, string>>(catalogValues, StringComparer.Ordinal);
                }
            });
        }

        /// <summary>
        /// Esce dal Project: la card torna vuota con la sua pila di prima
        /// </summary>
        public void LeaveProjectFiles()
        {
            lock (this.StateLock)
            {
                if (this._methodsBeforeProject == null)
                    return;
                this.Records.Clear();
                this._methods.Clear();
                this._methods.AddRange(this._methodsBeforeProject);
                this._methodsBeforeProject = null;
                this._projectCatalogTitle = "";
                this._projectCatalogValues = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                this._focusPath = "";
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Rinomina i file che la pila cambia, in una chiamata sola. Anteprima e file si fissano sotto lo stesso lock della riserva
        /// </summary>
        public override void Start()
        {
            lock (this.StateLock)
            {
                if (!this.CanStart)
                    return;

                List<RenamePreviewItem> preview = RenameEngine.GeneratePreview(this.BuildEntries(), this._methods);
                List<RenameRecord> batch = new List<RenameRecord>(this.Records);
                this.TryRunExclusive(() => this.RenameWorker(batch, preview));
            }
        }

        #endregion

        #region Metodi protected

        /// <inheritdoc />
        protected override RenameRecord CreateRecord(string inputPath, long size)
        {
            return new RenameRecord(inputPath, size);
        }

        /// <summary>
        /// Rimette in lettura un file illeggibile o non letto che si aggiunge di nuovo
        /// </summary>
        /// <param name="record">File già in elenco</param>
        /// <returns>True se il file torna da leggere</returns>
        protected override bool Requeue(RenameRecord record)
        {
            if (record.MediaInfo != null)
                return false;

            record.MediaInfoError = "";
            return true;
        }

        /// <summary>
        /// Legge in background i dati tecnici dei file accodati quando la pila li chiede; la riserva avviene sotto il lock
        /// dell'accodamento e fuori dalla rinomina
        /// </summary>
        protected override void OnFilesAdded()
        {
            if (RenameMediaPlaceholders.UsesAny(this._methods))
                this.TryRunExclusive(this.ReadWorker);
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Cambia la pila fuori dalla rinomina e avvisa la pagina
        /// </summary>
        /// <param name="change">Modifica della pila; chiamata sotto StateLock</param>
        private void ChangeMethods(Action change)
        {
            lock (this.StateLock)
            {
                if (this.IsBusy)
                    return;
                change();
            }

            this.NotifyRecordsChanged();
        }

        /// <summary>
        /// Ingressi del motore dai file dell'elenco; da chiamare sotto StateLock
        /// </summary>
        /// <returns>Un ingresso per file, nell'ordine dell'elenco</returns>
        private List<RenameFileEntry> BuildEntries()
        {
            List<RenameFileEntry> entries = new List<RenameFileEntry>();

            foreach (RenameRecord record in this.Records)
            {
                RenameFileEntry entry = new RenameFileEntry();
                entry.FullPath = record.InputPath;
                entry.CurrentPath = record.CurrentPath;
                entry.Name = Path.GetFileName(record.InputPath);
                entry.LastModified = File.Exists(record.CurrentPath) ? File.GetLastWriteTime(record.CurrentPath) : DateTime.MinValue;
                entry.MediaInfo = record.MediaInfo;
                entry.MediaInfoError = record.MediaInfoError;
                entries.Add(entry);
            }

            return entries;
        }

        /// <summary>
        /// Worker della lettura dei dati tecnici: un file alla volta; un file che MediaInfo non legge resta in elenco con il motivo e la
        /// rinomina lo lascia com'è. Lo stop lascia da leggere i file non raggiunti
        /// </summary>
        private void ReadWorker()
        {
            List<RenameRecord> targets;
            MetadataMediaInfoReader reader;
            string mediaInfoPath = AppSettingsService.Instance.Settings.Tools.MediaInfoPath;
            int read = 0;
            int unreadable = 0;

            this.SetBusy(true, AppText.T(this.TextPrefix + ".reading"));
            try
            {
                lock (this.StateLock)
                {
                    targets = this.Records.FindAll(r => r.IsMediaInfoPending);
                }

                reader = new MetadataMediaInfoReader(mediaInfoPath);
                for (int i = 0; i < targets.Count && !this.StopRequested; i++)
                {
                    RenameRecord record = targets[i];
                    MkvMetadataFileInfo info = null;
                    string error = "";

                    this.ReportProgress(i, targets.Count, Path.GetFileName(record.CurrentPath));
                    try
                    {
                        info = reader.ReadFile(record.CurrentPath);
                    }
                    catch (Exception ex) when (this.IsOperationStopped(ex))
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                    }

                    lock (this.StateLock)
                    {
                        record.MediaInfo = info;
                        record.MediaInfoError = error;
                    }
                    if (info != null)
                        read++;
                    else
                    {
                        unreadable++;
                        this.AppendLog(AppText.F(this.TextPrefix + ".fileUnreadable", Path.GetFileName(record.CurrentPath), error));
                    }
                    this.NotifyRecordsChanged();
                }

                if (read + unreadable < targets.Count)
                    this.AppendLog(AppText.T(this.TextPrefix + ".readStopped"));
                else if (unreadable > 0)
                    this.AppendLog(AppText.F(this.TextPrefix + ".readCompletedWithErrors", read, unreadable));
                else
                    this.AppendLog(AppText.Count(this.TextPrefix + ".readCompleted", read));
            }
            catch (Exception ex)
            {
                this.AppendLog(AppText.F(this.TextPrefix + ".readError", ex.Message));
            }
            finally
            {
                this.SetBusy(false, "");
                this.NotifyRecordsChanged();
            }
        }

        /// <summary>
        /// Worker della rinomina: un file rinominato prende il posto della sua riga con il percorso nuovo, uno non rinominato resta
        /// con il motivo. Con almeno un file rinominato la pila si svuota, perché riapplicata ai nomi nuovi li cambierebbe ancora
        /// </summary>
        /// <param name="batch">File dell'elenco, nell'ordine dell'anteprima</param>
        /// <param name="preview">Anteprima fissata alla riserva</param>
        private void RenameWorker(List<RenameRecord> batch, List<RenamePreviewItem> preview)
        {
            int changed = preview.FindAll(p => p.OriginalName != p.NewName).Count;
            ToolboxBatchSummary summary = new ToolboxBatchSummary(this.TextPrefix, changed);

            this.SetBusy(true, AppText.T(this.TextPrefix + ".progress"));
            try
            {
                RenameExecutionResult result;
                Dictionary<string, RenameFileOutcome> outcomes = new Dictionary<string, RenameFileOutcome>(StringComparer.Ordinal);

                lock (this.StateLock)
                {
                    batch.ForEach(r => r.Result = new ToolboxItemResult());
                }
                this.AppendLog(AppText.Count(this.TextPrefix + ".batchStarted", changed));
                result = new RenameExecutionService().Execute(preview);
                foreach (RenameFileOutcome outcome in result.Files)
                    outcomes[outcome.OriginalFullPath] = outcome;

                for (int i = 0; i < batch.Count; i++)
                {
                    RenameFileOutcome outcome;
                    ToolboxItemResult itemResult;
                    string label = Path.GetFileName(batch[i].InputPath);

                    if (!outcomes.TryGetValue(batch[i].InputPath, out outcome))
                        continue;

                    itemResult = new ToolboxItemResult(outcome.Renamed ? ToolboxItemStatus.Done : ToolboxItemStatus.Failed);
                    if (outcome.Renamed)
                        itemResult.OutputPath = outcome.TargetFullPath;
                    else
                        itemResult.Message = outcome.ErrorMessage;

                    this.RecordResult(itemResult, label, this.TextPrefix + ".fileRenamed", summary, () =>
                    {
                        RenameRecord record = batch[i];

                        if (outcome.Renamed)
                        {
                            FileInfo info = new FileInfo(outcome.TargetFullPath);
                            record = new RenameRecord(info.FullName, info.Exists ? info.Length : 0);
                            record.MediaInfo = batch[i].MediaInfo;
                            this.Records[this.Records.IndexOf(batch[i])] = record;
                        }
                        record.Result = itemResult;
                    });
                }

                if (result.SuccessCount > 0)
                {
                    lock (this.StateLock)
                    {
                        this._methods.Clear();
                    }
                }
            }
            catch (Exception ex)
            {
                this.AppendLog(AppText.F(this.TextPrefix + ".batchError", ex.Message));
            }
            finally
            {
                this.FinishBatch(summary);
                this.NotifyRecordsChanged();
            }
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// True se la pila cambia almeno un nome, l'anteprima non ha conflitti né errori e i dati tecnici che la pila chiede sono letti.
        /// Con i file di un Project la rinomina la fa il Project
        /// </summary>
        public override bool CanStart
        {
            get
            {
                lock (this.StateLock)
                {
                    if (this.IsBusy || this._methods.Count == 0 || this._methodsBeforeProject != null)
                        return false;
                    if (RenameMediaPlaceholders.UsesAny(this._methods) && this.Records.Exists(r => r.IsMediaInfoPending))
                        return false;

                    List<RenamePreviewItem> preview = RenameEngine.GeneratePreview(this.BuildEntries(), this._methods);
                    return !preview.Exists(p => p.HasConflict || p.HasError) && preview.Exists(p => p.OriginalName != p.NewName);
                }
            }
        }

        /// <summary>
        /// True se la card mostra i file di un Project
        /// </summary>
        public bool InProject
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._methodsBeforeProject != null;
                }
            }
        }

        /// <summary>
        /// Titolo dell'abbinamento unico del Project, vuoto fuori dal Project
        /// </summary>
        public string ProjectCatalogTitle
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._projectCatalogTitle;
                }
            }
        }

        /// <summary>
        /// Valori del catalogo per nome previsto dei file del Project, vuoti fuori dal Project
        /// </summary>
        public Dictionary<string, Dictionary<string, string>> ProjectCatalogValues
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._projectCatalogValues;
                }
            }
        }

        /// <summary>
        /// Nome previsto del file dell'episodio su cui il Project ha aperto la card, vuoto altrimenti
        /// </summary>
        public string FocusPath
        {
            get
            {
                lock (this.StateLock)
                {
                    return this._focusPath;
                }
            }
        }

        /// <summary>
        /// Con i file di un Project l'elenco non cambia
        /// </summary>
        protected override bool AcceptsListChanges
        {
            get { return this._methodsBeforeProject == null; }
        }

        #endregion
    }

    /// <summary>
    /// Video nell'elenco della rinomina
    /// </summary>
    public sealed class RenameRecord : ToolboxRecord
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="inputPath">Percorso completo del file</param>
        /// <param name="size">Dimensione in byte</param>
        public RenameRecord(string inputPath, long size) : base(inputPath, size)
        {
            this.Result = new ToolboxItemResult();
            this.MediaInfo = null;
            this.MediaInfoError = "";
            this.CurrentPath = inputPath;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Esito dell'ultima rinomina: il percorso nuovo, oppure il motivo per cui il file è rimasto com'era
        /// </summary>
        public ToolboxItemResult Result { get; set; }

        /// <summary>
        /// Dati tecnici letti con MediaInfo, null finché non sono letti
        /// </summary>
        public MkvMetadataFileInfo MediaInfo { get; set; }

        /// <summary>
        /// Motivo per cui MediaInfo non ha letto il file, vuoto se non c'è stato errore
        /// </summary>
        public string MediaInfoError { get; set; }

        /// <summary>
        /// File reale da cui si leggono i dati tecnici: il file stesso, oppure, per un file di un Project, quello che porterà questo nome;
        /// vuoto per un file che non esiste ancora, i cui segnaposto tecnici restano scritti
        /// </summary>
        public string CurrentPath { get; set; }

        /// <summary>
        /// True se i dati tecnici non sono ancora stati letti né rifiutati
        /// </summary>
        public bool IsMediaInfoPending
        {
            get { return this.MediaInfo == null && this.MediaInfoError.Length == 0 && this.CurrentPath.Length > 0; }
        }

        #endregion
    }

    /// <summary>
    /// Riga dell'anteprima: il file dell'elenco e il nome che la pila gli dà
    /// </summary>
    public sealed class RenameRow
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="record">File dell'elenco</param>
        /// <param name="preview">Nome calcolato, con conflitti ed errori</param>
        public RenameRow(RenameRecord record, RenamePreviewItem preview)
        {
            this.Record = record;
            this.Preview = preview;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// File dell'elenco
        /// </summary>
        public RenameRecord Record { get; }

        /// <summary>
        /// Nome calcolato, con conflitti ed errori
        /// </summary>
        public RenamePreviewItem Preview { get; }

        /// <summary>
        /// True se la pila cambia il nome del file
        /// </summary>
        public bool IsChanged
        {
            get { return this.Preview.OriginalName != this.Preview.NewName; }
        }

        #endregion
    }
}
