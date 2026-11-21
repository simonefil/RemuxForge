using RemuxForge.Core.Localization;
using RemuxForge.Core.Subtitles;
using System;
using System.IO;
using System.Text;

namespace RemuxForge.Core.Models
{
    /// <summary>
    /// Sottotitolo esterno abbinato a un episodio: un file dell'utente che entra nel mux come traccia propria
    /// </summary>
    public sealed class ExternalSubtitle
    {
        #region Costanti

        /// <summary>
        /// Codifica predefinita dei sottotitoli esterni di testo
        /// </summary>
        public const string DEFAULT_CHARSET = "UTF-8";

        /// <summary>
        /// Codec mkvmerge dei file .srt
        /// </summary>
        public const string CODEC_SRT = "SubRip/SRT";

        /// <summary>
        /// Codec mkvmerge dei file .ass e .ssa
        /// </summary>
        public const string CODEC_ASS = "SubStationAlpha";

        /// <summary>
        /// Codec mkvmerge dei file .sup
        /// </summary>
        public const string CODEC_PGS = "HDMV PGS";

        /// <summary>
        /// Codec mkvmerge dei file .idx con il .sub accanto
        /// </summary>
        public const string CODEC_VOBSUB = "VobSub";

        #endregion

        #region Proprietà

        /// <summary>
        /// Percorso del file; per VobSub è il .idx, con il .sub accanto
        /// </summary>
        public string FilePath { get; set; } = "";

        /// <summary>
        /// Lingua ISO 639-2 dal suffisso del nome, und se il nome non la dichiara
        /// </summary>
        public string Language { get; set; } = "und";

        /// <summary>
        /// Nome della traccia nel risultato, vuoto per nessun nome
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Flag default della traccia nel risultato
        /// </summary>
        public bool DefaultTrack { get; set; }

        /// <summary>
        /// Flag forced della traccia nel risultato
        /// </summary>
        public bool ForcedTrack { get; set; }

        /// <summary>
        /// Base temporale: Options.EXTERNAL_SUBTITLE_BASE_SOURCE o Options.EXTERNAL_SUBTITLE_BASE_LANG
        /// </summary>
        public string TimeBase { get; set; } = Options.EXTERNAL_SUBTITLE_BASE_SOURCE;

        /// <summary>
        /// Formato nel nome di codec che mkvmerge riporta per la traccia
        /// </summary>
        public string Codec { get; set; } = "";

        /// <summary>
        /// Codifica scelta per un file di testo senza BOM che non è UTF-8
        /// </summary>
        public string Charset { get; set; } = DEFAULT_CHARSET;

        /// <summary>
        /// Vero sulla base temporale del Lang
        /// </summary>
        public bool FollowsLang => this.TimeBase == Options.EXTERNAL_SUBTITLE_BASE_LANG;

        /// <summary>
        /// Vero per SRT, ASS e SSA
        /// </summary>
        public bool IsText => this.Codec == CODEC_SRT || this.Codec == CODEC_ASS;

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Codec mkvmerge di un'estensione di sottotitolo esterno
        /// </summary>
        /// <param name="extension">Estensione con il punto</param>
        /// <returns>Codec, vuoto se l'estensione non è un sottotitolo esterno</returns>
        public static string CodecForExtension(string extension)
        {
            switch ((extension ?? "").ToLowerInvariant())
            {
                case ".srt": return CODEC_SRT;
                case ".ass":
                case ".ssa": return CODEC_ASS;
                case ".sup": return CODEC_PGS;
                case ".idx": return CODEC_VOBSUB;
                default: return "";
            }
        }

        /// <summary>
        /// Traccia con lingua, nome e flag del sottotitolo, per i metadati del mux e per i riscrittori
        /// </summary>
        /// <param name="id">ID con cui la traccia si distingue da quelle dei file video</param>
        /// <returns>Traccia del sottotitolo</returns>
        public TrackInfo ToTrack(int id)
        {
            return new TrackInfo { Id = id, Type = "subtitles", Codec = this.Codec, Language = this.Language, Name = this.Name, DefaultTrack = this.DefaultTrack, ForcedTrack = this.ForcedTrack };
        }

        /// <summary>
        /// Verifica che il file si possa muxare: esiste, il .sub di un VobSub è accanto e un testo si legge nella sua codifica
        /// </summary>
        /// <exception cref="InvalidOperationException">Il file non entra nel mux, con il motivo</exception>
        public void Validate()
        {
            string name = Path.GetFileName(this.FilePath);
            if (!File.Exists(this.FilePath))
                throw new InvalidOperationException(AppText.F("remux.externalSubtitles.missing", name));
            if (this.Codec == CODEC_VOBSUB && !File.Exists(Path.ChangeExtension(this.FilePath, ".sub")))
                throw new InvalidOperationException(AppText.F("remux.externalSubtitles.companionMissing", name));
            if (this.IsText)
                this.ReadText();
        }

        /// <summary>
        /// Legge un sottotitolo di testo: BOM, poi UTF-8, poi la codifica scelta, che deve tornare ai byte letti
        /// </summary>
        /// <returns>Testo del file senza BOM</returns>
        /// <exception cref="InvalidOperationException">Il file non si legge nella codifica scelta, con il motivo</exception>
        public string ReadText()
        {
            string name = Path.GetFileName(this.FilePath);
            byte[] data = File.ReadAllBytes(this.FilePath);
            TextSubtitleEncodingResult detected = TextSubtitleEncoding.Detect(data);
            Encoding decoding;
            string text;
            byte[] encoded;
            bool same;

            if (detected.Kind == TextSubtitleEncodingKind.Utf16WithoutBom)
                throw new InvalidOperationException(AppText.F("remux.externalSubtitles.utf16WithoutBom", name));
            if (detected.Kind != TextSubtitleEncodingKind.NotUtf8)
                return detected.Encoding.GetString(data, detected.BomLength, data.Length - detected.BomLength);
            if (string.Equals(this.Charset, DEFAULT_CHARSET, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(AppText.F("remux.externalSubtitles.notUtf8", name));

            try
            {
                decoding = CodePagesEncodingProvider.Instance.GetEncoding(this.Charset) ?? Encoding.GetEncoding(this.Charset);
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException(AppText.F("remux.externalSubtitles.charsetUnknown", this.Charset));
            }

            // Una decodifica con perdita vuol dire codifica sbagliata
            text = decoding.GetString(data);
            encoded = decoding.GetBytes(text);
            same = encoded.Length == data.Length;
            for (int i = 0; same && i < encoded.Length; i++)
                same = encoded[i] == data[i];
            if (!same)
                throw new InvalidOperationException(AppText.F("remux.externalSubtitles.charsetMismatch", name, this.Charset));
            return text;
        }

        /// <summary>
        /// Codifica da dare a mkvmerge per il file letto com'è: solo un testo senza BOM che non è UTF-8 la vuole
        /// </summary>
        /// <returns>Codifica per --sub-charset, vuota se mkvmerge legge il file da sé o il file non c'è</returns>
        public string CommandCharset()
        {
            if (!this.IsText || !File.Exists(this.FilePath))
                return "";
            return TextSubtitleEncoding.Detect(File.ReadAllBytes(this.FilePath)).Kind == TextSubtitleEncodingKind.NotUtf8 ? this.Charset : "";
        }

        /// <summary>
        /// Copia indipendente
        /// </summary>
        /// <returns>Copia del sottotitolo</returns>
        public ExternalSubtitle Clone()
        {
            return (ExternalSubtitle)this.MemberwiseClone();
        }

        #endregion
    }
}
