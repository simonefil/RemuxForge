using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Media.Mkv;
using RemuxForge.Core.Models;
using RemuxForge.Core.Splitting;
using RemuxForge.Core.Tools;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace RemuxForge.Core.Media
{
    /// <summary>
    /// Rimuxa in un Matroska temporaneo i file che la pipeline non legge in modo nativo
    /// </summary>
    public class MediaContainerNormalizer
    {
        #region Costanti

        /// <summary>
        /// CodecID Matroska della modalità di compatibilità Video for Windows
        /// </summary>
        private const string VFW_CODEC_ID = "V_MS/VFW/FOURCC";

        /// <summary>
        /// Exit code di mkvmerge e mkvextract per esecuzione riuscita con avvisi
        /// </summary>
        public const int MKVMERGE_WARNING_EXIT_CODE = 1;

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Percorso eseguibile mkvmerge
        /// </summary>
        private readonly string _mkvMergePath;

        /// <summary>
        /// Lettore delle tracce, sullo stesso mkvmerge della normalizzazione
        /// </summary>
        private readonly MkvToolsService _mkvTools;

        /// <summary>
        /// Cartella dei file temporanei
        /// </summary>
        private readonly string _tempFolder;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore; fuori dai test si passa da Create, che fissa la cartella temporanea della configurazione
        /// </summary>
        /// <param name="mkvMergePath">Percorso eseguibile mkvmerge</param>
        /// <param name="tempFolder">Cartella dei file temporanei</param>
        internal MediaContainerNormalizer(string mkvMergePath, string tempFolder)
        {
            this._mkvMergePath = mkvMergePath;
            this._tempFolder = tempFolder;
            this._mkvTools = new MkvToolsService(mkvMergePath);
        }

        #endregion

        #region Metodi pubblici statici

        /// <summary>
        /// Normalizzatore con il mkvmerge risolto dalla configurazione e la cartella temporanea della configurazione
        /// </summary>
        /// <returns>Normalizzatore</returns>
        public static MediaContainerNormalizer Create()
        {
            return Create(new ToolPathResolverService(AppSettingsService.Instance.ConfigFolder).ResolveMkvMergePath(false));
        }

        /// <summary>
        /// Normalizzatore con il mkvmerge scelto dal chiamante, per esempio quello delle opzioni della pipeline, e la cartella temporanea della configurazione
        /// </summary>
        /// <param name="mkvMergePath">Percorso eseguibile mkvmerge</param>
        /// <returns>Normalizzatore</returns>
        public static MediaContainerNormalizer Create(string mkvMergePath)
        {
            return new MediaContainerNormalizer(mkvMergePath, AppSettingsService.Instance.GetTempFolder());
        }

        /// <summary>
        /// Argomenti mkvmerge che portano un file in Matroska con le tracce nell'ordine degli ID dell'ingresso: con ID contigui l'uscita
        /// conserva gli stessi ID. Il chiamante aggiunge le opzioni di output della console (-q o --gui-mode)
        /// </summary>
        /// <param name="sourceTracks">Tracce lette sul file d'ingresso</param>
        /// <param name="inputPath">File d'ingresso</param>
        /// <param name="outputPath">Matroska da scrivere</param>
        /// <param name="dropThumbnails">True per escludere le tracce di anteprime JPEG individuate da WithoutThumbnails</param>
        /// <returns>Argomenti nell'ordine atteso da mkvmerge</returns>
        public static List<string> BuildRemuxArguments(List<TrackInfo> sourceTracks, string inputPath, string outputPath, bool dropThumbnails = false)
        {
            List<TrackInfo> keptTracks = dropThumbnails ? WithoutThumbnails(sourceTracks) : sourceTracks;
            List<string> arguments = new List<string> { "-o", outputPath };

            if (NeedsNativeMpeg4(sourceTracks))
                arguments.InsertRange(0, new string[] { "--engage", "native_mpeg4" });

            // Senza ordine esplicito mkvmerge mette i video davanti e rinumera; un file che mkvmerge non riconosce non ha tracce da ordinare
            if (keptTracks.Count > 0)
            {
                List<int> keptIds = keptTracks.ConvertAll(t => t.Id);
                keptIds.Sort();
                arguments.AddRange(new string[] { "--track-order", string.Join(",", keptIds.ConvertAll(id => "0:" + id)) });
            }

            // Le opzioni di selezione valgono per il file che le segue
            if (keptTracks.Count < sourceTracks.Count)
                arguments.AddRange(new string[] { "--video-tracks", string.Join(",", keptTracks.FindAll(t => t.Type == "video").ConvertAll(t => t.Id)) });

            arguments.Add(inputPath);
            return arguments;
        }

        /// <summary>
        /// Tracce dell'ingresso senza le anteprime JPEG temporizzate degli MP4: una traccia video JPEG è un'anteprima solo se il file ha
        /// anche un video non JPEG, così un video MJPEG senza altri video resta
        /// </summary>
        /// <param name="sourceTracks">Tracce lette sul file d'ingresso</param>
        /// <returns>Tracce da tenere, nell'ordine dell'ingresso</returns>
        public static List<TrackInfo> WithoutThumbnails(List<TrackInfo> sourceTracks)
        {
            bool hasMainVideo = sourceTracks.Exists(t => t.Type == "video" && !t.Codec.Contains("jpeg", StringComparison.OrdinalIgnoreCase));
            return sourceTracks.FindAll(t => !(hasMainVideo && t.Type == "video" && t.Codec.Contains("jpeg", StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Indica se il remux in Matroska va fatto con --engage native_mpeg4, che porta MPEG-4 Part 2 fuori da Video for Windows con
        /// timestamp di presentazione puliti. Solo con una traccia MPEG-4 Part 2: mkvmerge applica la modalità nativa anche a
        /// MS-MPEG4v2 (MP42), che non ha configurazione e fallisce
        /// </summary>
        /// <param name="sourceTracks">Tracce lette sul file d'ingresso</param>
        /// <returns>True se serve la modalità nativa</returns>
        public static bool NeedsNativeMpeg4(List<TrackInfo> sourceTracks)
        {
            return sourceTracks.Exists(t => t.Codec == MkvSplitCodecCapabilities.MPEG4_PART2_CODEC);
        }

        /// <summary>
        /// Verifica che il Matroska prodotto abbia le tracce dell'ingresso con gli stessi ID e tipi
        /// </summary>
        /// <param name="sourceTracks">Tracce lette sul file d'ingresso</param>
        /// <param name="outputTracks">Tracce lette sul Matroska prodotto</param>
        /// <returns>True se le tracce coincidono; false anche quando l'ingresso non ha tracce lette</returns>
        public static bool KeepsTracks(List<TrackInfo> sourceTracks, List<TrackInfo> outputTracks)
        {
            return sourceTracks.Count > 0 && sourceTracks.Count == outputTracks.Count &&
                sourceTracks.FindIndex(t => outputTracks.FindIndex(n => n.Id == t.Id && n.Type == t.Type) < 0) < 0;
        }

        /// <summary>
        /// Verifica che il Matroska prodotto abbia le tracce attese per posizione: stesso numero e stessa sequenza di tipi, con le tracce
        /// attese in ordine di ID dell'ingresso e quelle prodotte in ordine di ID dell'uscita
        /// </summary>
        /// <param name="expectedTracks">Tracce dell'ingresso che il Matroska deve contenere</param>
        /// <param name="outputTracks">Tracce lette sul Matroska prodotto</param>
        /// <returns>True se le sequenze coincidono; false anche quando non ci sono tracce attese</returns>
        public static bool KeepsTrackSequence(List<TrackInfo> expectedTracks, List<TrackInfo> outputTracks)
        {
            if (expectedTracks.Count == 0 || expectedTracks.Count != outputTracks.Count)
                return false;

            List<TrackInfo> expected = new List<TrackInfo>(expectedTracks);
            List<TrackInfo> output = new List<TrackInfo>(outputTracks);
            expected.Sort((a, b) => a.Id.CompareTo(b.Id));
            output.Sort((a, b) => a.Id.CompareTo(b.Id));

            for (int i = 0; i < expected.Count; i++)
            {
                if (expected[i].Type != output[i].Type)
                    return false;
            }

            return true;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Restituisce un Matroska equivalente al file: l'originale se è già MKV, altrimenti un temporaneo
        /// </summary>
        /// <param name="filePath">File da normalizzare</param>
        /// <param name="requireNativeMpeg4">True per rimuxare anche gli MKV con MPEG-4 Part 2 in modalità Video for Windows</param>
        /// <param name="cancellationToken">Token di annullamento</param>
        /// <returns>File normalizzato; con errore il percorso è vuoto e non c'è nulla da cancellare</returns>
        public NormalizedMediaFile Normalize(string filePath, bool requireNativeMpeg4, CancellationToken cancellationToken)
        {
            List<TrackInfo> sourceTracks = this.ReadTracks(filePath);
            bool vfwMpeg4 = sourceTracks.Exists(t => t.Codec == MkvSplitCodecCapabilities.MPEG4_PART2_CODEC && t.CodecId == VFW_CODEC_ID);
            if (MediaContainerFormats.IsMatroska(filePath) && !(requireNativeMpeg4 && vfwMpeg4))
            {
                return new NormalizedMediaFile(filePath, filePath, false, "");
            }

            string tempPath = Path.Combine(this._tempFolder, "normalized_" + Guid.NewGuid().ToString("N") + "_" + Path.GetFileNameWithoutExtension(filePath) + MediaContainerFormats.OUTPUT_EXTENSION);
            ConsoleHelper.Write(LogSection.General, LogLevel.Info, AppText.F("media.normalize.start", Path.GetFileName(filePath)));
            Stopwatch watch = Stopwatch.StartNew();
            List<string> arguments = BuildRemuxArguments(sourceTracks, filePath, tempPath);
            arguments.Insert(0, "-q");

            ProcessResult result = ProcessRunner.Run(this._mkvMergePath, arguments.ToArray(), 0, cancellationToken);
            if (result.ExitCode != 0 && result.ExitCode != MKVMERGE_WARNING_EXIT_CODE)
            {
                FileHelper.DeleteTempFile(tempPath);
                // Un processo interrotto da annullamento o stop non lascia messaggi propri
                string reason = (result.Stdout + result.Stderr).Trim();
                if (cancellationToken.IsCancellationRequested || reason.Length == 0)
                {
                    reason = AppText.T("media.normalize.cancelled");
                }

                return new NormalizedMediaFile(filePath, "", false, AppText.F("media.normalize.failed", Path.GetFileName(filePath), reason));
            }

            // Selezioni e mappature usano gli ID letti sull'originale: il temporaneo deve avere le stesse tracce con gli stessi ID
            if (!KeepsTracks(sourceTracks, this.ReadTracks(tempPath)))
            {
                FileHelper.DeleteTempFile(tempPath);
                return new NormalizedMediaFile(filePath, "", false, AppText.F("media.normalize.failed", Path.GetFileName(filePath), AppText.T("media.normalize.tracksChanged")));
            }

            ConsoleHelper.Write(LogSection.General, LogLevel.Info, AppText.F("media.normalize.done", Path.GetFileName(filePath), watch.Elapsed.TotalSeconds.ToString("0.0"), (new FileInfo(tempPath).Length / 1048576.0).ToString("0.0")));
            return new NormalizedMediaFile(filePath, tempPath, true, "");
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Legge le tracce con mkvmerge senza token: la lettura dura pochi istanti e l'annullamento lo osservano mkvmerge e il chiamante,
        /// così un temporaneo appena scritto non resta orfano di un'eccezione
        /// </summary>
        /// <param name="filePath">File da leggere</param>
        /// <returns>Tracce del file, lista vuota se mkvmerge non risponde</returns>
        private List<TrackInfo> ReadTracks(string filePath)
        {
            return this._mkvTools.GetFileInfo(filePath, 0, CancellationToken.None)?.Tracks ?? new List<TrackInfo>();
        }

        #endregion
    }

    /// <summary>
    /// Matroska da leggere al posto del file originale; il temporaneo viene cancellato al Dispose
    /// </summary>
    public sealed class NormalizedMediaFile : IDisposable
    {
        #region Variabili di classe

        /// <summary>
        /// True dopo la cancellazione del temporaneo
        /// </summary>
        private bool _disposed;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="originalPath">File scelto dall'utente</param>
        /// <param name="path">Matroska da leggere</param>
        /// <param name="isTemporary">True se il Matroska è un temporaneo da cancellare</param>
        /// <param name="error">Motivo del fallimento, vuoto se riuscita</param>
        public NormalizedMediaFile(string originalPath, string path, bool isTemporary, string error)
        {
            this.OriginalPath = originalPath;
            this.Path = path;
            this.IsTemporary = isTemporary;
            this.Error = error;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// File scelto dall'utente, da mostrare nei messaggi
        /// </summary>
        public string OriginalPath { get; }

        /// <summary>
        /// Matroska da leggere
        /// </summary>
        public string Path { get; }

        /// <summary>
        /// True se il Matroska è un temporaneo creato dalla normalizzazione
        /// </summary>
        public bool IsTemporary { get; }

        /// <summary>
        /// Motivo del fallimento, vuoto se la normalizzazione è riuscita
        /// </summary>
        public string Error { get; }

        /// <summary>
        /// True se il Matroska è disponibile
        /// </summary>
        public bool Success => this.Error.Length == 0;

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Cancella il temporaneo, se esiste
        /// </summary>
        public void Dispose()
        {
            if (!this._disposed && this.IsTemporary)
            {
                FileHelper.DeleteTempFile(this.Path);
            }

            this._disposed = true;
        }

        #endregion
    }
}
