using RemuxForge.Core.Analysis.Speed;
using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Media.Mkv;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace RemuxForge.Core.Audio
{
    /// <summary>
    /// Calcola il piano audio condiviso da preview, dry-run e render effettivo
    /// </summary>
    public class AudioProcessingPlanner
    {
        #region Variabili di classe

        /// <summary>
        /// Servizio mkvtools usato per match lingua source-fill
        /// </summary>
        private readonly MkvToolsService _mkvToolsService;

        /// <summary>
        /// Percorso ffmpeg per fallback lettura durata media
        /// </summary>
        private readonly string _ffmpegPath;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore planner audio
        /// </summary>
        /// <param name="mkvToolsService">Servizio mkvtools</param>
        /// <param name="ffmpegPath">Percorso ffmpeg</param>
        public AudioProcessingPlanner(MkvToolsService mkvToolsService, string ffmpegPath)
        {
            this._mkvToolsService = mkvToolsService;
            this._ffmpegPath = ffmpegPath != null ? ffmpegPath : "";
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Costruisce il piano audio per una richiesta pipeline
        /// </summary>
        /// <param name="request">Richiesta audio corrente</param>
        /// <param name="probeMissingDurations">True per usare ffmpeg quando mkvmerge non espone durate</param>
        /// <returns>Piano audio deterministico per la richiesta</returns>
        public AudioProcessingPlan BuildPlan(AudioProcessingRequest request, bool probeMissingDurations)
        {
            AudioProcessingPlan result = new AudioProcessingPlan();

            if (request == null || request.Options == null)
            {
                return result;
            }

            if (request.SourceTracksToProcess != null)
            {
                for (int i = 0; i < request.SourceTracksToProcess.Count; i++)
                {
                    result.SourceTracks.Add(this.BuildTrackPlan(request, request.SourceTracksToProcess[i], true, request.GenericSourceTrackIds.Contains(request.SourceTracksToProcess[i].Id), probeMissingDurations));
                }
            }

            if (request.LangTracksToProcess != null)
            {
                for (int i = 0; i < request.LangTracksToProcess.Count; i++)
                {
                    result.LangTracks.Add(this.BuildTrackPlan(request, request.LangTracksToProcess[i], false, request.GenericLangTrackIds.Contains(request.LangTracksToProcess[i].Id), probeMissingDurations));
                }
            }

            return result;
        }

        /// <summary>
        /// Indica se un'operazione verrà riempita con audio source secondo soglia e modalità configurate
        /// </summary>
        /// <param name="operation">Operazione da valutare</param>
        /// <param name="options">Opzioni correnti</param>
        /// <param name="stretchRatio">Rapporto stretch applicato alla timeline lang</param>
        /// <returns>True per un INSERT_SILENCE che il render riempirà con audio source</returns>
        public static bool IsSourceFilledOperation(EditOperation operation, Options options, double stretchRatio)
        {
            if (operation == null || options == null || options.AudioSourceFillThresholdMs <= 0 || string.IsNullOrEmpty(options.AudioSourceFillLanguage))
            {
                return false;
            }

            if (!string.Equals(operation.Type, EditOperation.INSERT_SILENCE, StringComparison.Ordinal) ||
                EditMapTimelineHelper.LanguageDurationToRenderedDurationMs(operation.DurationMs, stretchRatio) <= options.AudioSourceFillThresholdMs)
            {
                return false;
            }

            // La deep analysis materializza testa e coda come operazioni invece che come delay di
            // contenitore: le tre spunte dicono dove il riempimento è ammesso, non se esiste
            if (string.Equals(operation.Scope, EditOperation.SCOPE_HEAD, StringComparison.Ordinal))
            {
                return options.AudioSourceFillStart;
            }
            if (string.Equals(operation.Scope, EditOperation.SCOPE_TAIL, StringComparison.Ordinal))
            {
                return options.AudioSourceFillEnd;
            }
            return options.AudioSourceFillInsertSilence;
        }

        /// <summary>
        /// Scrive il gain source fill configurato negli INSERT_SILENCE che verranno riempiti con audio source
        /// </summary>
        /// <param name="editMap">EditMap appena prodotta dall'analisi</param>
        /// <param name="options">Opzioni correnti</param>
        /// <param name="stretchFactor">Fattore stretch del record, vuoto senza stretch</param>
        public static void ApplySourceFillGain(EditMap editMap, Options options, string stretchFactor)
        {
            double stretchRatio = 1.0;
            if (editMap == null || editMap.Operations == null || options == null)
            {
                return;
            }

            if (!string.IsNullOrEmpty(stretchFactor) && !SpeedCorrectionService.TryParseStretchFactor(stretchFactor, out stretchRatio, out _))
            {
                stretchRatio = 1.0;
            }

            for (int i = 0; i < editMap.Operations.Count; i++)
            {
                if (IsSourceFilledOperation(editMap.Operations[i], options, stretchRatio))
                {
                    editMap.Operations[i].GainDb = options.AudioSourceFillGainDb;
                }
            }
        }

        /// <summary>
        /// True se il piano userà davvero segmenti source, non solo stretch/delay/render lang
        /// </summary>
        /// <param name="plan">Piano source-fill</param>
        /// <returns>True se verranno usati segmenti audio source</returns>
        public bool HasActualSourceFill(AudioSourceFillPlan plan)
        {
            if (plan == null)
            {
                return false;
            }

            return plan.StartFillMs > 0 || plan.EndFillMs > 0 || (plan.SourceFilledOperations != null && plan.SourceFilledOperations.Count > 0);
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Costruisce il piano di una singola traccia secondo la stessa priorità del render effettivo
        /// </summary>
        /// <param name="request">Richiesta audio corrente</param>
        /// <param name="track">Traccia da pianificare</param>
        /// <param name="isSource">True se la traccia arriva dal source</param>
        /// <param name="genericProcessing">True se rientra nello scope audio generico</param>
        /// <param name="probeMissingDurations">True per usare ffmpeg quando mancano durate metadata</param>
        /// <returns>Piano traccia audio</returns>
        private AudioTrackProcessingPlan BuildTrackPlan(AudioProcessingRequest request, TrackInfo track, bool isSource, bool genericProcessing, bool probeMissingDurations)
        {
            AudioTrackProcessingPlan result = new AudioTrackProcessingPlan();
            bool sourceFillActive;
            double stretchRatio;

            result.IsSource = isSource;
            result.Track = track;
            result.GenericProcessing = genericProcessing;
            result.TimelinePolicyRenderRequired = !isSource && request.MandatoryLangProcessing && !(track != null && request.OnlyWhereNeededLangTrackIds.Contains(track.Id));

            if (track == null)
            {
                result.ErrorMessage = AppText.T("remux.audio.invalidTrack");
                return result;
            }

            result.Conversion = request.ConversionOf(track, isSource);
            if (result.Conversion == null || string.IsNullOrEmpty(result.Conversion.Format))
            {
                result.ErrorMessage = AppText.T("remux.pipeline.audioFormatMissing");
                return result;
            }

            result.InitialTimelineOffsetMs = this.ResolveTrackTimelineOffsetMs(isSource ? request.SourceInfo : request.LangInfo, track) + (!isSource && request.LangEditMap != null ? request.LangEditMap.LanguageAudioOffsetMs : 0);

            if (CodecMapping.IsSpatialCodec(track))
            {
                result.ErrorMessage = AppText.T("remux.audio.spatialTrackSelectedShort");
                return result;
            }

            if (!isSource)
            {
                stretchRatio = this.ResolveStretchRatio(request, out string stretchError);
                result.StretchFactor = request.Record != null ? request.Record.StretchFactor : "";
                result.StretchRatio = stretchRatio;
                bool validTempo = AudioTempoFilterBuilder.TryBuild(stretchRatio, out double audioTempo, out string audioTempoFilter, out string tempoError);
                if (!string.IsNullOrEmpty(stretchError) || !validTempo)
                {
                    result.ErrorMessage = !string.IsNullOrEmpty(stretchError) ? stretchError : tempoError;
                    return result;
                }

                result.AudioTempo = audioTempo;
                result.AudioTempoFilter = audioTempoFilter;
                result.StretchRender = !AudioTempoFilterBuilder.IsIdentity(stretchRatio);
            }

            sourceFillActive = request.Options.AudioSourceFillThresholdMs > 0 &&
                !string.IsNullOrEmpty(request.Options.AudioSourceFillLanguage) &&
                (request.Options.AudioSourceFillStart || request.Options.AudioSourceFillEnd || request.Options.AudioSourceFillInsertSilence);

            if (!isSource && sourceFillActive)
            {
                /*
                 * SOURCE FILL
                 */
                RemuxPairTrackSelection selection = request.Record?.ExplicitTrackSelection;
                if (selection == null && request.Options.ExplicitTrackSelection != null)
                    throw new InvalidOperationException(AppText.T("remuxConfiguration.selectionMissingPair"));
                result.SourceFillTrack = PipelineTrackSelectionResolver.ResolveSourceFillTrack(selection,
                    request.SourceInfo?.Tracks, request.Options.AudioSourceFillLanguage, this._mkvToolsService);
                if (result.SourceFillTrack != null)
                {
                    result.SourceFillConfigured = true;
                    result.SourceFillPlan = this.BuildSourceFillPlan(request, result.SourceFillTrack, track, probeMissingDurations);
                    result.SourceFillHasWork = result.SourceFillPlan != null && result.SourceFillPlan.HasWork;
                    result.ActualSourceFill = this.HasActualSourceFill(result.SourceFillPlan);
                }
                else if (PipelineTrackSelectionResolver.IsSourceFillTrackExcluded(selection, request.SourceInfo?.Tracks, request.Options.AudioSourceFillLanguage, this._mkvToolsService))
                {
                    result.ErrorMessage = PipelineTrackSelectionResolver.SourceFillSelectionError(selection, request.Options.AudioSourceFillLanguage);
                    return result;
                }
                else
                {
                    // Il Source non ha la lingua: la coppia procede come senza source fill, e i buchi restano silenzio
                    result.WarningMessage = AppText.F("remux.audio.sourceFillUnavailable", request.Record?.SourceFileName, request.Options.AudioSourceFillLanguage);
                }
            }

            if (result.SourceFillHasWork && result.SourceFillPlan != null)
            {
                result.RenderRequired = true;
                result.BypassAudioDelay = result.SourceFillPlan.StartFillMs > 0 || result.SourceFillPlan.MaterializesExternalSync;
            }
            else if (!isSource && request.LangEditMap != null && request.LangEditMap.Operations != null && request.LangEditMap.Operations.Count > 0)
            {
                result.DeepEditRender = true;
                result.RenderRequired = true;
            }
            else if (!isSource && (result.StretchRender || result.TimelinePolicyRenderRequired || request.LangEditMap != null && request.LangEditMap.LanguageAudioOffsetMs != 0))
            {
                result.RenderRequired = true;
            }
            else if (genericProcessing)
            {
                result.GenericRenderRequired = result.Conversion.RequiresRender(track);
                result.RenderRequired = result.GenericRenderRequired;
            }

            if (genericProcessing)
            {
                result.GenericRenderRequired = result.Conversion.RequiresRender(track);
                result.RenderRequired = result.RenderRequired || result.GenericRenderRequired;
            }

            return result;
        }

        /// <summary>
        /// Calcola quali porzioni source devono riempire inizio, fine o gap della traccia lang
        /// </summary>
        /// <param name="request">Richiesta audio corrente</param>
        /// <param name="sourceTrack">Traccia source candidata</param>
        /// <param name="langTrack">Traccia lang da completare</param>
        /// <param name="probeMissingDurations">True per usare ffmpeg quando mancano durate metadata</param>
        /// <returns>Piano source fill calcolato</returns>
        private AudioSourceFillPlan BuildSourceFillPlan(AudioProcessingRequest request, TrackInfo sourceTrack, TrackInfo langTrack, bool probeMissingDurations)
        {
            AudioSourceFillPlan result = new AudioSourceFillPlan();
            List<EditOperation> editOperations = this.GetSourceFillEditOperations(request.LangEditMap);
            int sourceDurationMs = this.ResolveVideoDurationMs(request.SourceInfo);
            int sourceTrackDurationMs = this.ResolveDeclaredTrackDurationMs(sourceTrack);
            double stretchRatio = this.ResolveStretchRatio(request, out _);
            int langDurationMs;
            int langStartMs = this.ResolveTrackTimelineOffsetMs(request.LangInfo, langTrack) + (request.LangEditMap != null ? request.LangEditMap.LanguageAudioOffsetMs : 0);

            if (sourceDurationMs <= 0)
            {
                sourceDurationMs = sourceTrackDurationMs;
            }

            langDurationMs = this.ResolveTrackDurationMs(request.LangInfo, langTrack);
            if (langDurationMs <= 0 && probeMissingDurations)
            {
                langDurationMs = this.ResolveMediaDurationMs(request.LanguageFilePath);
            }

            result.StretchRatio = stretchRatio;
            AudioTempoFilterBuilder.TryBuild(stretchRatio, out double audioTempo, out _, out _);
            result.LangTempo = audioTempo;
            result.SourceInitialTimelineOffsetMs = this.ResolveTrackTimelineOffsetMs(request.SourceInfo, sourceTrack);
            result.LangInitialTimelineOffsetMs = langStartMs;
            result.InitialSilenceMs = !AudioTempoFilterBuilder.IsIdentity(stretchRatio) && request.EffectiveAudioDelayMs > 0 ? request.EffectiveAudioDelayMs : 0;
            result.InitialTrimMs = !AudioTempoFilterBuilder.IsIdentity(stretchRatio) && request.EffectiveAudioDelayMs < 0 ? -request.EffectiveAudioDelayMs : 0;

            if (request.Options.AudioSourceFillStart && request.EffectiveAudioDelayMs > request.Options.AudioSourceFillThresholdMs)
            {
                result.StartFillMs = request.EffectiveAudioDelayMs;
                result.InitialSilenceMs = 0;
                result.InitialTrimMs = 0;
            }

            if (request.Options.AudioSourceFillEnd && sourceDurationMs > 0 && langDurationMs > 0)
            {
                int materializedDelayMs = result.StartFillMs + result.InitialSilenceMs - result.InitialTrimMs;
                if (materializedDelayMs == 0)
                {
                    materializedDelayMs = request.EffectiveAudioDelayMs;
                }
                int renderedLangDurationMs = (int)Math.Round((langDurationMs + langStartMs) * stretchRatio) + materializedDelayMs + this.ComputeEditMapDurationDeltaMs(editOperations, stretchRatio);
                int endFillMs = sourceDurationMs - renderedLangDurationMs;
                if (endFillMs > request.Options.AudioSourceFillThresholdMs)
                {
                    result.EndFillMs = endFillMs;
                    result.SourceDurationMs = sourceDurationMs;
                }
            }

            for (int i = 0; i < editOperations.Count; i++)
            {
                EditOperation operation = editOperations[i];
                result.InsertOperations.Add(operation);
                if (IsSourceFilledOperation(operation, request.Options, stretchRatio))
                {
                    result.SourceFilledOperations.Add(operation);
                }
            }

            return result;
        }

        /// <summary>
        /// Risolve lo stretch applicato alla traccia language
        /// </summary>
        /// <param name="request">Richiesta audio corrente</param>
        /// <param name="errorMessage">Errore di parsing, vuoto quando il rapporto è valido</param>
        /// <returns>Rapporto stretch o 1.0</returns>
        private double ResolveStretchRatio(AudioProcessingRequest request, out string errorMessage)
        {
            double result = 1.0;
            errorMessage = "";
            if (request != null && request.Record != null && !string.IsNullOrEmpty(request.Record.StretchFactor))
            {
                if (!SpeedCorrectionService.TryParseStretchFactor(request.Record.StretchFactor, out result, out _))
                {
                    errorMessage = AppText.F("remux.audio.invalidStretchValue", request.Record.StretchFactor);
                    result = 1.0;
                }
            }

            return result;
        }

        /// <summary>
        /// Legge la durata container via ffmpeg quando mkvmerge non la espone
        /// </summary>
        /// <param name="filePath">File da misurare</param>
        /// <returns>Durata in millisecondi o zero</returns>
        private int ResolveMediaDurationMs(string filePath)
        {
            ProcessResult processResult;
            if (string.IsNullOrEmpty(this._ffmpegPath) || string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                if (PipelinePreparationContext.Current != null)
                    throw new InvalidOperationException(AppText.F("remuxConfiguration.audioDurationUnavailable", filePath));
                return 0;
            }

            processResult = ProcessRunner.Run(this._ffmpegPath, new string[] { "-hide_banner", "-i", filePath });
            int duration = this.ParseFfmpegDurationMs(!string.IsNullOrEmpty(processResult.Stderr) ? processResult.Stderr : processResult.Stdout);
            // ffmpeg -i senza output termina normalmente con 1: la durata resta valida. Altri errori non sono un piano valido.
            if (PipelinePreparationContext.Current != null && (processResult.ExitCode < 0 || processResult.ExitCode > 1 || duration <= 0))
                throw new InvalidOperationException(AppText.F("remuxConfiguration.audioDurationProbeFailed", processResult.ExitCode, processResult.Stderr));
            return duration;
        }

        /// <summary>
        /// Estrae la durata dal formato ffmpeg "Duration: HH:MM:SS.xx"
        /// </summary>
        /// <param name="output">Output testuale ffmpeg</param>
        /// <returns>Durata in millisecondi o zero</returns>
        private int ParseFfmpegDurationMs(string output)
        {
            int marker;
            int end;
            string value;
            TimeSpan duration;
            if (output == null)
            {
                return 0;
            }

            marker = output.IndexOf("Duration:", StringComparison.OrdinalIgnoreCase);
            if (marker < 0)
            {
                return 0;
            }

            marker += "Duration:".Length;
            end = output.IndexOf(",", marker, StringComparison.Ordinal);
            if (end <= marker)
            {
                return 0;
            }

            value = output.Substring(marker, end - marker).Trim();
            if (TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out duration))
            {
                return (int)Math.Round(duration.TotalMilliseconds);
            }

            return 0;
        }

        /// <summary>
        /// Estrae dall'EditMap le operazioni eleggibili per source fill
        /// </summary>
        /// <param name="editMap">Mappa operazioni deep-analysis</param>
        /// <returns>Operazioni usate dal piano source-fill</returns>
        private List<EditOperation> GetSourceFillEditOperations(EditMap editMap)
        {
            List<EditOperation> result = new List<EditOperation>();
            if (editMap == null || editMap.Operations == null)
            {
                return result;
            }

            for (int i = 0; i < editMap.Operations.Count; i++)
            {
                EditOperation operation = editMap.Operations[i];
                if (string.Equals(operation.Type, EditOperation.INSERT_SILENCE, StringComparison.Ordinal) || string.Equals(operation.Type, EditOperation.CUT_SEGMENT, StringComparison.Ordinal))
                {
                    result.Add(operation);
                }
            }

            return result;
        }

        /// <summary>
        /// Calcola quanto l'EditMap cambia la durata della traccia renderizzata
        /// </summary>
        /// <param name="operations">Operazioni EditMap</param>
        /// <param name="stretchRatio">Rapporto stretch applicato alla timeline lang</param>
        /// <returns>Delta durata in millisecondi</returns>
        private int ComputeEditMapDurationDeltaMs(List<EditOperation> operations, double stretchRatio)
        {
            int result = 0;
            if (operations == null)
            {
                return result;
            }

            for (int i = 0; i < operations.Count; i++)
            {
                result += EditMapTimelineHelper.GetRenderedOperationDeltaMs(operations[i], stretchRatio);
            }

            return result;
        }

        /// <summary>
        /// Risolve la durata traccia in millisecondi con fallback alla durata video/container
        /// </summary>
        /// <param name="fileInfo">Info file MKV</param>
        /// <param name="track">Traccia da misurare</param>
        /// <returns>Durata in millisecondi, oppure zero</returns>
        private int ResolveTrackDurationMs(MkvFileInfo fileInfo, TrackInfo track)
        {
            int trackDurationMs = this.ResolveDeclaredTrackDurationMs(track);
            if (trackDurationMs > 0)
                return trackDurationMs;

            return this.ResolveVideoDurationMs(fileInfo);
        }

        /// <summary>
        /// Risolve soltanto la durata dichiarata della traccia, senza fallback ad altre timeline
        /// </summary>
        /// <param name="track">Traccia da misurare</param>
        /// <returns>Durata dichiarata in millisecondi, oppure zero</returns>
        private int ResolveDeclaredTrackDurationMs(TrackInfo track)
        {
            return track != null && track.TrackDurationNs > 0 ? (int)Math.Round(track.TrackDurationNs / 1000000.0) : 0;
        }

        /// <summary>
        /// Risolve la durata video o container in millisecondi
        /// </summary>
        /// <param name="fileInfo">Info file MKV</param>
        /// <returns>Durata in millisecondi, oppure zero</returns>
        private int ResolveVideoDurationMs(MkvFileInfo fileInfo)
        {
            if (fileInfo != null && fileInfo.Tracks != null)
            {
                for (int i = 0; i < fileInfo.Tracks.Count; i++)
                {
                    TrackInfo track = fileInfo.Tracks[i];
                    if (string.Equals(track.Type, "video", StringComparison.OrdinalIgnoreCase) && track.TrackDurationNs > 0)
                    {
                        return (int)Math.Round(track.TrackDurationNs / 1000000.0);
                    }
                }
            }

            return fileInfo != null && fileInfo.ContainerDurationNs > 0 ? (int)Math.Round(fileInfo.ContainerDurationNs / 1000000.0) : 0;
        }

        /// <summary>
        /// Risolve l'origine di una traccia rispetto alla timeline video dello stesso file
        /// </summary>
        /// <param name="fileInfo">Info del file contenente la traccia</param>
        /// <param name="track">Traccia da misurare</param>
        /// <returns>Scarto iniziale in millisecondi</returns>
        private int ResolveTrackTimelineOffsetMs(MkvFileInfo fileInfo, TrackInfo track)
        {
            long videoOriginNs = 0;
            if (track == null)
            {
                return 0;
            }

            if (fileInfo != null && fileInfo.Tracks != null)
            {
                for (int i = 0; i < fileInfo.Tracks.Count; i++)
                {
                    TrackInfo candidate = fileInfo.Tracks[i];
                    if (string.Equals(candidate.Type, "video", StringComparison.OrdinalIgnoreCase))
                    {
                        videoOriginNs = candidate.MinimumTimestampNs;
                        break;
                    }
                }
            }

            return (int)Math.Round((track.MinimumTimestampNs - videoOriginNs) / 1000000.0, MidpointRounding.AwayFromZero);
        }

        #endregion
    }
}
