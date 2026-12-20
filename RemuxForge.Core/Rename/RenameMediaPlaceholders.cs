using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;

namespace RemuxForge.Core.Rename
{
    /// <summary>
    /// Segnaposto dei dati tecnici del file nei modelli del nome, letti con MediaInfo o attesi: Resolution, VideoCodec, HDR della prima traccia
    /// video, AudioCodec e AudioChannels della prima traccia audio, AudioLangs e SubLangs di tutte le tracce audio e sottotitoli
    /// </summary>
    public static class RenameMediaPlaceholders
    {
        #region Costanti

        /// <summary>Altezza del video con la p: 1080p</summary>
        public const string RESOLUTION = "Resolution";

        /// <summary>Formato del video: HEVC, AVC, AV1</summary>
        public const string VIDEO_CODEC = "VideoCodec";

        /// <summary>Formato HDR: DV, HDR10, HDR10+, HLG; vuoto se SDR</summary>
        public const string HDR = "HDR";

        /// <summary>Formato della prima traccia audio: TrueHD, DTS-HD MA, EAC3, AC3, FLAC</summary>
        public const string AUDIO_CODEC = "AudioCodec";

        /// <summary>Canali della prima traccia audio: 2.0, 5.1, 7.1</summary>
        public const string AUDIO_CHANNELS = "AudioChannels";

        /// <summary>Lingue delle tracce audio in ordine: ITA-ENG</summary>
        public const string AUDIO_LANGS = "AudioLangs";

        /// <summary>Lingue delle tracce sottotitoli in ordine: ITA-ENG</summary>
        public const string SUB_LANGS = "SubLangs";

        /// <summary>
        /// Valore di un segnaposto che si conosce solo dal file scritto: carattere valido nei nomi di ogni sistema, che l'anteprima mostra
        /// con un testo al suo posto
        /// </summary>
        public const char PENDING = '\uE000';

        /// <summary>
        /// Separatore delle lingue
        /// </summary>
        private const string LANGUAGE_SEPARATOR = "-";

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Nomi dei segnaposto tecnici
        /// </summary>
        private static readonly string[] s_names = { RESOLUTION, VIDEO_CODEC, HDR, AUDIO_CODEC, AUDIO_CHANNELS, AUDIO_LANGS, SUB_LANGS };

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Verifica se un metodo della pila compone il nome con un segnaposto tecnico: solo Nuovo nome e Catalogo espandono i tag
        /// </summary>
        /// <param name="methods">Metodi della pila</param>
        /// <returns>True se servono i dati tecnici dei file</returns>
        public static bool UsesAny(IEnumerable<RenameMethod> methods)
        {
            foreach (string name in s_names)
            {
                if (Uses(methods, name))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Verifica se un metodo della pila compone il nome con un segnaposto tecnico preciso: solo Nuovo nome e Catalogo espandono i tag
        /// </summary>
        /// <param name="methods">Metodi della pila</param>
        /// <param name="name">Segnaposto senza parentesi</param>
        /// <returns>True se un metodo lo usa</returns>
        public static bool Uses(IEnumerable<RenameMethod> methods, string name)
        {
            foreach (RenameMethod method in methods)
            {
                string pattern = method.MethodType == RenameMethodType.NewName ? method.NamePattern : method.MethodType == RenameMethodType.Catalog ? method.CatalogPattern : "";

                if (!string.IsNullOrEmpty(pattern) && pattern.Contains("<" + name + ">", StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Valore di un segnaposto tecnico. I dati possono venire da MediaInfo o essere quelli attesi di un file non ancora scritto: il
        /// formato HDR si conosce solo da una traccia video letta con MediaInfo e, su una traccia attesa senza quei dati, vale PENDING
        /// </summary>
        /// <param name="tag">Contenuto del tag senza parentesi</param>
        /// <param name="info">Dati letti con MediaInfo o attesi</param>
        /// <param name="value">Valore, vuoto se il file non ha quel dato</param>
        /// <returns>True se il tag è un segnaposto tecnico di cui si conosce il valore</returns>
        public static bool TryResolve(string tag, MkvMetadataFileInfo info, out string value)
        {
            MkvMetadataTrackInfo video = FindFirst(info, "video");
            MkvMetadataTrackInfo audio = FindFirst(info, "audio");

            value = "";
            if (tag == HDR && video != null && video.MediaInfoType.Length == 0)
                value = PENDING.ToString();
            else if (tag == RESOLUTION)
                value = video != null && GetRaw(video, "Height").Length > 0 ? GetRaw(video, "Height") + "p" : "";
            else if (tag == VIDEO_CODEC)
                value = video != null ? video.Format : "";
            else if (tag == HDR)
                value = video != null ? GetHdr(video) : "";
            else if (tag == AUDIO_CODEC)
                value = audio != null ? GetAudioCodec(audio) : "";
            else if (tag == AUDIO_CHANNELS)
                value = audio != null && audio.Fields.TryGetValue("audio_channels_label", out string channels) ? channels : "";
            else if (tag == AUDIO_LANGS)
                value = JoinLanguages(info, "audio");
            else if (tag == SUB_LANGS)
                value = JoinLanguages(info, "subtitles");
            else
                return false;

            return true;
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Prima traccia di un tipo
        /// </summary>
        /// <param name="info">Dati del file</param>
        /// <param name="kind">Tipo di traccia: video, audio, subtitles</param>
        /// <returns>Traccia, null se il file non ne ha</returns>
        private static MkvMetadataTrackInfo FindFirst(MkvMetadataFileInfo info, string kind)
        {
            return info.Tracks.Find(track => track.TrackKind == kind);
        }

        /// <summary>
        /// Campo MediaInfo della traccia
        /// </summary>
        /// <param name="track">Traccia</param>
        /// <param name="key">Nome del campo MediaInfo</param>
        /// <returns>Valore, vuoto se manca</returns>
        private static string GetRaw(MkvMetadataTrackInfo track, string key)
        {
            return track.RawFields != null && track.RawFields.TryGetValue(key, out string value) && value != null ? value.Trim() : "";
        }

        /// <summary>
        /// Formato HDR del video: Dolby Vision prevale sul formato compatibile che porta con sé
        /// </summary>
        /// <param name="video">Traccia video</param>
        /// <returns>DV, HDR10+, HDR10, HLG o vuoto</returns>
        private static string GetHdr(MkvMetadataTrackInfo video)
        {
            string hdr = GetRaw(video, "HDR_Format") + " / " + GetRaw(video, "HDR_Format_Compatibility");

            if (hdr.Contains("Dolby Vision", StringComparison.OrdinalIgnoreCase))
                return "DV";
            if (hdr.Contains("HDR10+", StringComparison.OrdinalIgnoreCase) || hdr.Contains("SMPTE ST 2094", StringComparison.OrdinalIgnoreCase))
                return "HDR10+";
            if (hdr.Contains("HDR10", StringComparison.OrdinalIgnoreCase) || hdr.Contains("SMPTE ST 2086", StringComparison.OrdinalIgnoreCase))
                return "HDR10";
            if (GetRaw(video, "transfer_characteristics").Contains("HLG", StringComparison.OrdinalIgnoreCase))
                return "HLG";

            return "";
        }

        /// <summary>
        /// Nome corto del formato audio, come si scrive nei nomi dei file
        /// </summary>
        /// <param name="audio">Traccia audio</param>
        /// <returns>TrueHD, DTS-HD MA, DTS, EAC3, AC3 oppure il formato di MediaInfo</returns>
        private static string GetAudioCodec(MkvMetadataTrackInfo audio)
        {
            string commercial = GetRaw(audio, "Format_Commercial_IfAny");

            if (audio.Format == "MLP FBA" || commercial.Contains("TrueHD", StringComparison.OrdinalIgnoreCase))
                return "TrueHD";
            if (audio.Format == "DTS")
                return commercial.Contains("Master Audio", StringComparison.OrdinalIgnoreCase) || GetRaw(audio, "Format_AdditionalFeatures").Contains("XLL", StringComparison.Ordinal) ? "DTS-HD MA" : "DTS";
            if (audio.Format == "E-AC-3")
                return "EAC3";
            if (audio.Format == "AC-3")
                return "AC3";

            return audio.Format;
        }

        /// <summary>
        /// Lingue delle tracce di un tipo, in ordine e senza ripetizioni; le tracce senza lingua non contano
        /// </summary>
        /// <param name="info">Dati del file</param>
        /// <param name="kind">Tipo di traccia: audio, subtitles</param>
        /// <returns>Codici ISO 639-2 maiuscoli separati da trattino</returns>
        private static string JoinLanguages(MkvMetadataFileInfo info, string kind)
        {
            List<string> languages = new List<string>();

            foreach (MkvMetadataTrackInfo track in info.Tracks)
            {
                string language = (track.Language ?? "").ToUpperInvariant();

                if (track.TrackKind == kind && language.Length > 0 && language != "UND" && !languages.Contains(language))
                    languages.Add(language);
            }

            return string.Join(LANGUAGE_SEPARATOR, languages);
        }

        #endregion
    }
}
