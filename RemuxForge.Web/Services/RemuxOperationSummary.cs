using RemuxForge.Core.Models;
using System.Collections.Generic;

namespace RemuxForge.Web.Services
{
    /// <summary>
    /// Operazione lunga del Remux
    /// </summary>
    public enum RemuxOperationKind
    {
        /// <summary>Analisi degli episodi</summary>
        Analysis,

        /// <summary>Mux degli episodi</summary>
        Merge
    }

    /// <summary>
    /// Esito di un'analisi o di un mux del Remux sul lotto di episodi con cui è partita
    /// </summary>
    public class RemuxOperationSummary
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="kind">Operazione</param>
        /// <param name="stopped">True se l'utente l'ha fermata</param>
        /// <param name="failureMessage">Messaggio dell'eccezione che l'ha interrotta, vuoto senza</param>
        /// <param name="elapsedMs">Durata in millisecondi</param>
        private RemuxOperationSummary(RemuxOperationKind kind, bool stopped, string failureMessage, long elapsedMs)
        {
            this.Kind = kind;
            this.Stopped = stopped;
            this.FailureMessage = failureMessage;
            this.ElapsedMs = elapsedMs;
            this.Waiting = new List<string>();
            this.Errors = new List<string>();
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Operazione
        /// </summary>
        public RemuxOperationKind Kind { get; }

        /// <summary>
        /// True se l'utente l'ha fermata
        /// </summary>
        public bool Stopped { get; }

        /// <summary>
        /// Messaggio dell'eccezione che l'ha interrotta, vuoto senza
        /// </summary>
        public string FailureMessage { get; }

        /// <summary>
        /// Durata in millisecondi
        /// </summary>
        public long ElapsedMs { get; }

        /// <summary>
        /// Episodi analizzati nell'analisi, completati nel mux
        /// </summary>
        public int Completed { get; private set; }

        /// <summary>
        /// Episodi esclusi che l'analisi ha saltato
        /// </summary>
        public int Skipped { get; private set; }

        /// <summary>
        /// Episodi con la mappa candidata da rivedere nell'editor
        /// </summary>
        public List<string> Waiting { get; }

        /// <summary>
        /// Episodi in errore, ciascuno con il motivo
        /// </summary>
        public List<string> Errors { get; }

        /// <summary>
        /// True se l'eccezione ha interrotto l'operazione o un episodio è in errore
        /// </summary>
        public bool HasErrors { get { return this.FailureMessage.Length > 0 || this.Errors.Count > 0; } }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Riepiloga lo stato dei record del lotto alla fine dell'operazione; da chiamare sotto il lock di stato. Nell'analisi un
        /// errore con la mappa candidata attende l'utente nell'editor e un episodio escluso resta saltato; nel mux un episodio escluso
        /// conta fra gli errori con il suo motivo
        /// </summary>
        /// <param name="kind">Operazione</param>
        /// <param name="records">Record con cui l'operazione è partita</param>
        /// <param name="stopped">True se l'utente l'ha fermata</param>
        /// <param name="failureMessage">Messaggio dell'eccezione che l'ha interrotta, vuoto senza</param>
        /// <param name="elapsedMs">Durata in millisecondi</param>
        /// <returns>Riepilogo</returns>
        public static RemuxOperationSummary Of(RemuxOperationKind kind, List<FileProcessingRecord> records, bool stopped, string failureMessage, long elapsedMs)
        {
            RemuxOperationSummary summary = new RemuxOperationSummary(kind, stopped, failureMessage != null ? failureMessage : "", elapsedMs);

            foreach (FileProcessingRecord record in records)
            {
                if (record.Status == (kind == RemuxOperationKind.Analysis ? FileStatus.Analyzed : FileStatus.Done))
                    summary.Completed++;
                else if (kind == RemuxOperationKind.Analysis && record.Status == FileStatus.Skipped)
                    summary.Skipped++;
                else if (kind == RemuxOperationKind.Analysis && record.Status == FileStatus.Error && record.DeepAnalysisMap != null)
                    summary.Waiting.Add(record.SourceFileName);
                else if (record.Status == FileStatus.Skipped || record.Status == FileStatus.Error || record.Status == FileStatus.MuxError)
                {
                    string reason = record.Status == FileStatus.Skipped ? record.SkipReason : record.ErrorMessage;
                    summary.Errors.Add(string.IsNullOrEmpty(reason) ? record.SourceFileName : record.SourceFileName + ": " + reason);
                }
            }

            return summary;
        }

        #endregion
    }
}
