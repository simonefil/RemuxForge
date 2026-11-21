using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using System.Collections.Generic;

namespace RemuxForge.Web.Services
{
    /// <summary>
    /// Lavoro della card Remux staccato con DetachWork: pipeline, episodi con le loro analisi, inventario applicato e opzioni, da
    /// riattaccare così com'è
    /// </summary>
    public sealed class RemuxWork
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="pipeline">Pipeline collegata alla card</param>
        /// <param name="records">Episodi</param>
        /// <param name="scannedFileCount">File sorgente trovati dall'ultima scansione</param>
        /// <param name="appliedSnapshotSignature">Firma dell'inventario applicato</param>
        /// <param name="options">Opzioni applicate</param>
        public RemuxWork(ProcessingPipeline pipeline, List<FileProcessingRecord> records, int scannedFileCount, string appliedSnapshotSignature, Options options)
        {
            this.Pipeline = pipeline;
            this.Records = records;
            this.ScannedFileCount = scannedFileCount;
            this.AppliedSnapshotSignature = appliedSnapshotSignature;
            this.Options = options;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Pipeline collegata alla card
        /// </summary>
        public ProcessingPipeline Pipeline { get; }

        /// <summary>
        /// Episodi con le loro analisi
        /// </summary>
        public List<FileProcessingRecord> Records { get; }

        /// <summary>
        /// File sorgente trovati dall'ultima scansione
        /// </summary>
        public int ScannedFileCount { get; }

        /// <summary>
        /// Firma dell'inventario applicato
        /// </summary>
        public string AppliedSnapshotSignature { get; }

        /// <summary>
        /// Opzioni applicate
        /// </summary>
        public Options Options { get; }

        #endregion
    }
}
