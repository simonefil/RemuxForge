using RemuxForge.Core.Audio;
using RemuxForge.Core.Models;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Tipo di Project
    /// </summary>
    public enum ProjectKind
    {
        /// <summary>Serie: un file finale per episodio</summary>
        Series,

        /// <summary>Film: un solo file finale</summary>
        Movie
    }

    /// <summary>
    /// Stato del giro di un Project
    /// </summary>
    public enum ProjectRunState
    {
        /// <summary>Giro non ancora avviato</summary>
        NotStarted,

        /// <summary>Al lavoro</summary>
        Working,

        /// <summary>Fermo su episodi che attendono l'utente</summary>
        WaitingForUser,

        /// <summary>Fermato dall'utente o da un ingresso che non torna</summary>
        Stopped,

        /// <summary>Finito</summary>
        Finished,

        /// <summary>Finito con episodi ancora fermi</summary>
        FinishedWithStuck
    }

    /// <summary>
    /// Fase della Preparazione in cui è il giro
    /// </summary>
    public enum ProjectRunPhase
    {
        /// <summary>Sincronizzazione di tutti gli episodi</summary>
        Synchronization,

        /// <summary>Scrittura dei pezzi e Assemblaggio, dopo il passaggio della fermata</summary>
        Pieces
    }

    /// <summary>
    /// Project: la Definizione del file finale di ogni episodio (da dove, abbinamenti, tabella del risultato, ricodifica, rifiniture e
    /// pannelli delle fasi) e lo stato del giro
    /// </summary>
    public class Project
    {
        #region Costanti

        /// <summary>
        /// Versione del formato di project.json
        /// </summary>
        public const int SCHEMA_VERSION = 2;

        /// <summary>
        /// Identificativo dell'input Source nelle righe, negli stati e nei pezzi
        /// </summary>
        public const string SOURCE_INPUT_ID = "source";

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public Project()
        {
            this.SchemaVersion = SCHEMA_VERSION;
            this.Id = "";
            this.Name = "";
            this.CreatedAt = DateTimeOffset.Now;
            this.UpdatedAt = this.CreatedAt;
            this.Kind = ProjectKind.Series;
            this.Catalog = null;
            this.AiContext = "";
            this.SourcePath = "";
            this.Recursive = true;
            this.Langs = new List<ProjectLang>();
            this.MatchPattern = @"S(\d+)E(\d+)";
            this.DestinationFolder = "";
            this.Elements = new List<ProjectElement>();
            this.Rows = new List<ProjectResultRow>();
            this.ChaptersInputId = SOURCE_INPUT_ID;
            this.Reencode = false;
            this.EncodingProfileName = "";
            this.CatalogEnabled = false;
            this.PresetEnabled = false;
            this.RenameEnabled = false;
            this.PresetName = "";
            this.Rename = new ProjectRenameConfiguration();
            this.AutoRemux = false;
            this.AutoTranslation = false;
            this.RunState = ProjectRunState.NotStarted;
            this.RunPhase = ProjectRunPhase.Synchronization;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Versione del formato
        /// </summary>
        public int SchemaVersion { get; set; }

        /// <summary>
        /// Identificativo, uguale al nome della cartella
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// Nome mostrato nell'elenco e nelle briciole
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Creazione
        /// </summary>
        public DateTimeOffset CreatedAt { get; set; }

        /// <summary>
        /// Ultima modifica
        /// </summary>
        public DateTimeOffset UpdatedAt { get; set; }

        /// <summary>
        /// Film o serie
        /// </summary>
        public ProjectKind Kind { get; set; }

        /// <summary>
        /// Titolo del catalogo con l'abbinamento degli episodi Source e il modello del titolo, null finché non è scelto
        /// </summary>
        public ProjectCatalogMatch Catalog { get; set; }

        /// <summary>
        /// Contesto per l'AI, unico per tutte le traduzioni
        /// </summary>
        public string AiContext { get; set; }

        /// <summary>
        /// Cartella o file Source
        /// </summary>
        public string SourcePath { get; set; }

        /// <summary>
        /// Cerca i file Source anche nelle sottocartelle
        /// </summary>
        public bool Recursive { get; set; }

        /// <summary>
        /// Lang, indipendenti fra loro e senza ordine
        /// </summary>
        public List<ProjectLang> Langs { get; set; }

        /// <summary>
        /// Espressione che abbina i file Lang ai file Source
        /// </summary>
        public string MatchPattern { get; set; }

        /// <summary>
        /// Cartella dove nascono i file finali
        /// </summary>
        public string DestinationFolder { get; set; }

        /// <summary>
        /// Episodi Source con i loro abbinamenti e lo stato del giro, nell'ordine dell'elenco
        /// </summary>
        public List<ProjectElement> Elements { get; set; }

        /// <summary>
        /// Righe della tabella del risultato nell'ordine delle tracce del file finale, con il video Source primo
        /// </summary>
        public List<ProjectResultRow> Rows { get; set; }

        /// <summary>
        /// Input da cui vengono i capitoli: il Source o una Lang
        /// </summary>
        public string ChaptersInputId { get; set; }

        /// <summary>
        /// Ricodifica del video all'Assemblaggio
        /// </summary>
        public bool Reencode { get; set; }

        /// <summary>
        /// Profilo di codifica della libreria, letto per nome all'Assemblaggio
        /// </summary>
        public string EncodingProfileName { get; set; }

        /// <summary>
        /// Rifinitura Catalogo: titolo e dati del catalogo nei metadati
        /// </summary>
        public bool CatalogEnabled { get; set; }

        /// <summary>
        /// Rifinitura Preset Metadata
        /// </summary>
        public bool PresetEnabled { get; set; }

        /// <summary>
        /// Rifinitura Rinomina
        /// </summary>
        public bool RenameEnabled { get; set; }

        /// <summary>
        /// Preset Metadata della libreria, letto per nome alla rifinitura
        /// </summary>
        public string PresetName { get; set; }

        /// <summary>
        /// Pila della rinomina
        /// </summary>
        public ProjectRenameConfiguration Rename { get; set; }

        /// <summary>
        /// Dopo la sincronizzazione prosegue con pezzi e Assemblaggio senza fermarsi, se nessun episodio è in errore o in attesa
        /// </summary>
        public bool AutoRemux { get; set; }

        /// <summary>
        /// Approva glossario e revisione della traduzione senza fermarsi, se non restano battute non tradotte
        /// </summary>
        public bool AutoTranslation { get; set; }

        /// <summary>
        /// Stato del giro
        /// </summary>
        public ProjectRunState RunState { get; set; }

        /// <summary>
        /// Fase della Preparazione in cui è il giro: alla riapertura un giro che era oltre la fermata prosegue da lì
        /// </summary>
        public ProjectRunPhase RunPhase { get; set; }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Aggiunge una Lang senza file
        /// </summary>
        /// <returns>Lang aggiunta</returns>
        public ProjectLang AddLang()
        {
            ProjectLang lang = new ProjectLang { Id = Guid.NewGuid().ToString("N") };
            this.Langs.Add(lang);
            return lang;
        }

        /// <summary>
        /// Toglie una Lang con i suoi abbinamenti, le sue righe, i suoi stati, i suoi pezzi e il lavoro a mano; i capitoli che venivano
        /// da lei tornano al Source
        /// </summary>
        /// <param name="langId">Lang</param>
        /// <returns>True se la Lang c'era</returns>
        public bool RemoveLang(string langId)
        {
            if (this.Langs.RemoveAll(lang => lang.Id == langId) == 0)
                return false;

            foreach (ProjectElement element in this.Elements)
            {
                element.Matches.RemoveAll(match => match.LangId == langId);
                element.States.RemoveAll(state => state.InputId == langId);
                element.StatesBeforeExclusion.RemoveAll(state => state.InputId == langId);
                element.Pieces.RemoveAll(piece => piece.InputId == langId);
                element.ManualWork.RemoveAll(work => work.LangId == langId);
            }
            this.Rows.RemoveAll(row => row.InputId == langId);
            if (this.ChaptersInputId == langId)
                this.ChaptersInputId = SOURCE_INPUT_ID;
            return true;
        }

        /// <summary>
        /// True se in Rifinitura è attivo il Catalogo o la Rinomina: il titolo del catalogo serve e la serie va abbinata agli episodi
        /// </summary>
        /// <returns>True se il titolo è richiesto</returns>
        public bool IsTitleRequired()
        {
            return this.CatalogEnabled || this.RenameEnabled;
        }

        /// <summary>
        /// Codice dell'episodio letto dal nome del file Source con il pattern
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Codice, per esempio S01E01; vuoto se il pattern non trova nulla o non è valido</returns>
        public string EpisodeLabel(ProjectElement element)
        {
            if (string.IsNullOrEmpty(this.MatchPattern))
                return "";
            try
            {
                return Regex.Match(Path.GetFileName(element.SourcePath), this.MatchPattern, RegexOptions.IgnoreCase).Value;
            }
            catch (ArgumentException)
            {
                return "";
            }
        }

        #endregion
    }

    /// <summary>
    /// Lang del Project: file o cartella e impostazioni dei suoi pannelli di Preparazione
    /// </summary>
    public class ProjectLang
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public ProjectLang()
        {
            this.Id = "";
            this.Path = "";
            this.Language = "";
            this.MuxKind = RemuxMuxKind.Simple;
            this.AudioDelay = 0;
            this.SubtitleDelay = 0;
            this.SpeedCorrectionMode = Options.SPEED_CORRECTION_OFF;
            this.ManualStretchFactor = "";
            this.AnalysisCropSourcePx = "";
            this.AnalysisCropLanguagePx = "";
            this.AudioSourceFillThresholdMs = 0;
            this.AudioSourceFillLanguage = "";
            this.AudioSourceFillStart = false;
            this.AudioSourceFillEnd = false;
            this.AudioSourceFillInsertSilence = false;
            this.AudioSourceFillGainDb = 0.0;
            this.SubtitleCanvasRewrite = false;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Identificativo della Lang, stabile per righe, abbinamenti, stati e pezzi
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// Cartella o file Lang
        /// </summary>
        public string Path { get; set; }

        /// <summary>
        /// Lingua della Lang letta dai suoi file, vuota prima della lettura
        /// </summary>
        public string Language { get; set; }

        /// <summary>
        /// Tipo di sincronizzazione
        /// </summary>
        public RemuxMuxKind MuxKind { get; set; }

        /// <summary>
        /// Delay dell'audio in ms con il Mux semplice
        /// </summary>
        public int AudioDelay { get; set; }

        /// <summary>
        /// Delay dei sottotitoli in ms con il Mux semplice
        /// </summary>
        public int SubtitleDelay { get; set; }

        /// <summary>
        /// Correzione della velocità
        /// </summary>
        public string SpeedCorrectionMode { get; set; }

        /// <summary>
        /// Fattore di velocità scelto a mano
        /// </summary>
        public string ManualStretchFactor { get; set; }

        /// <summary>
        /// Ritaglio del Source per l'analisi visiva
        /// </summary>
        public string AnalysisCropSourcePx { get; set; }

        /// <summary>
        /// Ritaglio della Lang per l'analisi visiva
        /// </summary>
        public string AnalysisCropLanguagePx { get; set; }

        /// <summary>
        /// Soglia in ms dei vuoti riempiti dal Source
        /// </summary>
        public int AudioSourceFillThresholdMs { get; set; }

        /// <summary>
        /// Lingua dell'audio Source del riempimento
        /// </summary>
        public string AudioSourceFillLanguage { get; set; }

        /// <summary>
        /// Riempie l'inizio
        /// </summary>
        public bool AudioSourceFillStart { get; set; }

        /// <summary>
        /// Riempie la fine
        /// </summary>
        public bool AudioSourceFillEnd { get; set; }

        /// <summary>
        /// Riempie i vuoti inseriti
        /// </summary>
        public bool AudioSourceFillInsertSilence { get; set; }

        /// <summary>
        /// Volume in dB dell'audio di riempimento
        /// </summary>
        public double AudioSourceFillGainDb { get; set; }

        /// <summary>
        /// Adatta il canvas dei sottotitoli
        /// </summary>
        public bool SubtitleCanvasRewrite { get; set; }

        #endregion
    }

    /// <summary>
    /// Tipo di riga della tabella del risultato
    /// </summary>
    public enum ProjectRowKind
    {
        /// <summary>Video del Source, sempre prima</summary>
        Video,

        /// <summary>Gruppo di tracce audio o sottotitoli di un input</summary>
        Group,

        /// <summary>Sottotitolo tradotto da un gruppo</summary>
        Translation
    }

    /// <summary>
    /// Riga della tabella del risultato: una traccia del file finale con la sua origine, cosa ci si fa, nome e flag
    /// </summary>
    public class ProjectResultRow
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public ProjectResultRow()
        {
            this.Id = "";
            this.Kind = ProjectRowKind.Group;
            this.InputId = Project.SOURCE_INPUT_ID;
            this.GroupKey = "";
            this.Kept = false;
            this.Conversion = null;
            this.TranslatedRowId = "";
            this.Language = "";
            this.Translation = null;
            this.Name = "";
            this.Default = false;
            this.Forced = false;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Identificativo della riga, stabile per stati e pezzi
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// Tipo di riga
        /// </summary>
        public ProjectRowKind Kind { get; set; }

        /// <summary>
        /// Input che fornisce la traccia: il Source o una Lang
        /// </summary>
        public string InputId { get; set; }

        /// <summary>
        /// Chiave del gruppo di tracce dell'inventario, vuota per video e tradotti
        /// </summary>
        public string GroupKey { get; set; }

        /// <summary>
        /// Gruppo tenuto nel file finale
        /// </summary>
        public bool Kept { get; set; }

        /// <summary>
        /// Conversione dell'audio, null senza conversione
        /// </summary>
        public AudioConversion Conversion { get; set; }

        /// <summary>
        /// Riga del gruppo tradotto, solo per un tradotto
        /// </summary>
        public string TranslatedRowId { get; set; }

        /// <summary>
        /// Lingua d'arrivo di un tradotto
        /// </summary>
        public string Language { get; set; }

        /// <summary>
        /// Pannello Traduzione di un tradotto, null per le altre righe
        /// </summary>
        public ProjectTranslation Translation { get; set; }

        /// <summary>
        /// Nome della traccia nel file finale
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Traccia predefinita
        /// </summary>
        public bool Default { get; set; }

        /// <summary>
        /// Traccia forzata
        /// </summary>
        public bool Forced { get; set; }

        #endregion
    }

    /// <summary>
    /// Pannello Traduzione di una riga tradotta e lavoro di traduzione che il giro crea per lei
    /// </summary>
    public class ProjectTranslation
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public ProjectTranslation()
        {
            this.Name = "";
            this.ReviewMode = TranslationReviewMode.Full;
            this.Models = new TranslationPhaseModels
            {
                Analysis = TranslationPhaseModels.DEFAULT_MODEL,
                Translation = TranslationPhaseModels.DEFAULT_MODEL,
                Review = TranslationPhaseModels.DEFAULT_MODEL
            };
            this.ReasoningEfforts = new TranslationPhaseModels
            {
                Analysis = TranslationPhaseModels.DEFAULT_REASONING_EFFORT,
                Translation = TranslationPhaseModels.DEFAULT_REASONING_EFFORT,
                Review = TranslationPhaseModels.DEFAULT_REASONING_EFFORT
            };
            this.MaxParallelFiles = TranslationTaskOptions.DEFAULT_PARALLEL_FILES;
            this.GlossaryFileName = "";
            this.GlossaryContent = null;
            this.FileEncodings = new Dictionary<string, string>();
            this.TaskId = "";
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Nome del lavoro di traduzione
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Modalità della revisione AI
        /// </summary>
        public TranslationReviewMode ReviewMode { get; set; }

        /// <summary>
        /// Modello di ogni fase
        /// </summary>
        public TranslationPhaseModels Models { get; set; }

        /// <summary>
        /// Livello di ragionamento di ogni fase
        /// </summary>
        public TranslationPhaseModels ReasoningEfforts { get; set; }

        /// <summary>
        /// File tradotti in parallelo
        /// </summary>
        public int MaxParallelFiles { get; set; }

        /// <summary>
        /// Nome del glossario caricato, vuoto senza caricamento
        /// </summary>
        public string GlossaryFileName { get; set; }

        /// <summary>
        /// Byte del glossario caricato, null senza caricamento
        /// </summary>
        public byte[] GlossaryContent { get; set; }

        /// <summary>
        /// Codifica scelta per un sottotitolo che non è UTF-8, per percorso
        /// </summary>
        public Dictionary<string, string> FileEncodings { get; set; }

        /// <summary>
        /// Lavoro di traduzione creato dal giro, vuoto finché il lavoro non nasce
        /// </summary>
        public string TaskId { get; set; }

        #endregion
    }
}
