using RemuxForge.Core.Audio;
using RemuxForge.Core.Configuration;
using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;

namespace RemuxForge.Core.Pipeline
{
    /// <summary>
    /// Costruisce richieste audio coerenti tra preview e processing effettivo
    /// </summary>
    public class PipelineAudioProcessingRequestBuilder
    {
        #region Metodi pubblici

        /// <summary>
        /// Costruisce la richiesta audio usando solo tracce che finiranno nel file di output
        /// </summary>
        /// <param name="record">Record elaborazione corrente</param>
        /// <param name="media">Matroska letti per il record: quelli dell'elaborazione, oppure gli originali per l'anteprima</param>
        /// <param name="options">Opzioni correnti</param>
        /// <param name="conversion">Conversione associata a ogni traccia della richiesta; quelle Lang della selezione della coppia,
        /// quando la selezione le porta, valgono al loro posto per le tracce Lang</param>
        /// <param name="sourceInfo">Metadata source</param>
        /// <param name="langInfo">Metadata language</param>
        /// <param name="sourceTracks">Tracce source</param>
        /// <param name="sourceAudioIds">ID audio source mantenuti</param>
        /// <param name="audioTracks">Tracce audio language importate</param>
        /// <param name="needsMerge">True se merge language attivo</param>
        /// <param name="filterSourceAudio">True se filtro source audio attivo</param>
        /// <param name="effectiveAudioDelay">Delay audio effettivo</param>
        /// <returns>Richiesta audio per planner/render</returns>
        public AudioProcessingRequest Build(FileProcessingRecord record, PipelineRecordMedia media, Options options, AudioConversion conversion, MkvFileInfo sourceInfo, MkvFileInfo langInfo, List<TrackInfo> sourceTracks, List<int> sourceAudioIds, List<TrackInfo> audioTracks, bool needsMerge, bool filterSourceAudio, int effectiveAudioDelay)
        {
            AudioProcessingRequest request = new AudioProcessingRequest();
            List<TrackInfo> finalSourceAudioTracks = this.ResolveFinalSourceAudioTracks(sourceTracks, sourceAudioIds, filterSourceAudio);
            bool deepAudioRequired = record.DeepAnalysisApplied && record.DeepAnalysisMap != null && (record.DeepAnalysisMap.Operations.Count > 0 || record.DeepAnalysisMap.LanguageAudioOffsetMs != 0) && audioTracks.Count > 0;
            bool sourceFillRequired = options.AudioSourceFillThresholdMs > 0;
            bool mandatoryLangProcessing = audioTracks.Count > 0 && OptionsValidator.RequiresTimelineAudioProcessing(options, needsMerge);

            request.Record = record;
            request.Options = options;
            request.SourceFilePath = media.SourcePath;
            request.LanguageFilePath = needsMerge ? media.LangPath : "";
            request.SourceInfo = sourceInfo;
            request.LangInfo = langInfo;
            request.LangEditMap = record.DeepAnalysisMap;
            request.EffectiveAudioDelayMs = effectiveAudioDelay;
            request.MandatoryLangProcessing = mandatoryLangProcessing;
            this.ResolveOnlyWhereNeeded(request, record, options, audioTracks);

            if (options.AudioProcessingScope == "all")
            {
                this.AddSourceGenericTracks(request, finalSourceAudioTracks, conversion);
                this.AddLangGenericTracks(request, record, audioTracks, conversion);
            }
            else if (options.AudioProcessingScope == "lang")
            {
                if (needsMerge)
                {
                    this.AddLangGenericTracks(request, record, audioTracks, conversion);
                }
                else
                {
                    this.AddSourceGenericTracks(request, finalSourceAudioTracks, conversion);
                }
            }

            if (mandatoryLangProcessing || deepAudioRequired || sourceFillRequired || request.OnlyWhereNeededLangTrackIds.Count > 0)
            {
                this.AddMissingLangTracks(request, record, audioTracks, conversion);
            }

            return request;
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Con la sincronizzazione automatica raccoglie le tracce Lang da convertire solo dove l'episodio le riscrive: tutte con
        /// «Solo dove serve», oppure quelle la cui conversione di riga non vale per tutti gli episodi
        /// </summary>
        private void ResolveOnlyWhereNeeded(AudioProcessingRequest request, FileProcessingRecord record, Options options, List<TrackInfo> tracks)
        {
            if (!options.DeepAnalysis)
                return;

            Dictionary<int, AudioConversion> conversions = record.ExplicitTrackSelection?.LangAudioConversions;
            for (int i = 0; i < tracks.Count; i++)
            {
                if (options.AudioProcessingScope == Options.AUDIO_SCOPE_NEEDED ||
                    conversions != null && conversions.TryGetValue(tracks[i].Id, out AudioConversion conversion) && conversion != null && !conversion.AllEpisodes)
                {
                    request.OnlyWhereNeededLangTrackIds.Add(tracks[i].Id);
                }
            }
        }

        /// <summary>
        /// Aggiunge tracce source allo scope generico, con la loro conversione
        /// </summary>
        private void AddSourceGenericTracks(AudioProcessingRequest request, List<TrackInfo> tracks, AudioConversion conversion)
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                request.SourceTracksToProcess.Add(tracks[i]);
                request.GenericSourceTrackIds.Add(tracks[i].Id);
                request.SourceConversions[tracks[i].Id] = conversion;
            }
        }

        /// <summary>
        /// Aggiunge tracce language allo scope generico, con la loro conversione; con le conversioni per traccia della selezione entrano
        /// solo le tracce che ne hanno una. Le tracce da convertire solo dove servono restano fuori
        /// </summary>
        private void AddLangGenericTracks(AudioProcessingRequest request, FileProcessingRecord record, List<TrackInfo> tracks, AudioConversion conversion)
        {
            Dictionary<int, AudioConversion> conversions = record.ExplicitTrackSelection?.LangAudioConversions;
            for (int i = 0; i < tracks.Count; i++)
            {
                AudioConversion trackConversion = conversion;
                if (conversions != null && !conversions.TryGetValue(tracks[i].Id, out trackConversion) || request.OnlyWhereNeededLangTrackIds.Contains(tracks[i].Id))
                    continue;
                request.LangTracksToProcess.Add(tracks[i]);
                request.GenericLangTrackIds.Add(tracks[i].Id);
                request.LangConversions[tracks[i].Id] = trackConversion;
            }
        }

        /// <summary>
        /// Aggiunge tracce language richieste da deep/source-fill senza marcarle come generiche, con la loro conversione
        /// </summary>
        private void AddMissingLangTracks(AudioProcessingRequest request, FileProcessingRecord record, List<TrackInfo> tracks, AudioConversion conversion)
        {
            Dictionary<int, AudioConversion> conversions = record.ExplicitTrackSelection?.LangAudioConversions;
            for (int i = 0; i < tracks.Count; i++)
            {
                bool containsTrack = false;
                for (int trackIndex = 0; trackIndex < request.LangTracksToProcess.Count; trackIndex++)
                {
                    if (request.LangTracksToProcess[trackIndex].Id == tracks[i].Id)
                    {
                        containsTrack = true;
                        break;
                    }
                }

                if (!containsTrack)
                {
                    request.LangTracksToProcess.Add(tracks[i]);
                    request.LangConversions[tracks[i].Id] = conversions != null ? conversions.GetValueOrDefault(tracks[i].Id) : conversion;
                }
            }
        }

        /// <summary>
        /// Risolve le tracce audio sorgente che saranno presenti nell'output
        /// </summary>
        /// <param name="sourceTracks">Tracce source</param>
        /// <param name="sourceAudioIds">ID audio source mantenuti</param>
        /// <param name="filterSourceAudio">True se il filtro source audio è attivo</param>
        /// <returns>Tracce source audio finali</returns>
        private List<TrackInfo> ResolveFinalSourceAudioTracks(List<TrackInfo> sourceTracks, List<int> sourceAudioIds, bool filterSourceAudio)
        {
            List<TrackInfo> result = new List<TrackInfo>();
            if (sourceTracks == null)
            {
                return result;
            }

            for (int i = 0; i < sourceTracks.Count; i++)
            {
                if (!string.Equals(sourceTracks[i].Type, "audio", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (filterSourceAudio && !sourceAudioIds.Contains(sourceTracks[i].Id))
                {
                    continue;
                }
                result.Add(sourceTracks[i]);
            }

            return result;
        }

        #endregion
    }
}
