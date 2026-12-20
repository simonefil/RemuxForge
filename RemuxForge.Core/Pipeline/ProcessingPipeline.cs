using RemuxForge.Core.Analysis.FrameSync;
using RemuxForge.Core.Audio;
using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Media;
using RemuxForge.Core.Media.Mkv;
using RemuxForge.Core.Models;
using RemuxForge.Core.Subtitles;
using RemuxForge.Core.Toolbox.Common;
using RemuxForge.Core.Tools;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace RemuxForge.Core.Pipeline
{
    /// <summary>
    /// Pipeline di elaborazione con fasi scan, analisi e merge
    /// </summary>
    public class ProcessingPipeline
    {
        #region Variabili di classe

        /// <summary>
        /// Opzioni correnti di configurazione
        /// </summary>
        private Options _opts;

        /// <summary>
        /// Servizio MKV tools per operazioni mkvmerge
        /// </summary>
        private MkvToolsService _mkvService;

        /// <summary>
        /// Servizio frame sync per sincronizzazione tramite confronto visivo
        /// </summary>
        private FrameSyncService _frameSyncService;

        /// <summary>
        /// Percorso risolto di ffmpeg
        /// </summary>
        private string _ffmpegPath;

        /// <summary>
        /// Resolver centralizzato per i binari esterni
        /// </summary>
        private ToolPathResolverService _toolPathResolver;

        /// <summary>
        /// Pattern codec risolti per filtro tracce lingua importate
        /// </summary>
        private string[] _codecPatterns;

        /// <summary>
        /// Pattern codec risolti per filtro tracce audio sorgente
        /// </summary>
        private string[] _sourceAudioCodecPatterns;

        /// <summary>
        /// Flag: filtrare tracce audio sorgente
        /// </summary>
        private bool _filterSourceAudio;

        /// <summary>
        /// Flag: filtrare tracce sottotitoli sorgente
        /// </summary>
        private bool _filterSourceSubs;

        /// <summary>
        /// Flag: fase merge attiva (aggiungere tracce da file lingua)
        /// </summary>
        private bool _needsMerge;

        /// <summary>
        /// Flag: fase filtro attiva (rimuovere tracce sorgente)
        /// </summary>
        private bool _needsFilter;

        /// <summary>
        /// Flag: fase remux attiva (merge o filtro o conversione audio)
        /// </summary>
        private bool _needsRemux;

        /// <summary>
        /// Flag: fase encoding video attiva
        /// </summary>
        private bool _needsEncode;

        /// <summary>
        /// Cache info file MKV per evitare letture ripetute
        /// </summary>
        private Dictionary<string, MkvFileInfo> _fileInfoCache;

        /// <summary>
        /// Lock della cache: la WebUI puo' ricostruire un comando di merge mentre un'analisi e' in corso su un altro thread
        /// </summary>
        private object _fileInfoCacheLock = new object();

        /// <summary>
        /// Mapper tracce/lingue pipeline
        /// </summary>
        private PipelineTrackMapper _trackMapper;

        /// <summary>
        /// Writer diagnostiche opzionali pipeline
        /// </summary>
        private PipelineDiagnosticsWriter _diagnosticsWriter;

        /// <summary>
        /// Gestore output, merge ed encoding
        /// </summary>
        private PipelineOutputManager _outputManager;

        /// <summary>
        /// Applicatore EditMap deep-analysis per tracce importate
        /// </summary>
        private PipelineDeepEditApplier _deepEditApplier;

        /// <summary>
        /// Builder preview comando merge
        /// </summary>
        private PipelineMergePreviewBuilder _mergePreviewBuilder;

        /// <summary>
        /// Builder richieste audio condiviso da preview e processing
        /// </summary>
        private PipelineAudioProcessingRequestBuilder _audioRequestBuilder;

        private bool _isolatedPreparation;
        private System.Threading.CancellationToken _preparationCancellation;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public ProcessingPipeline()
        {
            this._opts = null;
            this._mkvService = null;
            this._frameSyncService = null;
            this._ffmpegPath = "";
            this._codecPatterns = null;
            this._sourceAudioCodecPatterns = null;
            this._filterSourceAudio = false;
            this._filterSourceSubs = false;
            this._needsMerge = false;
            this._needsFilter = false;
            this._needsRemux = false;
            this._needsEncode = false;
            this._fileInfoCache = new Dictionary<string, MkvFileInfo>();
            this._trackMapper = new PipelineTrackMapper();
            this._diagnosticsWriter = new PipelineDiagnosticsWriter();
            this._outputManager = new PipelineOutputManager();
            this._deepEditApplier = new PipelineDeepEditApplier();
            this._mergePreviewBuilder = new PipelineMergePreviewBuilder(this._trackMapper, this._outputManager);
            this._audioRequestBuilder = new PipelineAudioProcessingRequestBuilder();
            this._toolPathResolver = new ToolPathResolverService(AppSettingsService.Instance.ConfigFolder);
        }

        #endregion

        #region Eventi

        /// <summary>
        /// Evento emesso per ogni messaggio di log durante elaborazione
        /// </summary>
        public event Action<LogSection, LogLevel, string> OnLogMessage;

        /// <summary>
        /// Evento emesso quando un record file viene aggiornato
        /// </summary>
        public event Action<FileProcessingRecord> OnFileUpdated;

        /// <summary>Media pronti per preparazioni parallele, prima dell'analisi temporale</summary>
        public event Action<FileProcessingRecord, List<TrackInfo>, System.Threading.CancellationToken> OnAnalysisMediaReady;

        #endregion

        #region Metodi pubblici

        /// <summary>Opt-in per una pipeline candidata: probe e log locali anche nelle dipendenze init/render.
        /// Disporre prima di collegare la pipeline al lavoro runtime.</summary>
        public IDisposable BeginIsolatedPreparation(Action<LogSection, LogLevel, string> log, System.Threading.CancellationToken cancellationToken = default)
        {
            return new PreparationScope(this, log, cancellationToken);
        }

        private sealed class PreparationScope : IDisposable
        {
            private readonly ProcessingPipeline _owner;
            private readonly bool _previousMode;
            private readonly System.Threading.CancellationToken _previousCancellation;
            private readonly PipelinePreparationContext _context;
            public PreparationScope(ProcessingPipeline owner, Action<LogSection, LogLevel, string> log, System.Threading.CancellationToken cancellation)
            {
                this._owner = owner;
                this._previousMode = owner._isolatedPreparation;
                this._previousCancellation = owner._preparationCancellation;
                owner._isolatedPreparation = true;
                owner._preparationCancellation = cancellation;
                this._context = new PipelinePreparationContext(log, cancellation);
            }
            public void Dispose()
            {
                this._context.Dispose();
                this._owner._isolatedPreparation = this._previousMode;
                this._owner._preparationCancellation = this._previousCancellation;
            }
        }

        /// <summary>Reset degli effetti scan soltanto dopo il commit, mai durante la preparazione candidata.</summary>
        public void ResetScanArtifactsAfterCommit()
        {
            if (this._isolatedPreparation) throw new InvalidOperationException(AppText.T("remuxConfiguration.preparationResetForbidden"));
            ConsoleHelper.ResetFileLog();
            this._diagnosticsWriter.ClearDeepAnalysisDiagnostics();
        }

        /// <summary>Confronta pairing e inventario concreto con lo snapshot prima del commit.
        /// I probe condividono la cache privata della pipeline candidata e propagano gli errori locali.</summary>
        public void ValidatePreparedSnapshot(RemuxPreviewSnapshot snapshot, IEnumerable<FileProcessingRecord> records)
        {
            List<FileProcessingRecord> matched = records.Where(record => !string.IsNullOrEmpty(record.LangFilePath)).ToList();
            HashSet<string> keys = new HashSet<string>(matched.Select(record => RemuxPairTrackSelection.CreatePairKey(record.SourceFilePath, record.LangFilePath)), StringComparer.Ordinal);
            if (snapshot == null || !snapshot.InventoryComplete || matched.Count != snapshot.MatchedPairs ||
                !keys.SetEquals(snapshot.Pairs.Where(pair => pair.IsMatched).Select(pair => pair.PairKey)))
                throw new InvalidOperationException(AppText.T("remuxConfiguration.matchingChanged"));
            foreach (FileProcessingRecord record in matched)
            {
                this._preparationCancellation.ThrowIfCancellationRequested();
                string pairKey = RemuxPairTrackSelection.CreatePairKey(record.SourceFilePath, record.LangFilePath);
                MkvFileInfo source = this.GetCachedFileInfo(record.SourceFilePath);
                MkvFileInfo lang = this.GetCachedFileInfo(record.LangFilePath);
                foreach (RemuxTrackSide side in new[] { RemuxTrackSide.Source, RemuxTrackSide.Lang })
                {
                    MkvFileInfo info = side == RemuxTrackSide.Source ? source : lang;
                    string[] actual = info.Tracks.Where(track => string.Equals(track.Type, "audio", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(track.Type, "subtitles", StringComparison.OrdinalIgnoreCase))
                        .Select(track => track.Id + ":" + RemuxConfigurationPreviewService.CreateGroupKey(side, track)).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                    string[] expected = snapshot.Groups.Where(group => group.Side == side).SelectMany(group =>
                        group.Members.Where(member => member.PairKey == pairKey).Select(member => member.Track.Id + ":" + group.Key))
                        .OrderBy(value => value, StringComparer.Ordinal).ToArray();
                    if (!actual.SequenceEqual(expected, StringComparer.Ordinal))
                        throw new InvalidOperationException(AppText.F("remuxConfiguration.inventoryChanged", record.SourceFileName));
                }
                PipelineTrackSelectionResolver.Resolve(record, this._opts, source.Tracks, lang.Tracks, this._mkvService, this._codecPatterns, this._sourceAudioCodecPatterns);
            }
        }

        /// <summary>
        /// Inizializza il pipeline con le opzioni fornite
        /// </summary>
        /// <param name="opts">Opzioni di configurazione</param>
        /// <returns>True se inizializzazione completata con successo</returns>
        public bool Initialize(Options opts)
        {
            PipelineInitializationResult result = this.InitializeDetailed(opts);
            foreach (PipelineInitializationLog entry in result.Log)
                this.Log(entry.Section, entry.Level, entry.Message);
            return result.Success;
        }

        /// <summary>Prepara su candidato detached e sostituisce lo stato attivo soltanto dopo tutti i controlli.</summary>
        public PipelineInitializationResult InitializeDetailed(Options opts)
        {
            PipelineInitializationResult result = new PipelineInitializationResult();
            if (opts == null)
            {
                result.AddError(new PipelineInitializationIssue("validation.invalidConfig", AppText.T("validation.invalidConfig"), "", "Configuration"));
                result.AddLog(LogSection.Config, LogLevel.Error, AppText.F("cli.error", AppText.T("validation.invalidConfig")));
                return result;
            }
            try
            {
                Options detached = CloneInitializationOptions(opts);
                ProcessingPipeline candidate = new ProcessingPipeline();
                candidate._preparationCancellation = this._preparationCancellation;
                candidate.OnLogMessage += result.AddLog;
                if (!candidate.InitializeCandidate(detached, result)) return result;
                // Anche il risultato è detached: il chiamante non ottiene un riferimento alle opzioni della pipeline.
                result.CurrentField = "";
                result.CurrentSection = "Configuration";
                Options appliedOptions = CloneInitializationOptions(candidate._opts);
                lock (this._fileInfoCacheLock)
                {
                    this._opts = candidate._opts;
                    this._mkvService = candidate._mkvService;
                    this._frameSyncService = candidate._frameSyncService;
                    this._ffmpegPath = candidate._ffmpegPath;
                    this._toolPathResolver = candidate._toolPathResolver;
                    this._codecPatterns = candidate._codecPatterns;
                    this._sourceAudioCodecPatterns = candidate._sourceAudioCodecPatterns;
                    this._filterSourceAudio = candidate._filterSourceAudio;
                    this._filterSourceSubs = candidate._filterSourceSubs;
                    this._needsMerge = candidate._needsMerge;
                    this._needsFilter = candidate._needsFilter;
                    this._needsRemux = candidate._needsRemux;
                    this._needsEncode = candidate._needsEncode;
                    this._fileInfoCache = candidate._fileInfoCache;
                }
                result.AppliedOptions = appliedOptions;
                result.Success = true;
            }
            catch (Exception ex)
            {
                result.AddError(new PipelineInitializationIssue("initialization.exception", ex.Message,
                    result.CurrentField, result.CurrentSection));
                result.AddLog(LogSection.Config, LogLevel.Error, ex.Message);
            }
            return result;
        }

        private static Options CloneInitializationOptions(Options options)
        {
            // Non valutare getter derivati (PairKey/HasLangTracks) prima della validazione dell'input.
            JsonSerializerOptions serializerOptions = new JsonSerializerOptions { IgnoreReadOnlyProperties = true };
            return JsonSerializer.Deserialize<Options>(JsonSerializer.SerializeToUtf8Bytes(options, serializerOptions), serializerOptions);
        }

        private bool InitializeCandidate(Options opts, PipelineInitializationResult result)
        {
            bool success;
            OptionsValidationResult validation;
            MkvToolsService tempService;
            this._opts = opts;

            // Normalizza percorsi
            if (!string.IsNullOrEmpty(this._opts.SourceFolder))
            {
                result.CurrentField = nameof(Options.SourceFolder);
                result.CurrentSection = "Files";
                this._opts.SourceFolder = this.NormalizePath(this._opts.SourceFolder);
            }
            if (!string.IsNullOrEmpty(this._opts.LanguageFolder))
            {
                result.CurrentField = nameof(Options.LanguageFolder);
                result.CurrentSection = "Files";
                this._opts.LanguageFolder = this.NormalizePath(this._opts.LanguageFolder);
            }
            if (!string.IsNullOrEmpty(this._opts.DestinationFolder))
            {
                result.CurrentField = nameof(Options.DestinationFolder);
                result.CurrentSection = "Output";
                this._opts.DestinationFolder = this.NormalizePath(this._opts.DestinationFolder);
            }

            // Determina modalità operative
            result.CurrentField = "";
            result.CurrentSection = "Configuration";
            this._needsMerge = this._opts.ExplicitTrackSelection != null || (this._opts.TargetLanguage?.Count > 0);
            this._needsFilter = (this._opts.KeepSourceAudioLangs?.Count > 0 || this._opts.KeepSourceAudioCodec?.Count > 0 || this._opts.KeepSourceSubtitleLangs?.Count > 0);
            this._needsRemux = (this._needsMerge || this._needsFilter || !string.IsNullOrEmpty(this._opts.AudioFormat) || !string.IsNullOrEmpty(this._opts.ExternalSubtitleFolder));
            this._needsEncode = !string.IsNullOrEmpty(this._opts.EncodingProfileName);

            // Modalità singola sorgente per merge
            if (this._needsMerge && string.IsNullOrEmpty(this._opts.LanguageFolder) && Directory.Exists(this._opts.SourceFolder))
            {
                this._opts.LanguageFolder = this._opts.SourceFolder;
            }

            // Nel wizard il requisito timeline viene verificato dopo il probe autorevole,
            // non dedotto dalle intenzioni dei filtri né da un booleano fornito dal Web.
            validation = OptionsValidator.Validate(this._opts, true, true,
                this._opts.SkipPairsWithoutSelectedLangTracks ? false : null);
            foreach (PipelineInitializationIssue issue in validation.ErrorDetails) result.AddError(issue);
            foreach (PipelineInitializationIssue issue in validation.WarningDetails) result.AddWarning(issue);
            if (!validation.IsValid)
            {
                for (int i = 0; i < validation.Errors.Count; i++)
                {
                    this.Log(LogSection.Config, LogLevel.Error, AppText.F("cli.error", validation.Errors[i]));
                }
                for (int i = 0; i < validation.Warnings.Count; i++)
                {
                    this.Log(LogSection.Config, LogLevel.Info, validation.Warnings[i]);
                }
                return false;
            }

            success = true;
            if (success && !this._opts.Overwrite && string.IsNullOrEmpty(this._opts.DestinationFolder) && this._needsEncode && !this._needsRemux)
            {
                this._opts.Overwrite = true;
                this.Log(LogSection.Config, LogLevel.Info, AppText.T("remux.pipeline.encodeOnlyOverwrite"));
            }

            if (success)
            {
                // Risolvi pattern codec
                result.CurrentField = nameof(Options.AudioCodec);
                result.CurrentSection = "Tracks";
                this._codecPatterns = this.ResolveCodecPatterns(this._opts.AudioCodec);
                result.CurrentField = nameof(Options.KeepSourceAudioCodec);
                this._sourceAudioCodecPatterns = this.ResolveCodecPatterns(this._opts.KeepSourceAudioCodec);

                // Flag filtraggio tracce sorgente
                this._filterSourceAudio = this._opts.ExplicitTrackSelection != null || (this._opts.KeepSourceAudioLangs.Count > 0 || this._opts.KeepSourceAudioCodec.Count > 0);
                this._filterSourceSubs = this._opts.ExplicitTrackSelection != null || (this._opts.KeepSourceSubtitleLangs.Count > 0);

                // Risolvi mkvmerge se manca, è relativo o il path salvato non è un CLI valido
                result.CurrentField = nameof(Options.MkvMergePath);
                result.CurrentSection = "Tools";
                if (string.IsNullOrEmpty(this._opts.MkvMergePath) || this._opts.MkvMergePath == "mkvmerge" || !this._toolPathResolver.IsMkvMergeExecutablePath(this._opts.MkvMergePath))
                {
                    string resolvedMkvPath = this._toolPathResolver.ResolveMkvMergePath(true);
                    if (!string.IsNullOrEmpty(resolvedMkvPath))
                    {
                        this._opts.MkvMergePath = resolvedMkvPath;
                    }
                }

                // Verifica mkvmerge
                tempService = new MkvToolsService(this._opts.MkvMergePath);
                if (!tempService.VerifyMkvMerge())
                {
                    this.Log(LogSection.Config, LogLevel.Error, AppText.T("remuxConfiguration.mkvmergeUnavailable"));
                    result.AddError(new PipelineInitializationIssue("tools.mkvmergeUnavailable", AppText.T("remuxConfiguration.mkvmergeUnavailable"), nameof(Options.MkvMergePath), "Tools"));
                    success = false;
                }
                else
                {
                    this._mkvService = tempService;
                    this.Log(LogSection.Config, LogLevel.Success, AppText.F("remux.pipeline.mkvmergeFound", this._opts.MkvMergePath));

                    if (this._opts.ExplicitTrackSelection != null && this._opts.AudioSourceFillThresholdMs > 0)
                    {
                        result.CurrentField = nameof(Options.AudioSourceFillLanguage);
                        result.CurrentSection = "Processing";
                        OptionsValidationResult fillValidation = new OptionsValidationResult();
                        using (this.BeginIsolatedPreparation(this.Log, this._preparationCancellation))
                            OptionsValidator.ValidateExplicitSourceFillSelection(this._opts, fillValidation, pair =>
                            {
                                this._preparationCancellation.ThrowIfCancellationRequested();
                                return this.GetCachedFileInfo(pair.SourceFilePath)?.Tracks;
                            });
                        foreach (PipelineInitializationIssue issue in fillValidation.ErrorDetails) result.AddError(issue);
                        foreach (string error in fillValidation.Errors)
                            this.Log(LogSection.Config, LogLevel.Error, AppText.F("cli.error", error));
                        if (!fillValidation.IsValid) return false;
                    }

                    if (this._opts.SkipPairsWithoutSelectedLangTracks && this._needsMerge &&
                        (this._opts.DeepAnalysis || this._opts.SpeedCorrectionMode != Options.SPEED_CORRECTION_OFF))
                    {
                        result.CurrentField = nameof(Options.ExplicitTrackSelection);
                        result.CurrentSection = "Tracks";
                        bool hasSelectedLangAudio = this.HasSelectedLanguageAudio();
                        OptionsValidationResult timelineValidation = new OptionsValidationResult();
                        OptionsValidator.ValidateTimelineAudioProcessing(this._opts, this._needsMerge, timelineValidation, hasSelectedLangAudio);
                        foreach (PipelineInitializationIssue issue in timelineValidation.ErrorDetails) result.AddError(issue);
                        foreach (string error in timelineValidation.Errors)
                            this.Log(LogSection.Config, LogLevel.Error, AppText.F("cli.error", error));
                        if (!timelineValidation.IsValid) return false;
                    }

                    bool manualSpeedCorrection = string.Equals(this._opts.SpeedCorrectionMode, Options.SPEED_CORRECTION_MANUAL, StringComparison.OrdinalIgnoreCase);
                    bool requiresFfmpeg = this._opts.FrameSync || this._opts.DeepAnalysis || manualSpeedCorrection ||
                        (!this._opts.DryRun && !string.IsNullOrEmpty(this._opts.AudioFormat)) ||
                        !string.IsNullOrEmpty(this._opts.EncodingProfileName) ||
                        (!this._opts.DryRun && this._opts.AudioSourceFillThresholdMs > 0);
                    // Risolvi ffmpeg soltanto per le funzionalità che lo utilizzano
                    result.CurrentField = "FfmpegPath";
                    this._ffmpegPath = requiresFfmpeg ? this._toolPathResolver.ResolveFfmpegPath(true, true, !this._opts.DryRun && this._opts.AudioDownsample24To16) : "";
                    if (!string.IsNullOrEmpty(this._ffmpegPath))
                    {
                        this.Log(LogSection.Config, LogLevel.Success, AppText.F("remux.pipeline.ffmpegFound", this._ffmpegPath));
                        string ffmpegVersion = FfmpegProvider.ReadVersionLine(this._ffmpegPath);
                        if (!string.IsNullOrEmpty(ffmpegVersion))
                        {
                            this.Log(LogSection.Config, LogLevel.Debug, "  " + ffmpegVersion);
                        }
                    }
                    else if (requiresFfmpeg)
                    {
                        // ffmpeg richiesto per analisi sync, conversione audio, audio source fill o encoding video
                        string reason = this._opts.FrameSync ? "FrameSync" : (this._opts.DeepAnalysis ? "Deep Analysis" : (manualSpeedCorrection ? AppText.T("remuxConfiguration.reason.manualSpeed") : (this._opts.AudioSourceFillThresholdMs > 0 ? AppText.T("remuxConfiguration.reason.audioFill") : (!string.IsNullOrEmpty(this._opts.EncodingProfileName) ? AppText.T("remuxConfiguration.reason.videoEncoding") : AppText.T("remuxConfiguration.reason.audioProcessing")))));
                        this.Log(LogSection.Config, LogLevel.Error, AppText.F("remuxConfiguration.ffmpegUnavailable", reason));
                        result.AddError(new PipelineInitializationIssue("tools.ffmpegUnavailable", AppText.F("remuxConfiguration.ffmpegUnavailable", reason), "FfmpegPath", "Tools"));
                        success = false;
                    }

                    // FrameSync e Deep leggono la scansione del video con MediaInfo (D06): senza MediaInfo non parte nulla
                    if (success && (this._opts.FrameSync || this._opts.DeepAnalysis))
                    {
                        result.CurrentField = "MediaInfoPath";
                        string mediaInfoPath = this._toolPathResolver.ResolveMediaInfoPath(true);
                        if (!string.IsNullOrEmpty(mediaInfoPath))
                        {
                            this.Log(LogSection.Config, LogLevel.Success, AppText.F("remux.pipeline.mediaInfoFound", mediaInfoPath));
                        }
                        else
                        {
                            string reason = this._opts.FrameSync ? "FrameSync" : "Deep Analysis";
                            this.Log(LogSection.Config, LogLevel.Error, AppText.F("remuxConfiguration.mediaInfoUnavailable", reason));
                            result.AddError(new PipelineInitializationIssue("tools.mediaInfoUnavailable", AppText.F("remuxConfiguration.mediaInfoUnavailable", reason), "MediaInfoPath", "Tools"));
                            success = false;
                        }
                    }

                    if (success && !this._opts.DryRun && this._opts.AudioDownsample24To16 && !string.IsNullOrEmpty(this._ffmpegPath) && !FfmpegProvider.SupportsLibSoxr(this._ffmpegPath))
                    {
                        this.Log(LogSection.Config, LogLevel.Error, AppText.T("remuxConfiguration.libsoxrUnavailable"));
                        result.AddError(new PipelineInitializationIssue("tools.libsoxrUnavailable", AppText.T("remuxConfiguration.libsoxrUnavailable"), nameof(Options.AudioDownsample24To16), "Processing"));
                        success = false;
                    }

                    // Crea servizio frame-sync, usato anche per cercare il delay costante prima della Deep Analysis
                    if (success && (this._opts.FrameSync || this._opts.DeepAnalysis && this._opts.ConstantDelayFirst) && !string.IsNullOrEmpty(this._ffmpegPath))
                    {
                        result.CurrentField = this._opts.FrameSync ? nameof(Options.FrameSync) : nameof(Options.ConstantDelayFirst);
                        result.CurrentSection = "Synchronization";
                        this._frameSyncService = new FrameSyncService(this._ffmpegPath, this._toolPathResolver);
                        this._frameSyncService.SetAnalysisCrop(this._opts.AnalysisCropSourcePx, this._opts.AnalysisCropLanguagePx);
                    }

                    // Log impostazioni conversione se attiva
                    result.CurrentField = nameof(Options.AudioFormat);
                    result.CurrentSection = "Processing";
                    if (success && !string.IsNullOrEmpty(this._opts.AudioFormat))
                    {
                        this.Log(LogSection.Config, LogLevel.Phase, AppText.F("remux.pipeline.audioProcessingActive", Utils.FormatAudioFormat(this._opts.AudioFormat), this._opts.AudioProcessingScope));
                        if (string.Equals(this._opts.AudioFormat, "flac", StringComparison.OrdinalIgnoreCase))
                        {
                            this.Log(LogSection.Config, LogLevel.Debug, AppText.F("remux.pipeline.flacCompressionLevel", AppSettingsService.Instance.Settings.Flac.CompressionLevel));
                        }
                        else if (string.Equals(this._opts.AudioFormat, "aac", StringComparison.OrdinalIgnoreCase))
                        {
                            this.Log(LogSection.Config, LogLevel.Debug, "  AAC bitrate: mono=" + AppSettingsService.Instance.Settings.Aac.Bitrate.Mono + "k, stereo=" + AppSettingsService.Instance.Settings.Aac.Bitrate.Stereo + "k, 5.1=" + AppSettingsService.Instance.Settings.Aac.Bitrate.Surround51 + "k, 7.1=" + AppSettingsService.Instance.Settings.Aac.Bitrate.Surround71 + "k");
                        }
                        else if (string.Equals(this._opts.AudioFormat, "opus", StringComparison.OrdinalIgnoreCase))
                        {
                            this.Log(LogSection.Config, LogLevel.Debug, "  Opus bitrate: mono=" + AppSettingsService.Instance.Settings.Opus.Bitrate.Mono + "k, stereo=" + AppSettingsService.Instance.Settings.Opus.Bitrate.Stereo + "k, 5.1=" + AppSettingsService.Instance.Settings.Opus.Bitrate.Surround51 + "k, 7.1=" + AppSettingsService.Instance.Settings.Opus.Bitrate.Surround71 + "k");
                        }
                        else if (string.Equals(this._opts.AudioFormat, "ac3", StringComparison.OrdinalIgnoreCase))
                        {
                            this.Log(LogSection.Config, LogLevel.Debug, "  AC-3 bitrate: mono=" + AppSettingsService.Instance.Settings.Ac3.Bitrate.Mono + "k, stereo=" + AppSettingsService.Instance.Settings.Ac3.Bitrate.Stereo + "k, 5.1=" + AppSettingsService.Instance.Settings.Ac3.Bitrate.Surround51 + "k");
                        }
                    }

                    if (success && this._opts.AudioSourceFillThresholdMs > 0)
                    {
                        this.Log(LogSection.Config, LogLevel.Phase, AppText.F("remux.pipeline.audioSourceFillActive", this._opts.AudioSourceFillThresholdMs, this._opts.AudioSourceFillLanguage));
                    }

                    // Log profilo encoding video se attivo
                    if (success && !string.IsNullOrEmpty(this._opts.EncodingProfileName))
                    {
                        result.CurrentField = nameof(Options.EncodingProfileName);
                        EncodingProfile encProfile = AppSettingsService.Instance.GetProfile(this._opts.EncodingProfileName);
                        if (encProfile != null)
                        {
                            this.Log(LogSection.Config, LogLevel.Phase, AppText.F("remux.pipeline.videoEncodingActive", encProfile.Name, encProfile.Codec));
                        }
                        else
                        {
                            this.Log(LogSection.Config, LogLevel.Info, AppText.F("remuxConfiguration.profileNotFound", this._opts.EncodingProfileName));
                            result.AddWarning(new PipelineInitializationIssue("encoding.profileNotFound", AppText.F("remuxConfiguration.profileNotFound", this._opts.EncodingProfileName), nameof(Options.EncodingProfileName), "Processing"));
                        }
                    }

                    // Solo dopo i controlli strumenti crea la destinazione; eventuali eccezioni non toccano il lavoro attivo.
                    if (success && !this._opts.Overwrite && !Directory.Exists(this._opts.DestinationFolder))
                    {
                        result.CurrentField = nameof(Options.DestinationFolder);
                        result.CurrentSection = "Output";
                        this.Log(LogSection.Config, LogLevel.Info, AppText.F("remux.pipeline.creatingDestination", this._opts.DestinationFolder));
                        Directory.CreateDirectory(this._opts.DestinationFolder);
                    }
                }
            }

            return success;
        }

        /// <summary>Risoluzione autorevole per l'opt-in wizard, senza scan distruttiva o analisi.
        /// Gli inventari rimangono nella cache candidata, riusabile durante il commit.</summary>
        private bool HasSelectedLanguageAudio()
        {
            bool hasAudio = false;
            using (this.BeginIsolatedPreparation(this.Log, this._preparationCancellation))
            {
                PipelineFileScanner scanner = new PipelineFileScanner(this.Log);
                foreach (FileProcessingRecord record in scanner.Scan(this._opts, this._needsMerge, this._preparationCancellation))
                {
                    if (string.IsNullOrEmpty(record.LangFilePath)) continue;
                    this._preparationCancellation.ThrowIfCancellationRequested();
                    if (this._opts.ExplicitTrackSelection != null)
                        record.ExplicitTrackSelection = this._opts.ExplicitTrackSelection.Pairs.FirstOrDefault(pair =>
                            pair.PairKey == RemuxPairTrackSelection.CreatePairKey(record.SourceFilePath, record.LangFilePath));
                    MkvFileInfo info = this.GetCachedFileInfo(record.LangFilePath);
                    if (info?.Tracks == null)
                        throw new InvalidOperationException(AppText.F("remuxConfiguration.langTracksReadFailed", record.LangFilePath));
                    PipelineTrackSelectionResolver.ResolveLanguage(record, this._opts, info.Tracks, this._mkvService, this._codecPatterns,
                        out List<TrackInfo> audio, out _);
                    hasAudio |= audio.Count > 0;
                }
            }
            return hasAudio;
        }

        /// <summary>
        /// Scansiona le cartelle e crea la lista di record
        /// </summary>
        /// <param name="pairWithLang">True per abbinare ogni Source al suo Lang anche senza merge, come la configurazione
        /// applicata dalla UI: il remux del solo Source si abbina a sé stesso</param>
        /// <returns>Lista di record per i file trovati</returns>
        public List<FileProcessingRecord> ScanFiles(bool pairWithLang)
        {
            this.ResetScanArtifactsAfterCommit();
            PipelineFileScanner scanner = new PipelineFileScanner(this.Log);
            List<FileProcessingRecord> records = scanner.Scan(this._opts, this._needsMerge || pairWithLang);
            this.ApplyTrackSelections(records);
            return records;
        }

        /// <summary>Riapplica input avanzati dopo Apply senza riscan distruttiva; non invalida analisi di coppie invariate.</summary>
        public void ApplyTrackSelections(IEnumerable<FileProcessingRecord> records)
        {
            Dictionary<string, RemuxPairTrackSelection> selections = new Dictionary<string, RemuxPairTrackSelection>(StringComparer.Ordinal);
            // I sottotitoli esterni sono un ingresso della coppia: si riabbinano a ogni applicazione, prima dell'idoneità.
            // Senza merge non c'è Lang e la base temporale è quella del Source
            ExternalSubtitleMatch externals = new PipelineFileScanner(this.Log).MatchExternalSubtitles(this._opts, records.Select(record => record.SourceFilePath),
                this._needsMerge ? this._opts.ExternalSubtitleTimeBase : Options.EXTERNAL_SUBTITLE_BASE_SOURCE);
            foreach (FileProcessingRecord record in records)
                record.ExternalSubtitles = externals.For(record.SourceFilePath);
            if (this._opts.ExplicitTrackSelection != null)
                foreach (RemuxPairTrackSelection selection in this._opts.ExplicitTrackSelection.Pairs) selections.Add(selection.PairKey, selection);
            foreach (FileProcessingRecord record in records)
            {
                if (string.IsNullOrEmpty(record.LangFilePath)) continue;
                RemuxPairTrackSelection selection = null;
                if (this._opts.ExplicitTrackSelection != null && !selections.TryGetValue(RemuxPairTrackSelection.CreatePairKey(record.SourceFilePath, record.LangFilePath), out selection))
                    throw new InvalidOperationException(AppText.F("remuxConfiguration.selectionMissingPairFile", record.SourceFilePath));
                if (selection != null || !this._opts.SkipPairsWithoutSelectedLangTracks)
                    record.ApplyTrackSelection(selection);
                else
                {
                    record.ExplicitTrackSelection = null;
                    this.RefreshTrackSelectionEligibility(record);
                }
            }
        }

        /// <summary>Rivaluta la selezione a regole usando il resolver comune e la cache del lavoro.
        /// Chiamare dopo Apply; false indica skip (anche manuale), non mancato matching.</summary>
        public bool RefreshTrackSelectionEligibility(FileProcessingRecord record)
        {
            if (record.Status == FileStatus.Skipped && !record.SkippedByTrackSelection) return false;
            if (this._opts.SkipPairsWithoutSelectedLangTracks && this._needsMerge &&
                record.ExplicitTrackSelection == null && !string.IsNullOrEmpty(record.LangFilePath))
            {
                MkvFileInfo info = this.GetCachedFileInfo(record.LangFilePath);
                if (info == null) throw new InvalidOperationException(AppText.F("remuxConfiguration.langTracksReadFailed", record.LangFilePath));
                PipelineTrackSelectionResolver.ResolveLanguage(record, this._opts, info.Tracks, this._mkvService, this._codecPatterns,
                    out List<TrackInfo> audio, out List<TrackInfo> subs);
                record.ApplySelectionSkip(audio.Count == 0 && subs.Count == 0);
            }
            return record.Status != FileStatus.Skipped;
        }

        /// <summary>
        /// Tiene i Matroska normalizzati di un record finché il chiamante non rilascia il risultato: analisi ed elaborazione
        /// eseguite di seguito leggono lo stesso temporaneo invece di normalizzare due volte. Non normalizza: lo fa la prima lettura
        /// </summary>
        /// <param name="record">Record da analizzare ed elaborare</param>
        /// <returns>Riferimento da rilasciare con Dispose dopo l'elaborazione</returns>
        public IDisposable RetainMedia(FileProcessingRecord record)
        {
            return NormalizedMediaStore.Instance.AcquirePair(record.SourceFilePath, this._needsMerge ? record.LangFilePath : "", false, this._opts.MkvMergePath);
        }

        /// <summary>
        /// Analizza un singolo file: rilevamento velocità e frame-sync
        /// </summary>
        /// <param name="record">Record del file da analizzare</param>
        /// <param name="cancellationToken">Token di annullamento cooperativo</param>
        public void AnalyzeFile(FileProcessingRecord record, System.Threading.CancellationToken cancellationToken = default)
        {
            if (this._isolatedPreparation) throw new InvalidOperationException(AppText.T("remuxConfiguration.preparationAnalysisForbidden"));
            cancellationToken.ThrowIfCancellationRequested();
            if (!this.RefreshTrackSelectionEligibility(record))
            {
                this.OnFileUpdated?.Invoke(record);
                return;
            }
            if (record.SkippedByTrackSelection) return;
            PipelineAnalysisCoordinator coordinator = new PipelineAnalysisCoordinator(this._opts, this._needsMerge, this._ffmpegPath, this._frameSyncService, this._trackMapper, this._diagnosticsWriter, this.GetCachedFileInfo, this.SetupLogRedirect, this.ClearLogRedirect, this.OnFileUpdated, this.BuildMergeCommand, this._toolPathResolver);
            if (this.OnAnalysisMediaReady != null)
            {
                coordinator.MediaReady = (current, language, cancellation) =>
                {
                    this._trackMapper.CollectLanguageTracks(current, language.Tracks, this._mkvService, this._opts, this._codecPatterns, out List<TrackInfo> audioTracks, out _);
                    this.OnAnalysisMediaReady?.Invoke(current, audioTracks, cancellation);
                };
            }
            try
            {
                coordinator.AnalyzeFile(record, cancellationToken);
                this._ffmpegPath = coordinator.FfmpegPath;
            }
            catch (System.OperationCanceledException)
            {
                if (record != null)
                {
                    record.RestoreAfterCancelledAnalysis();
                    this.OnFileUpdated?.Invoke(record);
                }

                throw;
            }
            finally
            {
                this.ClearLogRedirect();
            }
        }

        /// <summary>
        /// Costruisce il comando mkvmerge e lo salva nel record
        /// </summary>
        /// <param name="record">Record del file</param>
        public void BuildMergeCommand(FileProcessingRecord record)
        {
            if (!this.RefreshTrackSelectionEligibility(record))
            {
                record.MergeCommand = "";
                return;
            }
            this._mergePreviewBuilder.Build(record, this._opts, this._mkvService, this.GetCachedFileInfo, this._needsMerge, this._needsRemux, this._codecPatterns, this._sourceAudioCodecPatterns, this._ffmpegPath);
        }

        /// <summary>
        /// Esegue il processing di un singolo file (remux e/o encoding)
        /// </summary>
        /// <param name="record">Record del file da elaborare</param>
        /// <param name="cancellationToken">Annullamento dell'operazione: un'elaborazione interrotta torna rielaborabile</param>
        public void ProcessFile(FileProcessingRecord record, System.Threading.CancellationToken cancellationToken = default)
        {
            if (this._isolatedPreparation) throw new InvalidOperationException(AppText.T("remuxConfiguration.preparationOutputForbidden"));
            if (!this.RefreshTrackSelectionEligibility(record))
            {
                this.OnFileUpdated?.Invoke(record);
                return;
            }
            bool done = false;
            bool started = false;
            string finalOutput = "";
            StagedOutputFile output = null;
            List<TrackInfo> sourceTracks = null;
            PipelineRecordMedia media = null;
            System.Diagnostics.Stopwatch processStopwatch = System.Diagnostics.Stopwatch.StartNew();
            // Si elabora un record analizzato o con il mux fallito: l'analisi resta quella
            if (record.Status != FileStatus.Analyzed && record.Status != FileStatus.MuxError)
            {
                done = true;
            }

            try
            {
                // Setup
                if (!done)
                {
                    started = true;
                    this.SetupLogRedirect(record);

                    // Aggiorna stato
                    record.Status = FileStatus.Processing;
                    record.ErrorMessage = "";
                    if (this.OnFileUpdated != null)
                    {
                        this.OnFileUpdated(record);
                    }

                    // Ricalcola delay effettivi
                    this.RecalculateDelays(record);

                    // Il .mkv che verrebbe scritto è il file Lang: sostituirlo cancellerebbe l'ingresso del merge
                    string plannedOutput = this._outputManager.ComputeFinalOutputPath(record.SourceFilePath, this._opts);
                    string normalizeError = "";
                    if (this._needsMerge && !PathIdentity.IsSame(record.LangFilePath, record.SourceFilePath) && PathIdentity.IsSame(plannedOutput, record.LangFilePath))
                    {
                        normalizeError = AppText.F("remux.pipeline.outputIsLangFile", Path.GetFileName(record.LangFilePath));
                    }
                    else
                    {
                        media = PipelineRecordMedia.Open(record, this._opts, this._needsMerge, out normalizeError);
                    }
                    if (normalizeError.Length > 0)
                    {
                        record.Fail(LogSection.Merge, normalizeError);
                        done = true;
                    }
                    else
                    {
                        // Ottieni info file sorgente
                        sourceTracks = this.GetCachedFileInfo(media.SourcePath)?.Tracks;
                    }
                }

                // Fase remux (merge e/o filtro tracce)
                if (!done && this._needsRemux)
                {
                    finalOutput = this.ExecuteRemuxPhase(record, media, out output);
                    if (record.Status == FileStatus.Error || record.Status == FileStatus.Skipped)
                    {
                        done = true;
                    }
                }

                // Fase encode-only (senza remux)
                if (!done && !this._needsRemux && this._needsEncode)
                {
                    finalOutput = this.ExecuteEncodeOnlyPhase(record, media, sourceTracks, out output);
                }

                // Fase encoding video, sul temporaneo quando c'è: il risultato prende il nome finale solo dopo
                // Entra se: remux completato (Done) oppure encode-only (Processing), mai in dry-run
                if (!done && !this._opts.DryRun && (record.Status == FileStatus.Done || record.Status == FileStatus.Processing) && this._needsEncode && !string.IsNullOrEmpty(this._ffmpegPath))
                {
                    this._outputManager.RunEncodingAndRecord(record, output != null ? output.TempPath : finalOutput, this._opts, this._ffmpegPath, this.OnFileUpdated);
                }

                if (!done && output != null && record.Status == FileStatus.Done)
                {
                    this._outputManager.PublishOutput(record, output, finalOutput, this._opts);
                }
            }
            catch (Exception ex) when (started && !cancellationToken.IsCancellationRequested)
            {
                // Destinazione non scrivibile, sostituzione non riuscita, comando non costruibile: è un errore della coppia
                record.Fail(LogSection.Merge, ex.Message);
            }
            finally
            {
                // Senza commit il temporaneo dell'uscita sparisce: il risultato precedente resta intero
                if (output != null)
                {
                    foreach (string leftover in output.Discard())
                        ConsoleHelper.Write(LogSection.Merge, LogLevel.Warning, "  " + leftover);
                }

                // I temporanei normalizzati non servono oltre l'elaborazione: via dalla cache delle info e, con l'ultimo lease, dal disco
                if (media != null)
                {
                    lock (this._fileInfoCacheLock)
                    {
                        foreach (string temporary in media.TemporaryPaths)
                            this._fileInfoCache.Remove(temporary);
                    }
                    media.Dispose();
                }

                // Notifica e cleanup garantito anche in caso di errore
                if (started)
                {
                    // Il fallimento di un processo ucciso dallo stop non è un errore della coppia; ogni altro fallimento
                    // dopo l'ingresso in elaborazione è un errore di mux, con l'analisi conservata
                    if (cancellationToken.IsCancellationRequested)
                        record.RestoreAfterCancelledProcessing();
                    else
                        record.FailProcessing();
                    if (this.OnFileUpdated != null)
                    {
                        this.OnFileUpdated(record);
                    }
                    ConsoleHelper.Write(LogSection.General, LogLevel.Info, AppText.F("remux.pipeline.processingTime", Utils.FormatDuration(processStopwatch.ElapsedMilliseconds)));
                    this.ClearLogRedirect();
                }
            }
        }

        /// <summary>
        /// Wrapper retrocompatibile per ProcessFile
        /// </summary>
        /// <param name="record">Record del file da elaborare</param>
        /// <param name="cancellationToken">Annullamento dell'operazione</param>
        public void MergeFile(FileProcessingRecord record, System.Threading.CancellationToken cancellationToken = default)
        {
            this.ProcessFile(record, cancellationToken);
        }

        /// <summary>
        /// Ricalcola i delay effettivi per un record
        /// </summary>
        /// <param name="record">Record da aggiornare</param>
        public void RecalculateDelays(FileProcessingRecord record)
        {
            record.AudioDelayApplied = record.SyncOffsetMs + this._opts.AudioDelay + record.ManualAudioDelayMs;
            record.SubDelayApplied = record.SyncOffsetMs + this._opts.SubtitleDelay + record.ManualSubDelayMs;
        }

        /// <summary>
        /// Prepara i pezzi del mux di un record analizzato, con i delay applicati del record (RecalculateDelays): risolve le
        /// tracce, converte l'audio, applica EditMap e canvas ai sottotitoli Lang, ricalcola i capitoli Lang e prepara i
        /// sottotitoli esterni nella cartella dei pezzi. I file scritti restano nei pezzi anche quando la preparazione si ferma
        /// a metà: cancellarli spetta al chiamante
        /// </summary>
        /// <param name="record">Record da preparare</param>
        /// <param name="media">Matroska da leggere</param>
        /// <param name="pieces">Pezzi da riempire, con la cartella in cui scriverli</param>
        /// <returns>True se i pezzi sono pronti per l'assemblaggio; false con il record in errore o saltato</returns>
        public bool PrepareRemuxPieces(FileProcessingRecord record, PipelineRecordMedia media, RemuxPreparedPieces pieces)
        {
            MkvFileInfo sourceInfo = this.GetCachedFileInfo(media.SourcePath);
            List<TrackInfo> sourceTracks = (sourceInfo != null) ? sourceInfo.Tracks : null;
            MkvFileInfo langInfo = null;
            List<TrackInfo> langTracks;
            bool done = false;
            pieces.AudioDelayMs = record.AudioDelayApplied;
            pieces.SubDelayMs = record.SubDelayApplied;

            // Raccogli tracce dal file lingua (solo se merge attivo)
            if (this._needsMerge)
            {
                langInfo = this.GetCachedFileInfo(media.LangPath);
                langTracks = langInfo?.Tracks;
                ResolvedRemuxTracks resolved = PipelineTrackSelectionResolver.Resolve(record, this._opts, sourceTracks, langTracks, this._mkvService, this._codecPatterns, this._sourceAudioCodecPatterns);
                pieces.SourceAudioIds = resolved.SourceAudioIds;
                pieces.SourceSubIds = resolved.SourceSubIds;
                pieces.LangAudioTracks = resolved.LangAudioTracks;
                pieces.LangSubTracks = resolved.LangSubTracks;

                if (langTracks == null)
                {
                    // Errore lettura tracce lingua
                    record.FailWith(LogSection.Merge, "remux.pipeline.langTracksReadFailed");
                    done = true;
                }
                else if (pieces.LangAudioTracks.Count == 0 && pieces.LangSubTracks.Count == 0 && record.ExternalSubtitles.Count == 0 &&
                    !(this._opts.CopyLangChapters && record.ExplicitTrackSelection is { HasLangChapters: true }))
                {
                    // Nessuna traccia corrispondente
                    ConsoleHelper.Write(LogSection.Merge, LogLevel.Info, AppText.T("remux.pipeline.noMatchingTracksFound"));
                    if (record.ExplicitTrackSelection != null || this._opts.SkipPairsWithoutSelectedLangTracks) record.ApplySelectionSkip(true);
                    else
                    {
                        record.SkipCode = FileProcessingRecord.SKIP_NO_MATCHING_TRACKS;
                        record.SetError("remux.pipeline.noMatchingTracks");
                        record.Status = FileStatus.Error;
                    }
                    done = true;
                }
            }
            else
            {
                ResolvedRemuxTracks resolved = PipelineTrackSelectionResolver.Resolve(record, this._opts, sourceTracks, null, this._mkvService, this._codecPatterns, this._sourceAudioCodecPatterns);
                pieces.SourceAudioIds = resolved.SourceAudioIds;
                pieces.SourceSubIds = resolved.SourceSubIds;
            }

            // Conversione audio, anche per materializzare EditMap e stretch della deep analysis
            if (!done && (this._opts.AudioProcessingScope != "disabled" ||
                this._opts.AudioSourceFillThresholdMs > 0 ||
                (record.DeepAnalysisApplied && record.DeepAnalysisMap != null && (record.DeepAnalysisMap.Operations.Count > 0 || record.DeepAnalysisMap.LanguageAudioOffsetMs != 0) && pieces.LangAudioTracks.Count > 0)))
            {
                AudioProcessingRequest audioRequest = this._audioRequestBuilder.Build(record, media, this._opts, AudioConversion.FromOptions(this._opts), sourceInfo, langInfo, sourceTracks, pieces.SourceAudioIds, pieces.LangAudioTracks, this._needsMerge, this._filterSourceAudio, pieces.AudioDelayMs);
                if (!audioRequest.HasFormatForEveryTrack())
                {
                    record.FailWith(LogSection.Conv, "remux.pipeline.audioFormatMissing");
                    done = true;
                }
                else if (this._opts.DryRun)
                {
                    AudioProcessingPlan audioPlan = this.BuildAudioProcessingPlan(audioRequest, true);
                    AudioProcessingDryRunHelper.AddPlaceholders(audioPlan, pieces.ConvertedSourceTracks, pieces.ConvertedLangTracks, pieces.ProcessedSourceAudioInfo, pieces.ProcessedLangAudioInfo, pieces.AudioDelayBypassedLangIds);
                    if (pieces.ConvertedSourceTracks.Count > 0)
                    {
                        this.EnsureSourceAudioIdsForProcessedTracks(sourceTracks, pieces.SourceAudioIds, pieces.ConvertedSourceTracks);
                    }
                }
                else
                {
                    audioRequest.Plan = this.BuildAudioProcessingPlan(audioRequest, true);
                    AudioProcessingService audioService = new AudioProcessingService(this._ffmpegPath, pieces.Folder, this._mkvService);
                    AudioProcessingResult audioResult = audioService.Process(audioRequest);
                    if (audioResult.Success)
                    {
                        pieces.ConvertedSourceTracks = audioResult.SourceOutputFiles;
                        pieces.ConvertedLangTracks = audioResult.LangOutputFiles;
                        pieces.ProcessedSourceAudioInfo = audioResult.SourceOutputInfo;
                        pieces.ProcessedLangAudioInfo = audioResult.LangOutputInfo;
                        pieces.AudioDelayBypassedLangIds = audioResult.AudioDelayBypassedLangIds;
                        pieces.AudioDelayMs = audioResult.EffectiveAudioDelayMs;
                        record.AudioDelayApplied = pieces.AudioDelayMs;

                        if (pieces.ConvertedSourceTracks.Count > 0)
                        {
                            this.EnsureSourceAudioIdsForProcessedTracks(sourceTracks, pieces.SourceAudioIds, pieces.ConvertedSourceTracks);
                        }
                    }
                    else
                    {
                        done = true;
                    }
                }
            }

            // Deep analysis: applica qui la EditMap solo ai sottotitoli; AudioProcessingService materializza EditMap e stretch audio.
            if (!done && !this._deepEditApplier.ApplySubtitles(record, media, pieces.LangSubTracks, pieces.ProcessedLangSubTracks, this._opts, this._ffmpegPath, pieces.Folder) && record.Status == FileStatus.Error)
            {
                done = true;
            }

            // Subtitle canvas rewrite: lavora dopo il timeline edit per rispettare eventuali cut/insert già applicati.
            if (!done && this._opts.SubtitleCanvasRewrite)
            {
                SubtitleCanvasRewriteService subtitleCanvasService = new SubtitleCanvasRewriteService(this._toolPathResolver);
                subtitleCanvasService.ProcessImportedSubtitles(record, media, pieces.LangSubTracks, pieces.ProcessedLangSubTracks, this._opts, this._ffmpegPath, pieces.Folder);
            }

            // Capitoli da lang: ricalcolati con la stessa trasformazione dei sottotitoli importati
            if (!done && this._opts.CopyLangChapters && this._needsMerge)
            {
                long sourceDurationNs = (sourceInfo != null) ? sourceInfo.ContainerDurationNs : 0;
                string mkvExtractPath = this._toolPathResolver.ResolveMkvExtractPath(this._opts.MkvMergePath, false);
                done = !new PipelineLangChaptersBuilder().Build(record, media, sourceDurationNs, pieces.SubDelayMs, record.StretchFactor, mkvExtractPath, pieces.Folder, out string chaptersFile);
                pieces.ChaptersFile = chaptersFile;
            }

            // Sottotitoli esterni: un file sparito o illeggibile ferma il mux con il motivo
            if (!done && record.ExternalSubtitles.Count > 0)
            {
                done = !new PipelineExternalSubtitlePreparer(this._toolPathResolver).Prepare(record, media, this._opts, this._ffmpegPath, pieces.Folder, pieces.ProcessedExternalSubtitles, pieces.ExternalSubtitles);
            }

            return !done;
        }

        /// <summary>
        /// Scrive i pezzi del Lang di un record analizzato: l'audio e i sottotitoli scelti in un file a sé, allineati al Source come
        /// nel mux (tracce, audio convertito, sottotitoli elaborati, ritardi e stretch, senza video né capitoli), e i capitoli Lang
        /// ricalcolati quando le opzioni li copiano. I file intermedi si cancellano; il record finisce fatto, oppure con il mux
        /// fallito e l'analisi conservata
        /// </summary>
        /// <param name="record">Record analizzato</param>
        /// <param name="mediaFile">File audio e sottotitoli da scrivere, nella cartella dei pezzi; non scritto senza tracce scelte né sottotitoli esterni</param>
        /// <param name="chaptersFile">File XML dei capitoli da scrivere, nella stessa cartella; non scritto senza capitoli</param>
        /// <param name="mediaTracks">Riempita con la traccia d'origine di ogni traccia del file scritto, per posizione: una traccia del file
        /// Lang con il suo ID, un sottotitolo esterno con l'ID negativo del record</param>
        /// <param name="cancellationToken">Annullamento: un'elaborazione interrotta torna analizzata</param>
        /// <returns>True se i pezzi sono scritti</returns>
        public bool WriteLangPieces(FileProcessingRecord record, string mediaFile, string chaptersFile, List<TrackInfo> mediaTracks, System.Threading.CancellationToken cancellationToken)
        {
            PipelineRecordMedia media = null;
            RemuxPreparedPieces pieces = new RemuxPreparedPieces(Path.GetDirectoryName(mediaFile));
            bool written = false;
            this.SetupLogRedirect(record);
            record.Status = FileStatus.Processing;
            record.ErrorMessage = "";
            this.OnFileUpdated?.Invoke(record);
            try
            {
                ConsoleHelper.Write(LogSection.Merge, LogLevel.Header, "Lang: " + record.SourceFileName);
                this.RecalculateDelays(record);
                media = PipelineRecordMedia.Open(record, this._opts, this._needsMerge, out string normalizeError);
                if (normalizeError.Length > 0)
                    record.Fail(LogSection.Merge, normalizeError);
                else if (this.PrepareRemuxPieces(record, media, pieces))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    written = true;
                    if (pieces.LangAudioTracks.Count > 0 || pieces.LangSubTracks.Count > 0 || pieces.ExternalSubtitles.Count > 0)
                    {
                        MergeRequest mergeReq = this.CreateMergeRequest(record, media, pieces, mediaFile);
                        List<string> mergeArgs = this._mkvService.BuildLanguageMediaArguments(mergeReq);
                        record.MergeCommand = this._mkvService.FormatMergeCommand(mergeArgs);
                        this._outputManager.RunMergeAndRecord(record, mergeArgs, this._opts, this._mkvService);
                        written = record.Status == FileStatus.Done;
                        if (written)
                        {
                            // Il file scritto deve avere le tracce d'origine nell'ordine atteso: l'Assemblaggio le colloca per posizione
                            List<TrackInfo> origins = MkvToolsService.LanguageMediaTracks(mergeReq);
                            MkvFileInfo writtenInfo = this._mkvService.GetFileInfo(mediaFile);
                            written = writtenInfo != null && writtenInfo.Tracks.Count == origins.Count &&
                                origins.Select((track, index) => writtenInfo.Tracks[index].Type == track.Type).All(same => same);
                            if (written)
                                mediaTracks.AddRange(origins);
                            else
                                record.FailWith(LogSection.Merge, "remux.pipeline.langPiecesMismatch");
                        }
                    }
                    if (written && !string.IsNullOrEmpty(pieces.ChaptersFile))
                    {
                        File.Move(pieces.ChaptersFile, chaptersFile, true);
                        pieces.ChaptersFile = "";
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                record.Fail(LogSection.Merge, ex.Message);
                written = false;
            }
            finally
            {
                pieces.DeleteFiles();
                if (media != null)
                {
                    lock (this._fileInfoCacheLock)
                    {
                        foreach (string temporary in media.TemporaryPaths)
                            this._fileInfoCache.Remove(temporary);
                    }
                    media.Dispose();
                }
                if (cancellationToken.IsCancellationRequested)
                    record.RestoreAfterCancelledProcessing();
                else if (written)
                {
                    record.Status = FileStatus.Done;
                    record.Success = true;
                }
                else
                    record.FailProcessing();
                this.OnFileUpdated?.Invoke(record);
                this.ClearLogRedirect();
            }

            return written && !cancellationToken.IsCancellationRequested;
        }

        /// <summary>
        /// Assembla il risultato di un record dai pezzi preparati: costruisce il comando mkvmerge, aggiorna il record e scrive il
        /// mux nel temporaneo dell'uscita, che il chiamante pubblica o scarta
        /// </summary>
        /// <param name="record">Record da assemblare</param>
        /// <param name="media">Matroska da leggere e Lang da scrivere nel comando</param>
        /// <param name="pieces">Pezzi preparati con PrepareRemuxPieces</param>
        /// <param name="output">Temporaneo scritto da mkvmerge, null in dry-run</param>
        /// <returns>Percorso del risultato finale</returns>
        public string AssembleRemux(FileProcessingRecord record, PipelineRecordMedia media, RemuxPreparedPieces pieces, out StagedOutputFile output)
        {
            MkvFileInfo sourceInfo = this.GetCachedFileInfo(media.SourcePath);
            List<TrackInfo> sourceTracks = (sourceInfo != null) ? sourceInfo.Tracks : null;
            string stretchFactor = record.StretchFactor;
            string finalOutput = this._outputManager.ComputeFinalOutputPath(record.SourceFilePath, this._opts);
            output = null;
            if (!this._opts.DryRun)
                output = new StagedOutputFile(finalOutput);

            MergeRequest mergeReq = this.CreateMergeRequest(record, media, pieces, output != null ? output.TempPath : finalOutput);
            List<string> mergeArgs = this._mkvService.BuildMergeArguments(mergeReq);

            // Aggiorna comando nel record dai mergeArgs effettivi
            record.MergeCommand = this._mkvService.FormatMergeCommand(mergeArgs);
            record.ResultFileName = Path.GetFileName(finalOutput);
            record.ResultFilePath = finalOutput;

            // Popola dettaglio tracce nel record per display
            record.KeptSourceAudioIds = pieces.SourceAudioIds;
            record.KeptSourceSubIds = pieces.SourceSubIds;
            record.ImportedAudioTracks = pieces.LangAudioTracks;
            record.ImportedSubTracks = pieces.LangSubTracks;
            record.DisplayAudioFormat = Utils.FormatAudioFormat(this._opts.AudioFormat);

            // Calcola lingue risultato
            this.PopulateResultLanguages(record, sourceTracks, pieces.SourceAudioIds, pieces.LangAudioTracks, pieces.LangSubTracks);

            // Log info
            ConsoleHelper.Write(LogSection.Merge, LogLevel.Debug, "  Output: " + finalOutput);
            if (this._needsMerge)
            {
                string delayInfo = "  Delay: Audio " + Utils.FormatDelay(pieces.AudioDelayMs) + ", Sub " + Utils.FormatDelay(pieces.SubDelayMs);
                if (!string.IsNullOrEmpty(stretchFactor))
                    delayInfo += ", stretch: " + stretchFactor;
                ConsoleHelper.Write(LogSection.Merge, LogLevel.Debug, delayInfo);
            }

            // Esegui merge e registra risultato
            this._outputManager.RunMergeAndRecord(record, mergeArgs, this._opts, this._mkvService);
            return finalOutput;
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Richiesta di mux di un record dai pezzi preparati
        /// </summary>
        /// <param name="record">Record preparato</param>
        /// <param name="media">Matroska da leggere e Lang da scrivere nel comando</param>
        /// <param name="pieces">Pezzi preparati con PrepareRemuxPieces</param>
        /// <param name="outputFile">File scritto da mkvmerge</param>
        /// <returns>Richiesta di mux</returns>
        private MergeRequest CreateMergeRequest(FileProcessingRecord record, PipelineRecordMedia media, RemuxPreparedPieces pieces, string outputFile)
        {
            MkvFileInfo sourceInfo = this.GetCachedFileInfo(media.SourcePath);
            List<TrackInfo> sourceTracks = (sourceInfo != null) ? sourceInfo.Tracks : null;
            MergeRequest mergeReq = new MergeRequest();
            mergeReq.SourceFile = media.SourcePath;
            mergeReq.LanguageFile = this._needsMerge ? media.LangCommandPath : "";
            mergeReq.OutputFile = outputFile;
            mergeReq.SourceAudioIds = pieces.SourceAudioIds;
            if (pieces.SourceAudioIds.Count > 0)
            {
                mergeReq.SourceAudioTracks = this._trackMapper.FilterTracksByIds(sourceTracks, pieces.SourceAudioIds);
            }
            mergeReq.SourceSubIds = pieces.SourceSubIds;
            mergeReq.LangAudioTracks = pieces.LangAudioTracks;
            mergeReq.LangSubTracks = pieces.LangSubTracks;
            mergeReq.AudioDelayMs = pieces.AudioDelayMs;
            mergeReq.SubDelayMs = pieces.SubDelayMs;
            mergeReq.FilterSourceAudio = this._filterSourceAudio || pieces.ConvertedSourceTracks.Count > 0;
            mergeReq.FilterSourceSubs = this._filterSourceSubs;
            mergeReq.SubtitleStretchFactor = record.StretchFactor;
            mergeReq.SourceTitle = (sourceInfo != null) ? sourceInfo.ContainerTitle : "";
            mergeReq.ConvertedSourceTracks = pieces.ConvertedSourceTracks;
            mergeReq.ConvertedLangTracks = pieces.ConvertedLangTracks;
            if (record.AudioProcessingPreview != null)
            {
                record.AudioProcessingPreview.AddRequiredLangTrackIds(mergeReq.RequiredProcessedLangTrackIds);
            }
            mergeReq.AudioDelayBypassedLangIds = pieces.AudioDelayBypassedLangIds;
            mergeReq.ProcessedSourceAudioInfo = pieces.ProcessedSourceAudioInfo;
            mergeReq.ProcessedLangAudioInfo = pieces.ProcessedLangAudioInfo;
            mergeReq.ProcessedLangSubTracks = pieces.ProcessedLangSubTracks;
            mergeReq.ReplaceSourceChapters = this._opts.CopyLangChapters && this._needsMerge;
            mergeReq.ChaptersFile = pieces.ChaptersFile;
            mergeReq.ExternalSubtitles = pieces.ExternalSubtitles;
            return mergeReq;
        }

        /// <summary>
        /// Popola le lingue risultato nel record
        /// </summary>
        /// <param name="record">Record elaborazione corrente</param>
        /// <param name="sourceTracks">Tracce file sorgente</param>
        /// <param name="sourceAudioIds">ID tracce audio sorgente da mantenere</param>
        /// <param name="audioTracks">Tracce audio importate</param>
        /// <param name="subtitleTracks">Tracce sottotitoli importate</param>
        private void PopulateResultLanguages(FileProcessingRecord record, List<TrackInfo> sourceTracks, List<int> sourceAudioIds, List<TrackInfo> audioTracks, List<TrackInfo> subtitleTracks)
        {
            this._trackMapper.PopulateResultLanguages(record, sourceTracks, sourceAudioIds, audioTracks, subtitleTracks, this._filterSourceAudio, this._filterSourceSubs);
        }

        /// <summary>
        /// Garantisce che il merge mantenga anche le tracce source non renderizzate quando almeno una source viene processata
        /// </summary>
        /// <param name="sourceTracks">Tracce file sorgente</param>
        /// <param name="sourceAudioIds">ID audio sorgente da aggiornare</param>
        /// <param name="convertedSourceTracks">Tracce source processate come file separati</param>
        private void EnsureSourceAudioIdsForProcessedTracks(List<TrackInfo> sourceTracks, List<int> sourceAudioIds, Dictionary<int, string> convertedSourceTracks)
        {
            if (convertedSourceTracks == null || convertedSourceTracks.Count == 0)
            {
                return;
            }

            if (!this._filterSourceAudio && sourceTracks != null)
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

        /// <summary>
        /// Esegue la fase remux: prepara i pezzi nella cartella temporanea, assembla il risultato e cancella i pezzi
        /// </summary>
        /// <param name="record">Record del file</param>
        /// <param name="media">Matroska da leggere e Lang da scrivere nel comando</param>
        /// <param name="output">Temporaneo scritto da mkvmerge, null in dry-run o se il mux non parte</param>
        /// <returns>Percorso output finale o stringa vuota se errore</returns>
        private string ExecuteRemuxPhase(FileProcessingRecord record, PipelineRecordMedia media, out StagedOutputFile output)
        {
            string finalOutput = "";
            output = null;
            RemuxPreparedPieces pieces = new RemuxPreparedPieces(AppSettingsService.Instance.GetTempFolder());
            ConsoleHelper.Write(LogSection.Merge, LogLevel.Header, "Remux: " + record.SourceFileName);

            // I pezzi servono solo a questo mux: si cancellano anche quando la preparazione si ferma a metà
            try
            {
                if (this.PrepareRemuxPieces(record, media, pieces))
                {
                    finalOutput = this.AssembleRemux(record, media, pieces, out output);
                }
            }
            finally
            {
                pieces.DeleteFiles();
            }

            return finalOutput;
        }

        /// <summary>
        /// Esegue la fase encode-only: prepara file e stato per encoding
        /// </summary>
        /// <param name="record">Record del file</param>
        /// <param name="media">Matroska da leggere</param>
        /// <param name="sourceTracks">Tracce file sorgente</param>
        /// <param name="output">Temporaneo da codificare, null quando si codifica sul posto l'originale .mkv</param>
        /// <returns>Percorso output finale</returns>
        private string ExecuteEncodeOnlyPhase(FileProcessingRecord record, PipelineRecordMedia media, List<TrackInfo> sourceTracks, out StagedOutputFile output)
        {
            string finalOutput;
            output = null;
            ConsoleHelper.Write(LogSection.Encode, LogLevel.Header, "Encode: " + record.SourceFileName);

            finalOutput = this._outputManager.ComputeFinalOutputPath(record.SourceFilePath, this._opts);

            // Per encode-only l'encoding lavora su una copia, che prende il nome finale in destinazione o accanto all'originale
            // quando questo non è un .mkv; un .mkv con Sovrascrivi si codifica sul posto
            if (!this._opts.Overwrite || !MediaContainerFormats.IsMatroska(record.SourceFilePath))
            {
                ConsoleHelper.Write(LogSection.Encode, LogLevel.Debug, AppText.T("remux.pipeline.copyingToDestination"));
                output = new StagedOutputFile(finalOutput);
                File.Copy(media.SourcePath, output.TempPath, true);
            }

            record.ResultFileName = Path.GetFileName(finalOutput);

            // Popola lingue risultato (stesso file sorgente, nessuna traccia importata)
            this.PopulateResultLanguages(record, sourceTracks, new List<int>(), new List<TrackInfo>(), new List<TrackInfo>());

            if (this._opts.DryRun)
            {
                ConsoleHelper.Write(LogSection.Encode, LogLevel.Phase, "  [DRY-RUN] Encoding: " + record.SourceFileName);
                record.Success = true;
                record.Status = FileStatus.Done;
            }
            else
            {
                record.Status = FileStatus.Processing;
            }

            return finalOutput;
        }

        /// <summary>
        /// Calcola e salva sul record il piano audio per preview e dry-run
        /// </summary>
        /// <param name="request">Richiesta audio corrente</param>
        /// <param name="probeMissingDurations">True per usare ffmpeg quando mancano durate metadata</param>
        /// <returns>Piano audio calcolato</returns>
        private AudioProcessingPlan BuildAudioProcessingPlan(AudioProcessingRequest request, bool probeMissingDurations)
        {
            AudioProcessingPlanner planner = new AudioProcessingPlanner(this._mkvService, this._ffmpegPath);
            AudioProcessingPlan result = planner.BuildPlan(request, probeMissingDurations);
            request.Plan = result;
            request.Record.AudioProcessingPreview = result;
            return result;
        }

        /// <summary>
        /// Invia un messaggio di log tramite l'evento OnLogMessage
        /// </summary>
        /// <param name="section">Sezione operativa del messaggio</param>
        /// <param name="level">Livello di severità</param>
        /// <param name="text">Testo del messaggio</param>
        private void Log(LogSection section, LogLevel level, string text)
        {
            if (this.OnLogMessage != null)
            {
                this.OnLogMessage(section, level, text);
            }
        }

        /// <summary>
        /// Normalizza un percorso risolvendolo alla forma assoluta
        /// </summary>
        /// <param name="path">Percorso da normalizzare</param>
        /// <returns>Percorso assoluto normalizzato</returns>
        private string NormalizePath(string path)
        {
            string result = path;

            if (!string.IsNullOrEmpty(path))
            {
                result = Path.GetFullPath(path);
                result = result.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            return result;
        }

        /// <summary>
        /// Imposta il redirect log di ConsoleHelper verso il record e l'evento
        /// </summary>
        /// <param name="record">Record in cui salvare i log</param>
        private void SetupLogRedirect(FileProcessingRecord record)
        {
            bool inCallback = false;
            object callbackSync = new object();
            ConsoleHelper.SetLogCallback((section, level, text) =>
            {
                lock (callbackSync)
                {
                    // Guard contro ri-entranza (OnLogMessage potrebbe chiamare Write)
                    if (inCallback)
                    {
                        // Evita fallback console nella WebUI: il messaggio rientrante viene scartato
                        return;
                    }
                    inCallback = true;

                    try
                    {
                        if (level != LogLevel.Debug)
                        {
                            // Salva nel log del record con prefisso sezione
                            record.AnalysisLog.Add(ConsoleHelper.FormatSectionPrefix(section) + text);
                            // Invia all'evento per UI (CLI/WebUI)
                            if (this.OnLogMessage != null)
                            {
                                this.OnLogMessage(section, level, text);
                            }
                        }
                    }
                    finally
                    {
                        inCallback = false;
                    }
                }
            });
        }

        /// <summary>
        /// Rimuove il redirect log di ConsoleHelper
        /// </summary>
        private void ClearLogRedirect()
        {
            ConsoleHelper.ClearLogCallback();
        }

        /// <summary>
        /// Risolve i pattern codec da una lista di nomi codec
        /// </summary>
        /// <param name="codecNames">Lista nomi codec</param>
        /// <returns>Array di pattern risolti o null</returns>
        private string[] ResolveCodecPatterns(List<string> codecNames)
        {
            string[] result = null;

            if (codecNames.Count > 0)
            {
                List<string> allPatterns = new List<string>();
                for (int c = 0; c < codecNames.Count; c++)
                {
                    string[] patterns = CodecMapping.GetCodecPatterns(codecNames[c]);
                    if (patterns != null)
                    {
                        for (int p = 0; p < patterns.Length; p++)
                        {
                            if (!allPatterns.Contains(patterns[p]))
                            {
                                allPatterns.Add(patterns[p]);
                            }
                        }
                    }
                }
                if (allPatterns.Count > 0)
                {
                    result = allPatterns.ToArray();
                }
            }

            return result;
        }

        /// <summary>
        /// Ottieni MkvFileInfo da cache o tramite mkvmerge
        /// </summary>
        /// <param name="filePath">Percorso file MKV</param>
        /// <returns>Informazioni file o null se errore</returns>
        private MkvFileInfo GetCachedFileInfo(string filePath)
        {
            MkvFileInfo info;
            lock (this._fileInfoCacheLock)
            {
                if (this._fileInfoCache.ContainsKey(filePath))
                {
                    return this._fileInfoCache[filePath];
                }
            }

            if (this._isolatedPreparation)
            {
                string error = "";
                info = this._mkvService.GetFileInfoIsolated(filePath, 30000, this._preparationCancellation, message => error = message);
                if (info == null) throw new InvalidOperationException(filePath + ": " + (string.IsNullOrEmpty(error) ? AppText.T("remuxConfiguration.tracksReadFailed") : error));
            }
            else info = this._mkvService.GetFileInfo(filePath);
            if (info != null)
            {
                lock (this._fileInfoCacheLock)
                {
                    this._fileInfoCache[filePath] = info;
                }
            }

            return info;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Pattern codec risolti per filtro tracce lingua importate
        /// </summary>
        public string[] CodecPatterns
        {
            get
            {
                return this._codecPatterns;
            }
        }

        #endregion
    }
}
