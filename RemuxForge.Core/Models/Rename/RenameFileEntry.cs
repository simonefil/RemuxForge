using System;

namespace RemuxForge.Core.Models
{
    /// <summary>
    /// File sorgente per Advanced Rename
    /// </summary>
    public class RenameFileEntry
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public RenameFileEntry()
        {
            this.Name = "";
            this.FullPath = "";
            this.LastModified = DateTime.MinValue;
            this.MediaInfo = null;
            this.MediaInfoError = "";
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Nome file
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Percorso completo
        /// </summary>
        public string FullPath { get; set; }

        /// <summary>
        /// Data ultima modifica
        /// </summary>
        public DateTime LastModified { get; set; }

        /// <summary>
        /// Dati tecnici letti con MediaInfo per i segnaposto tecnici, null finché non sono stati letti
        /// </summary>
        public MkvMetadataFileInfo MediaInfo { get; set; }

        /// <summary>
        /// Motivo per cui MediaInfo non ha letto il file, vuoto se non c'è stato errore
        /// </summary>
        public string MediaInfoError { get; set; }

        #endregion
    }
}
