using RemuxForge.Core.Configuration;
using RemuxForge.Core.Models;

namespace RemuxForge.Core.Audio
{
    /// <summary>
    /// Conversione di una traccia audio: formato di uscita, riduzione da 24 a 16 bit, normalizzazione peak e gain fisso
    /// </summary>
    public sealed class AudioConversion
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="format">Formato di uscita: flac, lpcm, aac, opus, ac3</param>
        /// <param name="downsample24To16">True per ridurre a 16 bit con soxr e dither</param>
        /// <param name="peakNormalize">True per normalizzare il picco</param>
        /// <param name="peakTargetDb">Picco massimo in dB della normalizzazione</param>
        /// <param name="fixedGain">True per applicare un gain fisso</param>
        /// <param name="fixedGainDb">Gain fisso in dB</param>
        /// <param name="allEpisodes">True per convertire la traccia in tutti gli episodi anche con «Solo dove serve»</param>
        public AudioConversion(string format, bool downsample24To16, bool peakNormalize, double peakTargetDb, bool fixedGain, double fixedGainDb, bool allEpisodes = false)
        {
            this.Format = format != null ? format : "";
            this.Downsample24To16 = downsample24To16;
            this.PeakNormalize = peakNormalize;
            this.PeakTargetDb = peakTargetDb;
            this.FixedGain = fixedGain;
            this.FixedGainDb = fixedGainDb;
            this.AllEpisodes = allEpisodes;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Formato di uscita: flac, lpcm, aac, opus, ac3
        /// </summary>
        public string Format { get; init; }

        /// <summary>
        /// True per ridurre a 16 bit con soxr e dither
        /// </summary>
        public bool Downsample24To16 { get; init; }

        /// <summary>
        /// True per normalizzare il picco
        /// </summary>
        public bool PeakNormalize { get; init; }

        /// <summary>
        /// Picco massimo in dB della normalizzazione
        /// </summary>
        public double PeakTargetDb { get; init; }

        /// <summary>
        /// True per applicare un gain fisso
        /// </summary>
        public bool FixedGain { get; init; }

        /// <summary>
        /// Gain fisso in dB
        /// </summary>
        public double FixedGainDb { get; init; }

        /// <summary>
        /// Conversione di una riga audio del Project con la sincronizzazione automatica: true la applica a tutti gli episodi, false
        /// solo a quelli in cui la traccia va riscritta
        /// </summary>
        public bool AllEpisodes { get; init; }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Conversione unica delle opzioni, valida per tutte le tracce dell'elaborazione
        /// </summary>
        /// <param name="options">Opzioni dell'elaborazione</param>
        /// <returns>Conversione letta dalle opzioni</returns>
        public static AudioConversion FromOptions(Options options)
        {
            return new AudioConversion(options.AudioFormat, options.AudioDownsample24To16, options.AudioPeakNormalize, options.AudioPeakTargetDb, options.AudioFixedGain, options.AudioFixedGainDb);
        }

        /// <summary>
        /// Indica se la traccia va ricodificata per ottenere questa conversione
        /// </summary>
        /// <param name="track">Traccia audio</param>
        /// <returns>True se servono gain, normalizzazione, riduzione a 16 bit o un formato diverso da quello della traccia</returns>
        public bool RequiresRender(TrackInfo track)
        {
            if (track == null || string.IsNullOrEmpty(this.Format))
            {
                return false;
            }

            bool downsampleRequired = this.Downsample24To16 && (track.BitsPerSample <= 0 || track.BitsPerSample > 16);
            return this.PeakNormalize || this.FixedGain || downsampleRequired || !CodecMapping.IsTargetAudioFormat(track, this.Format);
        }

        #endregion
    }
}
