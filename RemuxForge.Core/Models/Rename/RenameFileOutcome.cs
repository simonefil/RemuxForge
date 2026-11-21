namespace RemuxForge.Core.Models
{
    /// <summary>
    /// Esito della rinomina di un file
    /// </summary>
    public class RenameFileOutcome
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="originalFullPath">Percorso del file prima della rinomina</param>
        /// <param name="targetFullPath">Percorso chiesto dalla rinomina</param>
        /// <param name="errorMessage">Motivo per cui il file non è stato rinominato, vuoto se è stato rinominato</param>
        public RenameFileOutcome(string originalFullPath, string targetFullPath, string errorMessage)
        {
            this.OriginalFullPath = originalFullPath;
            this.TargetFullPath = targetFullPath;
            this.ErrorMessage = errorMessage;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Percorso del file prima della rinomina
        /// </summary>
        public string OriginalFullPath { get; }

        /// <summary>
        /// Percorso chiesto dalla rinomina
        /// </summary>
        public string TargetFullPath { get; }

        /// <summary>
        /// Motivo per cui il file non è stato rinominato, vuoto se è stato rinominato
        /// </summary>
        public string ErrorMessage { get; }

        /// <summary>
        /// True se il file ora sta al percorso chiesto
        /// </summary>
        public bool Renamed
        {
            get { return this.ErrorMessage.Length == 0; }
        }

        #endregion
    }
}
