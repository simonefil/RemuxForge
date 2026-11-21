using RemuxForge.Core.Toolbox.SubtitleTranslation;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Traduzione di una corsia: l'impostazione salvata dalla card Traduzione e il lavoro che il giro crea con i sottotitoli estratti
    /// </summary>
    public class ProjectTranslationConfiguration
    {
        #region Proprietà

        /// <summary>
        /// Identificativo dello step nella corsia
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Impostazione del lavoro, glossario caricato compreso
        /// </summary>
        public TranslationTaskSettings Settings { get; set; } = new TranslationTaskSettings();

        /// <summary>
        /// Lavoro di traduzione creato dal giro, vuoto finché il lavoro non nasce
        /// </summary>
        public string TaskId { get; set; } = "";

        #endregion
    }
}
