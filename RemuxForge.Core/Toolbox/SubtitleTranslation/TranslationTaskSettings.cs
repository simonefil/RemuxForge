using System.Collections.Generic;

namespace RemuxForge.Core.Toolbox.SubtitleTranslation
{
    /// <summary>
    /// Impostazione di un lavoro di traduzione che non è ancora nato: quello che la card imposta sul lavoro aperto, salvabile
    /// da chi crea il lavoro più tardi, glossario caricato compreso
    /// </summary>
    public class TranslationTaskSettings
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public TranslationTaskSettings()
        {
            this.Name = "";
            this.SourceLanguage = "";
            this.TargetLanguage = "";
            this.Context = "";
            this.ReviewMode = TranslationReviewMode.Full;
            this.Models = new TranslationPhaseModels
            {
                Analysis = TranslationPhaseModels.DEFAULT_MODEL,
                Translation = TranslationPhaseModels.DEFAULT_MODEL,
                Review = TranslationPhaseModels.DEFAULT_MODEL
            };
            this.ReasoningEfforts = new TranslationPhaseModels
            {
                Analysis = TranslationPhaseModels.DEFAULT_REASONING_EFFORT,
                Translation = TranslationPhaseModels.DEFAULT_REASONING_EFFORT,
                Review = TranslationPhaseModels.DEFAULT_REASONING_EFFORT
            };
            this.MaxParallelFiles = TranslationTaskOptions.DEFAULT_PARALLEL_FILES;
            this.GlossaryFileName = "";
            this.GlossaryContent = null;
            this.FileEncodings = new Dictionary<string, string>();
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Nome del lavoro
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Lingua d'origine ISO 639-2
        /// </summary>
        public string SourceLanguage { get; set; }

        /// <summary>
        /// Lingua d'arrivo ISO 639-2
        /// </summary>
        public string TargetLanguage { get; set; }

        /// <summary>
        /// Campo serie/contesto, anche vuoto
        /// </summary>
        public string Context { get; set; }

        /// <summary>
        /// Modalità della revisione AI
        /// </summary>
        public TranslationReviewMode ReviewMode { get; set; }

        /// <summary>
        /// Modello di ogni fase
        /// </summary>
        public TranslationPhaseModels Models { get; set; }

        /// <summary>
        /// Livello di ragionamento di ogni fase
        /// </summary>
        public TranslationPhaseModels ReasoningEfforts { get; set; }

        /// <summary>
        /// File tradotti in parallelo
        /// </summary>
        public int MaxParallelFiles { get; set; }

        /// <summary>
        /// Nome del file caricato con Importa glossario, vuoto senza caricamento
        /// </summary>
        public string GlossaryFileName { get; set; }

        /// <summary>
        /// Byte del glossario caricato, null senza caricamento: il lavoro nasce col glossario anche se il file non c'è più
        /// </summary>
        public byte[] GlossaryContent { get; set; }

        /// <summary>
        /// Codifica scelta per un sottotitolo che non è UTF-8, per percorso
        /// </summary>
        public Dictionary<string, string> FileEncodings { get; set; }

        #endregion
    }
}
