namespace RemuxForge.Core.Models
{
    /// <summary>
    /// Impostazioni con cui una Lang si allinea al Source: delay del Mux semplice, velocità e ritagli dell'analisi visiva, riempimento
    /// dei vuoti con l'audio Source e adattamento del canvas dei sottotitoli. Le tengono le opzioni della card Remux e il pannello Lang
    /// del Project
    /// </summary>
    public interface IRemuxLangSettings
    {
        #region Proprietà

        /// <summary>
        /// Delay dell'audio in ms con il Mux semplice
        /// </summary>
        int AudioDelay { get; set; }

        /// <summary>
        /// Delay dei sottotitoli in ms con il Mux semplice
        /// </summary>
        int SubtitleDelay { get; set; }

        /// <summary>
        /// Con la sincronizzazione automatica, prova per ogni episodio un delay costante prima dell'analisi del montaggio
        /// </summary>
        bool ConstantDelayFirst { get; set; }

        /// <summary>
        /// Correzione della velocità
        /// </summary>
        string SpeedCorrectionMode { get; set; }

        /// <summary>
        /// Fattore di velocità scelto a mano
        /// </summary>
        string ManualStretchFactor { get; set; }

        /// <summary>
        /// Ritaglio del Source per l'analisi visiva
        /// </summary>
        string AnalysisCropSourcePx { get; set; }

        /// <summary>
        /// Ritaglio della Lang per l'analisi visiva
        /// </summary>
        string AnalysisCropLanguagePx { get; set; }

        /// <summary>
        /// Soglia in ms dei vuoti riempiti dal Source
        /// </summary>
        int AudioSourceFillThresholdMs { get; set; }

        /// <summary>
        /// Lingua dell'audio Source del riempimento
        /// </summary>
        string AudioSourceFillLanguage { get; set; }

        /// <summary>
        /// Riempie l'inizio
        /// </summary>
        bool AudioSourceFillStart { get; set; }

        /// <summary>
        /// Riempie la fine
        /// </summary>
        bool AudioSourceFillEnd { get; set; }

        /// <summary>
        /// Riempie i vuoti inseriti
        /// </summary>
        bool AudioSourceFillInsertSilence { get; set; }

        /// <summary>
        /// Volume in dB dell'audio di riempimento
        /// </summary>
        double AudioSourceFillGainDb { get; set; }

        /// <summary>
        /// Adatta il canvas dei sottotitoli
        /// </summary>
        bool SubtitleCanvasRewrite { get; set; }

        #endregion

        #region Metodi statici

        /// <summary>
        /// True se il riempimento dal Source è acceso: un suo campo è impostato
        /// </summary>
        /// <param name="settings">Impostazioni della Lang</param>
        /// <returns>True con il riempimento acceso</returns>
        static bool HasSourceFill(IRemuxLangSettings settings)
        {
            return settings.AudioSourceFillThresholdMs > 0 || !string.IsNullOrEmpty(settings.AudioSourceFillLanguage) || settings.AudioSourceFillStart ||
                settings.AudioSourceFillEnd || settings.AudioSourceFillInsertSilence || settings.AudioSourceFillGainDb != 0;
        }

        /// <summary>
        /// Riempimento spento: soglia, lingua, volume e posizioni tornano vuoti
        /// </summary>
        /// <param name="settings">Impostazioni della Lang</param>
        static void ClearSourceFill(IRemuxLangSettings settings)
        {
            settings.AudioSourceFillThresholdMs = 0;
            settings.AudioSourceFillLanguage = "";
            settings.AudioSourceFillGainDb = 0;
            settings.AudioSourceFillStart = false;
            settings.AudioSourceFillEnd = false;
            settings.AudioSourceFillInsertSilence = false;
        }

        /// <summary>
        /// Toglie i campi che il tipo di sincronizzazione scelto non usa: l'analisi visiva non ha delay manuali, il Mux semplice non ha
        /// ritagli, canvas, correzione della velocità e ricerca del delay costante
        /// </summary>
        /// <param name="settings">Impostazioni della Lang</param>
        /// <param name="visualAnalysis">True con FrameSync o Deep Analysis</param>
        static void ResetIncompatibleSynchronization(IRemuxLangSettings settings, bool visualAnalysis)
        {
            if (visualAnalysis)
            {
                settings.AudioDelay = 0;
                settings.SubtitleDelay = 0;
                return;
            }

            settings.AnalysisCropSourcePx = "";
            settings.AnalysisCropLanguagePx = "";
            settings.SubtitleCanvasRewrite = false;
            settings.SpeedCorrectionMode = Options.SPEED_CORRECTION_OFF;
            settings.ManualStretchFactor = "";
            settings.ConstantDelayFirst = false;
        }

        #endregion
    }
}
