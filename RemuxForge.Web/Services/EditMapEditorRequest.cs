using RemuxForge.Core.Models;
using System;

namespace RemuxForge.Web.Services
{
    /// <summary>
    /// Apertura dell'editor EditMap su un record di un ospite: il record con il suo indice, le opzioni con cui è stato sincronizzato e
    /// l'applicazione della mappa corretta
    /// </summary>
    public sealed class EditMapEditorRequest
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="host">Ospite del record</param>
        /// <param name="recordIndex">Indice del record nell'ospite</param>
        /// <param name="record">Record da correggere</param>
        /// <param name="options">Opzioni con cui il record è stato sincronizzato</param>
        /// <param name="verificationOnly">True per il solo controllo del frame-sync, senza operazioni da applicare</param>
        /// <param name="apply">Applicazione della mappa corretta con le durate lette dall'editor: errore, vuoto se applicata</param>
        public EditMapEditorRequest(IEditMapEditorHost host, int recordIndex, FileProcessingRecord record, Options options, bool verificationOnly,
            Func<(EditMap Map, double SourceDurationMs, double LanguageDurationMs, double SourceTailToleranceMs), string> apply)
        {
            this.Host = host;
            this.RecordIndex = recordIndex;
            this.Record = record;
            this.Options = options;
            this.VerificationOnly = verificationOnly;
            this.Apply = apply;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Ospite del record
        /// </summary>
        public IEditMapEditorHost Host { get; }

        /// <summary>
        /// Indice del record nell'ospite
        /// </summary>
        public int RecordIndex { get; }

        /// <summary>
        /// Record da correggere
        /// </summary>
        public FileProcessingRecord Record { get; }

        /// <summary>
        /// Opzioni con cui il record è stato sincronizzato
        /// </summary>
        public Options Options { get; }

        /// <summary>
        /// True per il solo controllo del frame-sync
        /// </summary>
        public bool VerificationOnly { get; }

        /// <summary>
        /// Applicazione della mappa corretta: errore, vuoto se applicata
        /// </summary>
        public Func<(EditMap Map, double SourceDurationMs, double LanguageDurationMs, double SourceTailToleranceMs), string> Apply { get; }

        #endregion
    }
}
