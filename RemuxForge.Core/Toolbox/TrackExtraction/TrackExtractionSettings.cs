using System;
using System.Collections.Generic;

namespace RemuxForge.Core.Toolbox.TrackExtraction
{
    /// <summary>
    /// Vista con cui si scelgono le tracce da estrarre
    /// </summary>
    public enum TrackExtractionView
    {
        /// <summary>Tracce spuntate una per una, file per file</summary>
        ByFile,

        /// <summary>Tracce scelte per tipo, lingua e formato su tutti i file</summary>
        ByType
    }

    /// <summary>
    /// Traccia spuntata nella vista per file: il video e il numero della traccia nella numerazione dello strumento
    /// </summary>
    public class TrackExtractionCheck
    {
        #region Proprietà

        /// <summary>
        /// Percorso completo del video
        /// </summary>
        public string VideoPath { get; set; } = "";

        /// <summary>
        /// Numero della traccia per mkvextract o ffmpeg
        /// </summary>
        public int TrackNumber { get; set; }

        #endregion
    }

    /// <summary>
    /// Scelta delle tracce da estrarre: la vista aperta, le spunte della vista per file e i filtri della vista per tipo. Le due viste
    /// conservano ciascuna la sua scelta; si estrae quella della vista aperta. La usano la card Estrazione e il Project
    /// </summary>
    public class TrackExtractionSettings
    {
        #region Proprietà

        /// <summary>
        /// Vista aperta, la cui scelta si estrae
        /// </summary>
        public TrackExtractionView View { get; set; } = TrackExtractionView.ByFile;

        /// <summary>
        /// Tipi scelti nella vista per tipo; vuoto = tutti
        /// </summary>
        public List<TrackExtractionKind> Kinds { get; set; } = new List<TrackExtractionKind>();

        /// <summary>
        /// Lingue scelte nella vista per tipo; vuoto = tutte
        /// </summary>
        public List<string> Languages { get; set; } = new List<string>();

        /// <summary>
        /// Formati scelti nella vista per tipo; vuoto = tutti
        /// </summary>
        public List<string> Formats { get; set; } = new List<string>();

        /// <summary>
        /// Tracce spuntate nella vista per file
        /// </summary>
        public List<TrackExtractionCheck> Checked { get; set; } = new List<TrackExtractionCheck>();

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// True se la traccia di un video è spuntata nella vista per file
        /// </summary>
        /// <param name="videoPath">Percorso completo del video</param>
        /// <param name="trackNumber">Numero della traccia</param>
        /// <returns>True se spuntata</returns>
        public bool IsChecked(string videoPath, int trackNumber)
        {
            return this.Checked.Exists(item => item.TrackNumber == trackNumber && string.Equals(item.VideoPath, videoPath, StringComparison.Ordinal));
        }

        /// <summary>
        /// Spunta o toglie una traccia di un video nella vista per file
        /// </summary>
        /// <param name="videoPath">Percorso completo del video</param>
        /// <param name="trackNumber">Numero della traccia</param>
        /// <param name="isChecked">True per spuntarla</param>
        public void SetChecked(string videoPath, int trackNumber, bool isChecked)
        {
            this.Checked.RemoveAll(item => item.TrackNumber == trackNumber && string.Equals(item.VideoPath, videoPath, StringComparison.Ordinal));
            if (isChecked)
                this.Checked.Add(new TrackExtractionCheck { VideoPath = videoPath, TrackNumber = trackNumber });
        }

        /// <summary>
        /// True se la traccia di un video si estrae: estraibile e scelta nella vista aperta
        /// </summary>
        /// <param name="videoPath">Percorso completo del video</param>
        /// <param name="track">Traccia letta</param>
        /// <returns>True se si estrae</returns>
        public bool Selects(string videoPath, ExtractableTrack track)
        {
            return track.IsExtractable && (this.View == TrackExtractionView.ByFile ? this.IsChecked(videoPath, track.Number) :
                (this.Kinds.Count == 0 || this.Kinds.Contains(track.Kind)) &&
                (this.Languages.Count == 0 || this.Languages.Contains(track.Language)) &&
                (this.Formats.Count == 0 || this.Formats.Contains(track.Format.Name)));
        }

        /// <summary>
        /// Copia indipendente della scelta
        /// </summary>
        /// <returns>Copia</returns>
        public TrackExtractionSettings Clone()
        {
            return new TrackExtractionSettings
            {
                View = this.View,
                Kinds = new List<TrackExtractionKind>(this.Kinds),
                Languages = new List<string>(this.Languages),
                Formats = new List<string>(this.Formats),
                Checked = this.Checked.ConvertAll(item => new TrackExtractionCheck { VideoPath = item.VideoPath, TrackNumber = item.TrackNumber })
            };
        }

        #endregion
    }
}
