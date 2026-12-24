using RemuxForge.Core.Audio;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RemuxForge.Core.Models
{
    /// <summary>
    /// Record dei dati di elaborazione per un singolo file
    /// </summary>
    public class FileProcessingRecord
    {
        #region Costanti

        /// <summary>Codice skip: ID episodio non riconosciuto nel nome</summary>
        public const string SKIP_NO_EPISODE_ID = "web.remux.skip.noEpisodeId";

        /// <summary>Codice skip: nessun file lingua abbinato</summary>
        public const string SKIP_NO_MATCH = "web.remux.skip.noMatch";

        /// <summary>Codice skip: nessuna traccia lingua corrispondente</summary>
        public const string SKIP_NO_MATCHING_TRACKS = "web.remux.skip.noMatchingTracks";

        /// <summary>Codice skip: file saltato dall'utente</summary>
        public const string SKIP_BY_USER = "web.merge.skipByUser";

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public FileProcessingRecord()
        {
            this.EpisodeId = "";
            this.SourceFileName = "";
            this.SourceSize = 0;
            this.SourceAudioLangs = new List<string>();
            this.SourceSubLangs = new List<string>();
            this.LangFileName = "";
            this.LangSize = 0;
            this.LangAudioLangs = new List<string>();
            this.LangSubLangs = new List<string>();
            this.ResultFileName = "";
            this.ResultSize = 0;
            this.ResultAudioLangs = new List<string>();
            this.ResultSubLangs = new List<string>();
            this.AudioDelayApplied = 0;
            this.SubDelayApplied = 0;
            this.FrameSyncTimeMs = 0;
            this.MergeTimeMs = 0;
            this.StretchFactor = "";
            this.SpeedCorrectionApplied = false;
            this.Success = false;
            this.SkipReason = "";
            this.Status = FileStatus.Pending;
            this.ManualAudioDelayMs = 0;
            this.ManualSubDelayMs = 0;
            this.ExternalSubtitles = new List<ExternalSubtitle>();
            this.AnalysisLog = new List<string>();
            this.ErrorMessage = "";
            this.SourceFilePath = "";
            this.LangFilePath = "";
            this.SyncOffsetMs = 0;
            this.MergeCommand = "";
            this.EncodingProfileName = "";
            this.EncodingTimeMs = 0;
            this.EncodedSize = 0;
            this.EncodingCommand = "";
            this.ResultFilePath = "";
            this.SourceAudioTracks = new List<TrackInfo>();
            this.SourceSubTracks = new List<TrackInfo>();
            this.KeptSourceAudioIds = new List<int>();
            this.KeptSourceSubIds = new List<int>();
            this.ImportedAudioTracks = new List<TrackInfo>();
            this.ImportedSubTracks = new List<TrackInfo>();
            this.DisplayAudioFormat = "";
            this.DeepAnalysisMap = null;
            this.DeepAnalysisTimeMs = 0;
            this.DeepAnalysisApplied = false;
            this.DeepAnalysisMapManuallyEdited = false;
            this.DeepAnalysisResult = null;
            this.DeepAnalysisDiagnosticsPath = "";
            this.ConstantDelayResolved = false;
            this.FrameSyncResult = null;
            this.AudioProcessingPreview = null;
            this.ErrorFromPreview = false;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Ripulisce tutti i risultati derivati lasciando intatti identità file e delay manuali
        /// </summary>
        public void ResetDerivedState()
        {
            this.SourceAudioLangs.Clear();
            this.SourceSubLangs.Clear();
            this.LangAudioLangs.Clear();
            this.LangSubLangs.Clear();
            this.ResultFileName = "";
            this.ResultSize = 0;
            this.ResultAudioLangs.Clear();
            this.ResultSubLangs.Clear();
            this.AudioDelayApplied = 0;
            this.SubDelayApplied = 0;
            this.FrameSyncTimeMs = 0;
            this.FrameSyncResult = null;
            this.MergeTimeMs = 0;
            this.StretchFactor = "";
            this.SpeedCorrectionApplied = false;
            this.Success = false;
            this.SkipReason = "";
            this.AnalysisLog.Clear();
            this.ErrorMessage = "";
            this.SyncOffsetMs = 0;
            this.MergeCommand = "";
            this.EncodingProfileName = "";
            this.EncodingTimeMs = 0;
            this.EncodedSize = 0;
            this.EncodingCommand = "";
            this.ResultFilePath = "";
            this.SourceAudioTracks.Clear();
            this.SourceSubTracks.Clear();
            this.KeptSourceAudioIds.Clear();
            this.KeptSourceSubIds.Clear();
            this.ImportedAudioTracks.Clear();
            this.ImportedSubTracks.Clear();
            this.DisplayAudioFormat = "";
            this.DeepAnalysisMap = null;
            this.DeepAnalysisTimeMs = 0;
            this.DeepAnalysisApplied = false;
            this.DeepAnalysisMapManuallyEdited = false;
            this.DeepAnalysisResult = null;
            this.DeepAnalysisDiagnosticsPath = "";
            this.ConstantDelayResolved = false;
            this.AudioProcessingPreview = null;
            this.ErrorFromPreview = false;
        }

        /// <summary>
        /// Riporta in attesa un'analisi interrotta, lasciando invariati gli stati gia' stabili
        /// </summary>
        public void RestoreAfterCancelledAnalysis()
        {
            if (this.Status != FileStatus.Analyzing)
                return;

            this.Status = FileStatus.Pending;
            this.ErrorMessage = "";
        }

        /// <summary>
        /// Mette il record in errore e scrive il messaggio nel log: senza la riga di log la CLI mostra solo il conteggio degli errori
        /// </summary>
        /// <param name="section">Sezione del log</param>
        /// <param name="message">Messaggio localizzato</param>
        public void Fail(LogSection section, string message)
        {
            ConsoleHelper.Write(section, LogLevel.Error, "  " + message);
            this.ErrorMessage = message;
            this.Status = FileStatus.Error;
        }

        /// <summary>
        /// Mette il record in errore con un messaggio da una risorsa di testo e lo scrive nel log
        /// </summary>
        /// <param name="section">Sezione del log</param>
        /// <param name="key">Risorsa di testo</param>
        /// <param name="args">Argomenti della risorsa</param>
        public void FailWith(LogSection section, string key, params object[] args)
        {
            this.Fail(section, AppText.F(key, args));
            this.SetErrorKey(key, args);
        }

        /// <summary>
        /// Scrive il messaggio di errore da una risorsa di testo, tenendo la risorsa
        /// </summary>
        /// <param name="key">Risorsa di testo</param>
        /// <param name="args">Argomenti della risorsa</param>
        public void SetError(string key, params object[] args)
        {
            // Le risorse condivise con il log possono avere il rientro della riga: nel record il messaggio non lo porta
            this.ErrorMessage = AppText.F(key, args).Trim();
            this.SetErrorKey(key, args);
        }

        /// <summary>
        /// Copia il messaggio di errore di un altro record con la sua risorsa
        /// </summary>
        /// <param name="source">Record da cui copiare</param>
        public void CopyErrorFrom(FileProcessingRecord source)
        {
            this.ErrorMessage = source.ErrorMessage;
            this.ErrorKey = source.ErrorKey;
            this.ErrorArgs = new List<string>(source.ErrorArgs);
        }

        /// <summary>
        /// Mette il record in errore per il piano audio dell'anteprima; l'errore è dell'anteprima solo se il record era analizzato,
        /// o se l'aveva già messo lei: un record con l'analisi fallita resta un errore dell'analisi
        /// </summary>
        /// <param name="message">Messaggio localizzato</param>
        public void FailPreview(string message)
        {
            this.ErrorFromPreview = this.ErrorFromPreview || this.Status == FileStatus.Analyzed || this.Status == FileStatus.MuxError;
            // Un errore di mux resta tale: l'analisi è valida e il nuovo mux ripeterà lo stesso controllo
            if (this.Status == FileStatus.MuxError)
            {
                ConsoleHelper.Write(LogSection.Merge, LogLevel.Error, "  " + message);
                this.ErrorMessage = message;
                return;
            }
            this.Fail(LogSection.Merge, message);
        }

        /// <summary>
        /// Anteprima riuscita: azzera il messaggio e riporta ad Analyzed il record che aveva messo in errore l'anteprima;
        /// il motivo di un errore di mux resta finché il mux non riesce
        /// </summary>
        public void ClearPreviewError()
        {
            if (this.Status != FileStatus.MuxError || this.ErrorFromPreview)
                this.ErrorMessage = "";
            if (this.ErrorFromPreview && this.Status == FileStatus.Error)
                this.Status = FileStatus.Analyzed;
            this.ErrorFromPreview = false;
        }

        /// <summary>
        /// Riporta ad Analyzed un'elaborazione interrotta, che si rilancia senza rianalizzare. Resta com'è il record saltato o
        /// con il remux già riuscito: il risultato prende il nome finale solo a elaborazione conclusa
        /// </summary>
        public void RestoreAfterCancelledProcessing()
        {
            if (this.Status == FileStatus.Done || this.Status == FileStatus.Skipped)
                return;

            this.Status = FileStatus.Analyzed;
            this.Success = false;
            this.ErrorMessage = "";
        }

        /// <summary>
        /// Chiude un'elaborazione fallita dopo l'ingresso in Processing: offset, stretch, EditMap e ritardi restano, e il mux si
        /// ripete senza rianalizzare
        /// </summary>
        public void FailProcessing()
        {
            if (this.Status == FileStatus.Done || this.Status == FileStatus.Skipped)
                return;

            if (string.IsNullOrEmpty(this.ErrorMessage))
                this.SetError("remux.pipeline.processingFailed");
            this.Status = FileStatus.MuxError;
            this.Success = false;
        }

        /// <summary>
        /// Riporta ad Analyzed un record analizzato, elaborato o con il mux fallito, per un nuovo mux: restano offset, stretch, EditMap,
        /// risultati d'analisi e ritardi manuali, si azzerano solo gli esiti del mux
        /// </summary>
        public void ReopenForRemux()
        {
            this.Status = FileStatus.Analyzed;
            this.Success = false;
            this.ErrorMessage = "";
            this.ErrorFromPreview = false;
            this.ResultSize = 0;
            this.MergeTimeMs = 0;
            this.EncodingProfileName = "";
            this.EncodingTimeMs = 0;
            this.EncodedSize = 0;
            this.EncodingCommand = "";
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Tiene la risorsa del messaggio di errore appena scritto
        /// </summary>
        /// <param name="key">Risorsa di testo</param>
        /// <param name="args">Argomenti della risorsa</param>
        private void SetErrorKey(string key, object[] args)
        {
            this.ErrorKey = key;
            this.ErrorArgs = args.Select(arg => Convert.ToString(arg, CultureInfo.InvariantCulture) ?? "").ToList();
        }

        #endregion

        #region Proprietà

        /// <summary>Input del lavoro, preservato da ResetDerivedState; clonare separatamente nell'orchestratore.</summary>
        public RemuxPairTrackSelection ExplicitTrackSelection { get; set; }

        /// <summary>Distingue lo skip derivato dalla selezione da uno skip manuale o di matching.</summary>
        public bool SkippedByTrackSelection { get; private set; }

        /// <summary>Copia detached dell'input e della provenienza dello skip per i clone dell'orchestratore.</summary>
        public void CopyTrackSelectionStateFrom(FileProcessingRecord source)
        {
            this.ExplicitTrackSelection = source.ExplicitTrackSelection?.Clone();
            this.SkippedByTrackSelection = source.SkippedByTrackSelection;
        }

        /// <summary>Usare per lo skip workspace anche quando il record era già saltato dalla selezione.</summary>
        public void SetManualSkip(string reason)
        {
            this.SkippedByTrackSelection = false;
            this.Status = FileStatus.Skipped;
            this.SkipReason = reason;
        }

        public void ApplyTrackSelection(RemuxPairTrackSelection selection)
        {
            this.ExplicitTrackSelection = selection?.Clone();
            this.ApplySelectionSkip(selection != null && !selection.IsProcessable);
        }

        /// <summary>Eligibility risolta dal Core, valida anche per regole opt-in; preserva gli skip manuali.</summary>
        public void ApplySelectionSkip(bool noLangTracks)
        {
            bool wasSelectionSkip = this.SkippedByTrackSelection;
            // Un record saltato per altri motivi non diventa uno skip derivato e non viene riattivato.
            if (this.Status == FileStatus.Skipped && !wasSelectionSkip) return;
            // Un sottotitolo esterno basta a rendere la coppia elaborabile
            this.SkippedByTrackSelection = noLangTracks && this.ExternalSubtitles.Count == 0;
            if (this.SkippedByTrackSelection && (this.Status != FileStatus.Skipped || wasSelectionSkip))
            {
                this.ResetDerivedState();
                this.Status = FileStatus.Skipped;
            }
            else if (wasSelectionSkip && !this.SkippedByTrackSelection)
            {
                this.ResetDerivedState();
                this.Status = FileStatus.Pending;
            }
        }

        /// <summary>
        /// Identificatore episodio estratto dal pattern
        /// </summary>
        public string EpisodeId { get; set; }

        /// <summary>
        /// Nome file sorgente
        /// </summary>
        public string SourceFileName { get; set; }

        /// <summary>
        /// Dimensione file sorgente in bytes
        /// </summary>
        public long SourceSize { get; set; }

        /// <summary>
        /// Lingue tracce audio nel file sorgente
        /// </summary>
        public List<string> SourceAudioLangs { get; set; }

        /// <summary>
        /// Lingue tracce sottotitoli nel file sorgente
        /// </summary>
        public List<string> SourceSubLangs { get; set; }

        /// <summary>
        /// Nome file lingua
        /// </summary>
        public string LangFileName { get; set; }

        /// <summary>
        /// Dimensione file lingua in bytes
        /// </summary>
        public long LangSize { get; set; }

        /// <summary>
        /// Lingue tracce audio nel file lingua
        /// </summary>
        public List<string> LangAudioLangs { get; set; }

        /// <summary>
        /// Lingue tracce sottotitoli nel file lingua
        /// </summary>
        public List<string> LangSubLangs { get; set; }

        /// <summary>
        /// Nome file risultato
        /// </summary>
        public string ResultFileName { get; set; }

        /// <summary>
        /// Dimensione file risultato in bytes
        /// </summary>
        public long ResultSize { get; set; }

        /// <summary>
        /// Lingue tracce audio nel file risultato
        /// </summary>
        public List<string> ResultAudioLangs { get; set; }

        /// <summary>
        /// Lingue tracce sottotitoli nel file risultato
        /// </summary>
        public List<string> ResultSubLangs { get; set; }

        /// <summary>
        /// Delay audio applicato in millisecondi
        /// </summary>
        public int AudioDelayApplied { get; set; }

        /// <summary>
        /// Delay sottotitoli applicato in millisecondi
        /// </summary>
        public int SubDelayApplied { get; set; }

        /// <summary>
        /// Tempo di esecuzione Frame Sync in millisecondi
        /// </summary>
        public long FrameSyncTimeMs { get; set; }

        /// <summary>
        /// Risultato dettagliato frame-sync, null se non eseguito
        /// </summary>
        public FrameSyncResult FrameSyncResult { get; set; }

        /// <summary>
        /// Tempo di esecuzione merge mkvmerge in millisecondi
        /// </summary>
        public long MergeTimeMs { get; set; }

        /// <summary>
        /// Stopwatch timestamp taken when the current analysis started, zero when no analysis is running
        /// </summary>
        public long AnalysisStartTimestamp { get; set; }

        /// <summary>
        /// Indica se l'elaborazione è stata completata con successo
        /// </summary>
        public bool Success { get; set; }

        /// <summary>
        /// Fattore di stretch applicato, vuoto se nessuna correzione
        /// </summary>
        public string StretchFactor { get; set; }

        /// <summary>
        /// Indica se la correzione velocità è stata applicata
        /// </summary>
        public bool SpeedCorrectionApplied { get; set; }

        /// <summary>
        /// Motivo dello skip o errore, se applicabile, nella lingua corrente quando deriva da un codice
        /// </summary>
        private string _skipReason;
        public string SkipReason
        {
            get
            {
                if (this.SkippedByTrackSelection)
                    return AppText.T("remuxConfiguration.noLangSelected");
                return !string.IsNullOrEmpty(this.SkipCode) ? AppText.T(this.SkipCode) : this._skipReason;
            }
            set
            {
                this._skipReason = value;
                this.SkipCode = "";
            }
        }

        /// <summary>
        /// Codice stabile dello skip (costanti SKIP_*), vuoto per uno skip con testo libero
        /// </summary>
        public string SkipCode { get; set; }

        /// <summary>
        /// Stato corrente del file nel pipeline di elaborazione
        /// </summary>
        public FileStatus Status { get; set; }

        /// <summary>
        /// Override delay audio per-file impostato dall'utente nella UI
        /// </summary>
        public int ManualAudioDelayMs { get; set; }

        /// <summary>
        /// Override delay sottotitoli per-file impostato dall'utente nella UI
        /// </summary>
        public int ManualSubDelayMs { get; set; }

        /// <summary>
        /// Sottotitoli esterni abbinati all'episodio: ingresso del mux come i ritardi manuali, l'analisi non li azzera
        /// </summary>
        public List<ExternalSubtitle> ExternalSubtitles { get; set; }

        /// <summary>
        /// Log catturato durante l'analisi del file
        /// </summary>
        public List<string> AnalysisLog { get; set; }

        /// <summary>
        /// Messaggio di errore se l'elaborazione è fallita; scriverlo toglie la risorsa da cui veniva
        /// </summary>
        private string _errorMessage;
        public string ErrorMessage
        {
            get { return this._errorMessage; }
            set
            {
                this._errorMessage = value;
                this.ErrorKey = "";
                this.ErrorArgs = new List<string>();
            }
        }

        /// <summary>
        /// Risorsa di testo del messaggio di errore, vuota per un messaggio di uno strumento o di un'eccezione: chi mostra l'errore più
        /// tardi la traduce nella lingua del momento
        /// </summary>
        public string ErrorKey { get; private set; } = "";

        /// <summary>
        /// Argomenti della risorsa del messaggio di errore
        /// </summary>
        public List<string> ErrorArgs { get; private set; } = new List<string>();

        /// <summary>
        /// Indica che l'errore corrente l'ha messo l'anteprima del comando su un record analizzato
        /// </summary>
        public bool ErrorFromPreview { get; set; }

        /// <summary>
        /// Percorso completo al file sorgente
        /// </summary>
        public string SourceFilePath { get; set; }

        /// <summary>
        /// Percorso completo al file lingua
        /// </summary>
        public string LangFilePath { get; set; }

        /// <summary>
        /// Offset sync auto-calcolato in millisecondi (da speed correction o frame-sync)
        /// </summary>
        public int SyncOffsetMs { get; set; }

        /// <summary>
        /// Comando mkvmerge risultante
        /// </summary>
        public string MergeCommand { get; set; }

        /// <summary>
        /// Nome del profilo di encoding applicato, vuoto se nessuno
        /// </summary>
        public string EncodingProfileName { get; set; }

        /// <summary>
        /// Tempo di esecuzione encoding ffmpeg in millisecondi
        /// </summary>
        public long EncodingTimeMs { get; set; }

        /// <summary>
        /// Dimensione file dopo encoding in bytes
        /// </summary>
        public long EncodedSize { get; set; }

        /// <summary>
        /// Comando ffmpeg di encoding generato
        /// </summary>
        public string EncodingCommand { get; set; }

        /// <summary>
        /// Percorso completo del file risultato
        /// </summary>
        public string ResultFilePath { get; set; }

        /// <summary>
        /// Tracce audio presenti nel file sorgente
        /// </summary>
        public List<TrackInfo> SourceAudioTracks { get; set; }

        /// <summary>
        /// Tracce sottotitoli presenti nel file sorgente
        /// </summary>
        public List<TrackInfo> SourceSubTracks { get; set; }

        /// <summary>
        /// ID tracce audio sorgente mantenute dopo filtro
        /// </summary>
        public List<int> KeptSourceAudioIds { get; set; }

        /// <summary>
        /// ID tracce sottotitoli sorgente mantenute dopo filtro
        /// </summary>
        public List<int> KeptSourceSubIds { get; set; }

        /// <summary>
        /// Tracce audio importate dal file lingua
        /// </summary>
        public List<TrackInfo> ImportedAudioTracks { get; set; }

        /// <summary>
        /// Tracce sottotitoli importate dal file lingua
        /// </summary>
        public List<TrackInfo> ImportedSubTracks { get; set; }

        /// <summary>
        /// Formato conversione audio per display, vuoto se nessuna
        /// </summary>
        public string DisplayAudioFormat { get; set; }

        /// <summary>
        /// EditMap prodotta dalla deep analysis, null se non eseguita
        /// </summary>
        public EditMap DeepAnalysisMap { get; set; }

        /// <summary>
        /// Tempo di esecuzione deep analysis in millisecondi
        /// </summary>
        public long DeepAnalysisTimeMs { get; set; }

        /// <summary>
        /// Indica se la deep analysis è stata eseguita con successo
        /// </summary>
        public bool DeepAnalysisApplied { get; set; }

        /// <summary>
        /// True quando l'analisi è stata rifiutata ma ha lasciato una mappa candidata: il record attende l'utente nell'editor
        /// </summary>
        public bool IsWaitingForMapReview { get { return this.Status == FileStatus.Error && this.DeepAnalysisMap != null; } }

        /// <summary>
        /// Indica che la EditMap attiva è stata sostituita manualmente dopo lo scan
        /// </summary>
        public bool DeepAnalysisMapManuallyEdited { get; set; }

        /// <summary>
        /// True quando la ricerca del delay costante ha risolto l'episodio e l'analisi del montaggio non è partita
        /// </summary>
        public bool ConstantDelayResolved { get; set; }

        /// <summary>
        /// Risultato diagnostico DeepAnalysis, null se la modalità non è stata eseguita
        /// </summary>
        public DeepAnalysisResult DeepAnalysisResult { get; set; }

        /// <summary>
        /// Percorso server-side della diagnostica Deep Analysis dell'episodio
        /// </summary>
        public string DeepAnalysisDiagnosticsPath { get; set; }

        /// <summary>
        /// Piano audio usato da preview dettaglio e dry-run, null se non calcolato
        /// </summary>
        public AudioProcessingPlan AudioProcessingPreview { get; set; }

        #endregion
    }
}
