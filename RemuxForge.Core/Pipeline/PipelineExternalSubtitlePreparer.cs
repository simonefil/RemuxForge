using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using RemuxForge.Core.Subtitles;
using RemuxForge.Core.Tools;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RemuxForge.Core.Pipeline
{
    /// <summary>
    /// Prepara i sottotitoli esterni di un episodio per il mux. Quelli sulla base del Lang seguono EditMap e canvas come le
    /// tracce Lang, lavorando su copie nella cartella del chiamante; il file dell'utente non si scrive mai
    /// </summary>
    public class PipelineExternalSubtitlePreparer
    {
        #region Variabili di classe

        /// <summary>
        /// Risolutore dei tool esterni per il canvas rewrite
        /// </summary>
        private readonly ToolPathResolverService _toolPathResolver;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="toolPathResolver">Risolutore dei tool esterni</param>
        public PipelineExternalSubtitlePreparer(ToolPathResolverService toolPathResolver)
        {
            this._toolPathResolver = toolPathResolver;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Prepara i sottotitoli esterni del record nell'ordine dei file
        /// </summary>
        /// <param name="record">Record in elaborazione, con EditMap e sottotitoli esterni</param>
        /// <param name="media">Matroska dell'elaborazione, per la geometria del canvas</param>
        /// <param name="options">Opzioni operative</param>
        /// <param name="ffmpegPath">Percorso ffmpeg per il canvas rewrite</param>
        /// <param name="folder">Cartella in cui scrivere i sottotitoli riscritti</param>
        /// <param name="processedFiles">File riscritti per ID negativo</param>
        /// <param name="prepared">Sottotitoli pronti per il comando</param>
        /// <returns>False se un sottotitolo non entra nel mux: il record è in errore con il motivo</returns>
        public bool Prepare(FileProcessingRecord record, PipelineRecordMedia media, Options options, string ffmpegPath, string folder, Dictionary<int, string> processedFiles, List<MergeExternalSubtitle> prepared)
        {
            bool applyEditMap = record.DeepAnalysisApplied && record.DeepAnalysisMap != null && record.DeepAnalysisMap.Operations.Count > 0;
            SubtitleTimelineEditService timeline = new SubtitleTimelineEditService(ffmpegPath, folder, AppSettingsService.Instance.Settings.Advanced.SubtitleEdit.FfmpegTimeoutMs, options.MkvMergePath, this._toolPathResolver);
            List<TrackInfo> tracks = new List<TrackInfo>();
            List<TrackInfo> rewritten = new List<TrackInfo>();
            string label = Path.GetFileNameWithoutExtension(record.SourceFilePath);

            for (int i = 0; i < record.ExternalSubtitles.Count; i++)
            {
                ExternalSubtitle subtitle = record.ExternalSubtitles[i];
                TrackInfo track = subtitle.ToTrack(-(i + 1));
                string name = Path.GetFileName(subtitle.FilePath);
                string file;
                bool emptyTrack = false;
                try
                {
                    subtitle.Validate();
                    tracks.Add(track);
                    if (!subtitle.FollowsLang || (!applyEditMap && !options.SubtitleCanvasRewrite))
                        continue;

                    if (options.DryRun)
                        file = "<processed-subtitle:external-" + (i + 1) + ">";
                    else if (applyEditMap)
                    {
                        ConsoleHelper.Write(LogSection.Deep, LogLevel.Notice, AppText.F("remux.externalSubtitles.applyEditMap", name, record.DeepAnalysisMap.Operations.Count));
                        file = timeline.ApplyExternal(subtitle, record.DeepAnalysisMap, label, out emptyTrack);
                    }
                    else
                    {
                        // Il canvas rewrite lavora su una copia: il testo in UTF-8, le immagini in copia
                        file = Path.Combine(folder, label + "_ext_" + Guid.NewGuid().ToString("N").Substring(0, 8) + Path.GetExtension(subtitle.FilePath).ToLowerInvariant());
                        if (subtitle.IsText)
                            File.WriteAllText(file, subtitle.ReadText(), new UTF8Encoding(false));
                        else
                        {
                            File.Copy(subtitle.FilePath, file);
                            if (subtitle.Codec == ExternalSubtitle.CODEC_VOBSUB)
                                File.Copy(Path.ChangeExtension(subtitle.FilePath, ".sub"), Path.ChangeExtension(file, ".sub"));
                        }
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    record.Fail(LogSection.Merge, ex.Message);
                    return false;
                }

                if (emptyTrack)
                {
                    // Un sottotitolo senza cue dopo i tagli non può entrare nel mux
                    ConsoleHelper.Write(LogSection.Deep, LogLevel.Notice, AppText.F("remux.externalSubtitles.empty", name));
                    tracks.Remove(track);
                }
                else if (string.IsNullOrEmpty(file))
                {
                    record.Fail(LogSection.Deep, AppText.F("remux.externalSubtitles.editMapFailed", name));
                    return false;
                }
                else
                {
                    processedFiles[track.Id] = file;
                    rewritten.Add(track);
                }
            }

            if (options.SubtitleCanvasRewrite && rewritten.Count > 0)
                new SubtitleCanvasRewriteService(this._toolPathResolver).ProcessImportedSubtitles(record, media, rewritten, processedFiles, options, ffmpegPath, folder);

            foreach (TrackInfo track in tracks)
            {
                ExternalSubtitle subtitle = record.ExternalSubtitles[-track.Id - 1];
                prepared.Add(processedFiles.TryGetValue(track.Id, out string file)
                    ? new MergeExternalSubtitle(file, track, subtitle.FollowsLang, "")
                    : new MergeExternalSubtitle(subtitle.FilePath, track, subtitle.FollowsLang, subtitle.CommandCharset()));
            }

            return true;
        }

        #endregion
    }
}
