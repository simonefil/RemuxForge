using RemuxForge.Core.Infrastructure;
using System.Collections.Generic;

namespace RemuxForge.Core.Models
{
    /// <summary>
    /// Pezzi preparati per il mux di un episodio: tracce scelte, audio convertito, sottotitoli elaborati, capitoli Lang e
    /// sottotitoli esterni. I file stanno nella cartella scelta da chi prepara
    /// </summary>
    public class RemuxPreparedPieces
    {
        #region Costruttore

        /// <summary>
        /// Costruttore: pezzi vuoti nella cartella indicata
        /// </summary>
        /// <param name="folder">Cartella in cui la preparazione scrive i file</param>
        public RemuxPreparedPieces(string folder)
        {
            this.Folder = folder;
            this.SourceAudioIds = new List<int>();
            this.SourceSubIds = new List<int>();
            this.LangAudioTracks = new List<TrackInfo>();
            this.LangSubTracks = new List<TrackInfo>();
            this.ConvertedSourceTracks = new Dictionary<int, string>();
            this.ConvertedLangTracks = new Dictionary<int, string>();
            this.ProcessedSourceAudioInfo = new Dictionary<int, TrackInfo>();
            this.ProcessedLangAudioInfo = new Dictionary<int, TrackInfo>();
            this.AudioDelayBypassedLangIds = new HashSet<int>();
            this.ProcessedLangSubTracks = new Dictionary<int, string>();
            this.ProcessedExternalSubtitles = new Dictionary<int, string>();
            this.ExternalSubtitles = new List<MergeExternalSubtitle>();
            this.ChaptersFile = "";
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Cancella i file scritti dalla preparazione: audio convertito, sottotitoli elaborati e capitoli
        /// </summary>
        public void DeleteFiles()
        {
            foreach (KeyValuePair<int, string> kvp in this.ConvertedSourceTracks)
                FileHelper.DeleteTempFile(kvp.Value);
            foreach (KeyValuePair<int, string> kvp in this.ConvertedLangTracks)
                FileHelper.DeleteTempFile(kvp.Value);
            foreach (KeyValuePair<int, string> kvp in this.ProcessedLangSubTracks)
                FileHelper.DeleteTempSubtitleFile(kvp.Value);
            foreach (KeyValuePair<int, string> kvp in this.ProcessedExternalSubtitles)
                FileHelper.DeleteTempSubtitleFile(kvp.Value);
            if (this.ChaptersFile.Length > 0)
                FileHelper.DeleteTempFile(this.ChaptersFile);
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Cartella dei file preparati
        /// </summary>
        public string Folder { get; }

        /// <summary>
        /// ID delle tracce audio Source da tenere, comprese quelle convertite
        /// </summary>
        public List<int> SourceAudioIds { get; set; }

        /// <summary>
        /// ID delle tracce sottotitoli Source da tenere
        /// </summary>
        public List<int> SourceSubIds { get; set; }

        /// <summary>
        /// Tracce audio importate dal Lang
        /// </summary>
        public List<TrackInfo> LangAudioTracks { get; set; }

        /// <summary>
        /// Tracce sottotitoli importate dal Lang, senza quelle rimaste vuote dopo i tagli dell'EditMap
        /// </summary>
        public List<TrackInfo> LangSubTracks { get; set; }

        /// <summary>
        /// Audio Source convertito per ID traccia
        /// </summary>
        public Dictionary<int, string> ConvertedSourceTracks { get; set; }

        /// <summary>
        /// Audio Lang convertito per ID traccia
        /// </summary>
        public Dictionary<int, string> ConvertedLangTracks { get; set; }

        /// <summary>
        /// Metadati dell'audio Source convertito per ID traccia
        /// </summary>
        public Dictionary<int, TrackInfo> ProcessedSourceAudioInfo { get; set; }

        /// <summary>
        /// Metadati dell'audio Lang convertito per ID traccia
        /// </summary>
        public Dictionary<int, TrackInfo> ProcessedLangAudioInfo { get; set; }

        /// <summary>
        /// ID delle tracce audio Lang con il ritardo già applicato nella conversione
        /// </summary>
        public HashSet<int> AudioDelayBypassedLangIds { get; set; }

        /// <summary>
        /// Ritardo audio effettivo in ms, dopo la conversione
        /// </summary>
        public int AudioDelayMs { get; set; }

        /// <summary>
        /// Ritardo sottotitoli effettivo in ms
        /// </summary>
        public int SubDelayMs { get; set; }

        /// <summary>
        /// Sottotitoli Lang riscritti (EditMap, canvas) per ID traccia
        /// </summary>
        public Dictionary<int, string> ProcessedLangSubTracks { get; set; }

        /// <summary>
        /// Sottotitoli esterni riscritti per ID negativo
        /// </summary>
        public Dictionary<int, string> ProcessedExternalSubtitles { get; set; }

        /// <summary>
        /// Sottotitoli esterni pronti per il comando
        /// </summary>
        public List<MergeExternalSubtitle> ExternalSubtitles { get; set; }

        /// <summary>
        /// XML dei capitoli Lang ricalcolati, vuoto senza capitoli
        /// </summary>
        public string ChaptersFile { get; set; }

        #endregion
    }
}
