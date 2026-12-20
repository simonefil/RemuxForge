namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Richiesta di un Project di aprire la card Traduzione sul suo lavoro, sul file di un episodio
    /// </summary>
    public sealed class ProjectTranslationRequest
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="taskId">Lavoro di traduzione</param>
        /// <param name="fileId">File dell'episodio nel lavoro</param>
        public ProjectTranslationRequest(string taskId, string fileId)
        {
            this.TaskId = taskId;
            this.FileId = fileId;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Lavoro di traduzione
        /// </summary>
        public string TaskId { get; }

        /// <summary>
        /// File dell'episodio nel lavoro
        /// </summary>
        public string FileId { get; }

        #endregion
    }
}
