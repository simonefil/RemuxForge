using RemuxForge.Core.Configuration;
using RemuxForge.Core.Models;

namespace RemuxForge.Core.Media
{
    /// <summary>
    /// Stato condiviso dai servizi di sincronizzazione video
    /// </summary>
    public abstract class VideoSyncServiceBase
    {
        #region Variabili di classe

        /// <summary>
        /// Configurazione VideoSync condivisa dal servizio
        /// </summary>
        protected VideoSyncConfig _vsConfig;

        /// <summary>
        /// Configurazione FFmpeg condivisa dal servizio
        /// </summary>
        protected FfmpegConfig _ffmpegConfig;

        /// <summary>
        /// Percorso dell'eseguibile FFmpeg
        /// </summary>
        protected string _ffmpegPath;

        /// <summary>
        /// Crop manuale source richiesto dall'utente
        /// </summary>
        protected string _analysisCropSourcePx;

        /// <summary>
        /// Crop manuale language richiesto dall'utente
        /// </summary>
        protected string _analysisCropLanguagePx;

        #endregion

        #region Costruttore

        /// <summary>
        /// Inizializza configurazione e percorsi condivisi
        /// </summary>
        /// <param name="ffmpegPath">Percorso eseguibile FFmpeg</param>
        protected VideoSyncServiceBase(string ffmpegPath)
        {
            this._ffmpegPath = ffmpegPath;
            this._vsConfig = AppSettingsService.Instance.Settings.Advanced.VideoSync;
            this._ffmpegConfig = AppSettingsService.Instance.Settings.Advanced.Ffmpeg;
            this._analysisCropSourcePx = "";
            this._analysisCropLanguagePx = "";
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Configura i crop manuali usati come autorità dal bootstrap geometrico
        /// </summary>
        /// <param name="sourceCropPx">Crop source L:R:T:B</param>
        /// <param name="languageCropPx">Crop language L:R:T:B</param>
        public void SetAnalysisCrop(string sourceCropPx, string languageCropPx)
        {
            this._analysisCropSourcePx = Options.NormalizeAnalysisCropPx(sourceCropPx);
            this._analysisCropLanguagePx = Options.NormalizeAnalysisCropPx(languageCropPx);
        }

        #endregion
    }
}
