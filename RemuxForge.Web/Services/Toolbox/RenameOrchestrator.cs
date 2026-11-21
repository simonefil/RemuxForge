using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using RemuxForge.Core.Rename;
using RemuxForge.Core.Toolbox.Common;
using System;
using System.Collections.Generic;
using System.IO;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Orchestratore WebUI della rinomina: elenco dei video, pila dei metodi con la sua anteprima e rinomina del lotto in background
    /// </summary>
    public sealed class RenameOrchestrator : ToolboxBatchOrchestratorBase<RenameRecord>
    {
        #region Variabili di classe

        /// <summary>
        /// Metodi applicati in ordine a ogni nome
        /// </summary>
        private readonly List<RenameMethod> _methods;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public RenameOrchestrator() : base("web.toolbox.rename")
        {
            this._methods = new List<RenameMethod>();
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
                entry.Name = Path.GetFileName(record.InputPath);
                entry.LastModified = File.Exists(record.InputPath) ? File.GetLastWriteTime(record.InputPath) : DateTime.MinValue;
                entries.Add(entry);
            }

            return entries;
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
        /// True se la pila cambia almeno un nome e l'anteprima non ha conflitti né errori
        /// </summary>
        public override bool CanStart
        {
            get
            {
                lock (this.StateLock)
                {
                    if (this.IsBusy || this._methods.Count == 0)
                        return false;

                    List<RenamePreviewItem> preview = RenameEngine.GeneratePreview(this.BuildEntries(), this._methods);
                    return !preview.Exists(p => p.HasConflict || p.HasError) && preview.Exists(p => p.OriginalName != p.NewName);
                }
            }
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
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Esito dell'ultima rinomina: il percorso nuovo, oppure il motivo per cui il file è rimasto com'era
        /// </summary>
        public ToolboxItemResult Result { get; set; }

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
