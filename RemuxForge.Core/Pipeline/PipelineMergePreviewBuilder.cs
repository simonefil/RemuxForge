using RemuxForge.Core.Audio;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Media.Mkv;
using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;

namespace RemuxForge.Core.Pipeline
{
    /// <summary>
    /// Costruzione preview comando mkvmerge per record analizzati
    /// </summary>
    public class PipelineMergePreviewBuilder
    {
        #region Variabili di classe

        private PipelineTrackMapper _trackMapper;
        private PipelineOutputManager _outputManager;
        private PipelineAudioProcessingRequestBuilder _audioRequestBuilder;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="trackMapper">Mapper tracce pipeline</param>
        /// <param name="outputManager">Gestore output pipeline</param>
        public PipelineMergePreviewBuilder(PipelineTrackMapper trackMapper, PipelineOutputManager outputManager)
        {
            this._trackMapper = trackMapper;
            this._outputManager = outputManager;
            this._audioRequestBuilder = new PipelineAudioProcessingRequestBuilder();
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Costruisce anteprima e argomenti merge per un record
        /// </summary>
        /// <param name="record">Record in elaborazione</param>
        /// <param name="options">Opzioni operative</param>
        /// <param name="mkvService">Servizio mkvmerge</param>
        /// <param name="fileInfoProvider">Provider metadata file</param>
        /// <param name="needsMerge">True se serve merge</param>
        /// <param name="needsRemux">True se serve remux</param>
        /// <param name="codecPatterns">Pattern codec lingua</param>
        /// <param name="sourceAudioCodecPatterns">Pattern codec audio sorgente</param>
        /// <param name="ffmpegPath">Percorso ffmpeg per fallback durata preview audio</param>
        public void Build(FileProcessingRecord record, Options options, MkvToolsService mkvService, Func<string, MkvFileInfo> fileInfoProvider, bool needsMerge, bool needsRemux, string[] codecPatterns, string[] sourceAudioCodecPatterns, string ffmpegPath)
        {
            record.MergeCommand = "";
            if (record.ExplicitTrackSelection != null && !record.ExplicitTrackSelection.HasLangTracks && record.ExternalSubtitles.Count == 0)
            {
                record.ApplyTrackSelection(record.ExplicitTrackSelection);
                return;
            }
            // Anche un record fallito deve avere tracce e piano audio: l'editor EditMap serve proprio a sistemarlo a mano
            if (record.Status != FileStatus.Analyzed && record.Status != FileStatus.Error && record.Status != FileStatus.MuxError)
                return;
            int effectiveAudioDelay = record.SyncOffsetMs + options.AudioDelay + record.ManualAudioDelayMs;
            int effectiveSubDelay = record.SyncOffsetMs + options.SubtitleDelay + record.ManualSubDelayMs;
            string stretchFactor = record.StretchFactor;
            MkvFileInfo sourceInfo;
            MkvFileInfo langInfo = null;
            List<TrackInfo> sourceTracks;
            List<TrackInfo> langTracks = null;
            List<int> sourceAudioIds;
            List<int> sourceSubIds;
            List<TrackInfo> audioTracks;
            List<TrackInfo> subtitleTracks;
            bool filterSourceAudio;
            bool filterSourceSubs;
            Dictionary<int, string> convertedSourceTracks = new Dictionary<int, string>();
            Dictionary<int, string> convertedLangTracks = new Dictionary<int, string>();
            Dictionary<int, TrackInfo> processedSourceAudioInfo = new Dictionary<int, TrackInfo>();
            Dictionary<int, TrackInfo> processedLangAudioInfo = new Dictionary<int, TrackInfo>();
            Dictionary<int, string> processedLangSubTracks = new Dictionary<int, string>();
            HashSet<int> audioDelayBypassedLangIds = new HashSet<int>();
            string outputPath;
            List<string> mergeArgs;
            bool hasWork;
            sourceInfo = fileInfoProvider(record.SourceFilePath);
            sourceTracks = (sourceInfo != null) ? sourceInfo.Tracks : null;

            if (needsMerge && !string.IsNullOrEmpty(record.LangFilePath))
            {
                langInfo = fileInfoProvider(record.LangFilePath);
                langTracks = (langInfo != null) ? langInfo.Tracks : null;
            }

            if (sourceTracks != null)
            {
                ResolvedRemuxTracks resolved = PipelineTrackSelectionResolver.Resolve(record, options, sourceTracks, langTracks, mkvService, codecPatterns, sourceAudioCodecPatterns);
                sourceAudioIds = resolved.SourceAudioIds;
                sourceSubIds = resolved.SourceSubIds;
                audioTracks = resolved.LangAudioTracks;
                subtitleTracks = resolved.LangSubTracks;
                filterSourceAudio = resolved.FilterSourceAudio;
                filterSourceSubs = resolved.FilterSourceSubs;

                hasWork = needsMerge ? (audioTracks.Count > 0 || subtitleTracks.Count > 0 || record.ExternalSubtitles.Count > 0) : needsRemux;
                if (needsMerge && langTracks != null && !hasWork && options.SkipPairsWithoutSelectedLangTracks)
                {
                    record.ApplySelectionSkip(true);
                    return;
                }

                record.KeptSourceAudioIds = sourceAudioIds;
                record.KeptSourceSubIds = sourceSubIds;
                record.ImportedAudioTracks = audioTracks;
                record.ImportedSubTracks = subtitleTracks;
                record.DisplayAudioFormat = Utils.FormatAudioFormat(options.AudioFormat);
                this._trackMapper.PopulateResultLanguages(record, sourceTracks, sourceAudioIds, audioTracks, subtitleTracks, filterSourceAudio, filterSourceSubs);

                if (hasWork)
                {
                    if (record.DeepAnalysisApplied && record.DeepAnalysisMap != null && record.DeepAnalysisMap.Operations.Count > 0)
                    {
                        for (int subtitleIndex = 0; subtitleIndex < subtitleTracks.Count; subtitleIndex++)
                            processedLangSubTracks[subtitleTracks[subtitleIndex].Id] = "<processed-subtitle:lang-track-" + subtitleTracks[subtitleIndex].Id + ">";
                    }
                    if (!this.BuildAudioPreview(record, options, mkvService, sourceInfo, langInfo, sourceTracks, sourceAudioIds, audioTracks, needsMerge, filterSourceAudio, ffmpegPath, convertedSourceTracks, convertedLangTracks, processedSourceAudioInfo, processedLangAudioInfo, audioDelayBypassedLangIds, ref effectiveAudioDelay))
                    {
                        record.MergeCommand = "";
                        return;
                    }
                    outputPath = this._outputManager.ComputeFinalOutputPath(record.SourceFilePath, options);

                    MergeRequest mergeReq = new MergeRequest();
                    mergeReq.SourceFile = record.SourceFilePath;
                    mergeReq.LanguageFile = needsMerge ? record.LangFilePath : "";
                    mergeReq.OutputFile = outputPath;
                    mergeReq.SourceAudioIds = sourceAudioIds;
                    mergeReq.SourceAudioTracks = this._trackMapper.FilterTracksByIds(sourceTracks, sourceAudioIds);
                    mergeReq.SourceSubIds = sourceSubIds;
                    mergeReq.LangAudioTracks = audioTracks;
                    mergeReq.LangSubTracks = subtitleTracks;
                    mergeReq.AudioDelayMs = effectiveAudioDelay;
                    mergeReq.SubDelayMs = effectiveSubDelay;
                    mergeReq.FilterSourceAudio = filterSourceAudio || convertedSourceTracks.Count > 0;
                    mergeReq.FilterSourceSubs = filterSourceSubs;
                    mergeReq.SubtitleStretchFactor = stretchFactor;
                    mergeReq.SourceTitle = (sourceInfo != null) ? sourceInfo.ContainerTitle : "";
                    mergeReq.ConvertedSourceTracks = convertedSourceTracks;
                    mergeReq.ConvertedLangTracks = convertedLangTracks;
                    if (record.AudioProcessingPreview != null)
                    {
                        record.AudioProcessingPreview.AddRequiredLangTrackIds(mergeReq.RequiredProcessedLangTrackIds);
                    }
                    mergeReq.ProcessedSourceAudioInfo = processedSourceAudioInfo;
                    mergeReq.ProcessedLangAudioInfo = processedLangAudioInfo;
                    mergeReq.ProcessedLangSubTracks = processedLangSubTracks;
                    mergeReq.AudioDelayBypassedLangIds = audioDelayBypassedLangIds;
                    if (options.CopyLangChapters && needsMerge)
                    {
                        // In anteprima i capitoli lang non vengono letti: il segnaposto mostra dove entrerà l'XML ricalcolato
                        mergeReq.ReplaceSourceChapters = true;
                        mergeReq.ChaptersFile = "<lang-chapters.xml>";
                    }
                    // Gli esterni da riscrivere entrano come segnaposto, come i sottotitoli Lang della EditMap
                    for (int externalIndex = 0; externalIndex < record.ExternalSubtitles.Count; externalIndex++)
                    {
                        ExternalSubtitle external = record.ExternalSubtitles[externalIndex];
                        TrackInfo externalTrack = external.ToTrack(-(externalIndex + 1));
                        mergeReq.ExternalSubtitles.Add(external.FollowsLang && ((record.DeepAnalysisApplied && record.DeepAnalysisMap != null && record.DeepAnalysisMap.Operations.Count > 0) || options.SubtitleCanvasRewrite)
                            ? new MergeExternalSubtitle("<processed-subtitle:external-" + (externalIndex + 1) + ">", externalTrack, true, "")
                            : new MergeExternalSubtitle(external.FilePath, externalTrack, external.FollowsLang, external.CommandCharset()));
                    }
                    mergeArgs = mkvService.BuildMergeArguments(mergeReq);

                    record.MergeCommand = mkvService.FormatMergeCommand(mergeArgs);
                }
            }
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Calcola il piano audio preview e crea placeholder processati coerenti con dry-run
        /// </summary>
        /// <param name="record">Record in elaborazione</param>
        /// <param name="options">Opzioni operative</param>
        /// <param name="mkvService">Servizio mkvmerge</param>
        /// <param name="sourceInfo">Metadata source</param>
        /// <param name="langInfo">Metadata language</param>
        /// <param name="sourceTracks">Tracce source</param>
        /// <param name="sourceAudioIds">ID audio source mantenuti</param>
        /// <param name="audioTracks">Tracce audio language importate</param>
        /// <param name="needsMerge">True se merge language attivo</param>
        /// <param name="filterSourceAudio">True se filtro source audio attivo</param>
        /// <param name="ffmpegPath">Percorso ffmpeg</param>
        /// <param name="convertedSourceTracks">Placeholder source processati</param>
        /// <param name="convertedLangTracks">Placeholder language processati</param>
        /// <param name="processedSourceAudioInfo">Metadata stimati source</param>
        /// <param name="processedLangAudioInfo">Metadata stimati language</param>
        /// <param name="audioDelayBypassedLangIds">Tracce language con delay materializzato</param>
        /// <param name="effectiveAudioDelay">Delay audio effettivo modificabile</param>
        private bool BuildAudioPreview(FileProcessingRecord record, Options options, MkvToolsService mkvService, MkvFileInfo sourceInfo, MkvFileInfo langInfo, List<TrackInfo> sourceTracks, List<int> sourceAudioIds, List<TrackInfo> audioTracks, bool needsMerge, bool filterSourceAudio, string ffmpegPath, Dictionary<int, string> convertedSourceTracks, Dictionary<int, string> convertedLangTracks, Dictionary<int, TrackInfo> processedSourceAudioInfo, Dictionary<int, TrackInfo> processedLangAudioInfo, HashSet<int> audioDelayBypassedLangIds, ref int effectiveAudioDelay)
        {
            AudioProcessingRequest request;
            AudioProcessingPlanner planner;
            AudioProcessingPlan plan;
            List<AudioTrackProcessingPlan> plannedTracks;
            bool deepAudioRequired;
            bool processingPossible;

            deepAudioRequired = record.DeepAnalysisApplied && record.DeepAnalysisMap != null && (record.DeepAnalysisMap.Operations.Count > 0 || record.DeepAnalysisMap.LanguageAudioOffsetMs != 0) && audioTracks.Count > 0;
            processingPossible = options.AudioProcessingScope != "disabled" || options.AudioSourceFillThresholdMs > 0 || deepAudioRequired;
            if (!processingPossible || string.IsNullOrEmpty(options.AudioFormat))
            {
                record.AudioProcessingPreview = null;
                return true;
            }

            request = this._audioRequestBuilder.Build(record, PipelineRecordMedia.Originals(record), options, AudioConversion.FromOptions(options), sourceInfo, langInfo, sourceTracks, sourceAudioIds, audioTracks, needsMerge, filterSourceAudio, effectiveAudioDelay);
            if (request.SourceTracksToProcess.Count == 0 && request.LangTracksToProcess.Count == 0)
            {
                record.AudioProcessingPreview = null;
                return true;
            }

            planner = new AudioProcessingPlanner(mkvService, ffmpegPath);
            plan = planner.BuildPlan(request, true);
            request.Plan = plan;
            record.AudioProcessingPreview = plan;
            plannedTracks = plan.GetAllTracks();
            for (int i = 0; i < plannedTracks.Count; i++)
            {
                AudioTrackProcessingPlan trackPlan = plannedTracks[i];
                if (!string.IsNullOrEmpty(trackPlan.ErrorMessage))
                {
                    record.FailPreview(trackPlan.ErrorMessage);
                    return false;
                }
            }
            record.ClearPreviewError();
            AudioProcessingDryRunHelper.AddPlaceholders(plan, convertedSourceTracks, convertedLangTracks, processedSourceAudioInfo, processedLangAudioInfo, audioDelayBypassedLangIds);

            this.EnsureSourceAudioIdsForProcessedTracks(sourceTracks, sourceAudioIds, convertedSourceTracks, filterSourceAudio);

            return true;
        }

        /// <summary>
        /// Garantisce che il comando preview mantenga anche le tracce source non renderizzate quando almeno una source viene processata
        /// </summary>
        /// <param name="sourceTracks">Tracce file sorgente</param>
        /// <param name="sourceAudioIds">ID audio sorgente da aggiornare</param>
        /// <param name="convertedSourceTracks">Tracce source processate come file separati</param>
        /// <param name="filterSourceAudio">True se il filtro source audio è attivo</param>
        private void EnsureSourceAudioIdsForProcessedTracks(List<TrackInfo> sourceTracks, List<int> sourceAudioIds, Dictionary<int, string> convertedSourceTracks, bool filterSourceAudio)
        {
            if (convertedSourceTracks == null || convertedSourceTracks.Count == 0)
            {
                return;
            }

            if (!filterSourceAudio && sourceTracks != null)
            {
                /*
                 * SOURCE AUDIO NON FILTRATO
                 */
                for (int i = 0; i < sourceTracks.Count; i++)
                {
                    if (string.Equals(sourceTracks[i].Type, "audio", StringComparison.OrdinalIgnoreCase) && !sourceAudioIds.Contains(sourceTracks[i].Id))
                    {
                        sourceAudioIds.Add(sourceTracks[i].Id);
                    }
                }
                return;
            }

            foreach (int sourceTrackId in convertedSourceTracks.Keys)
            {
                if (!sourceAudioIds.Contains(sourceTrackId))
                {
                    sourceAudioIds.Add(sourceTrackId);
                }
            }
        }

        #endregion
    }
}
