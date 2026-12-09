using RemuxForge.Core.Audio;
using RemuxForge.Core.Configuration;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
            this.Externals = new List<ProjectExternal>();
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
        /// Ingressi di tracce esterne: file o cartelle di sottotitoli e audio sfusi, abbinati agli episodi come le Lang e mai sincronizzati
        /// </summary>
        public List<ProjectExternal> Externals { get; set; }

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
        /// Aggiunge un ingresso di tracce esterne senza file
        /// </summary>
        /// <returns>Ingresso aggiunto</returns>
        public ProjectExternal AddExternal()
        {
            ProjectExternal external = new ProjectExternal { Id = Guid.NewGuid().ToString("N") };
            this.Externals.Add(external);
            return external;
        }

        /// <summary>
        /// Toglie una Lang o un ingresso di tracce esterne con i suoi abbinamenti, le sue righe, i suoi stati, i suoi pezzi e il lavoro a
        /// mano; i capitoli che venivano da lei tornano al Source
        /// </summary>
        /// <param name="inputId">Lang o ingresso di tracce esterne</param>
        /// <returns>True se l'input c'era</returns>
        public bool RemoveInput(string inputId)
        {
            if (this.Langs.RemoveAll(lang => lang.Id == inputId) + this.Externals.RemoveAll(external => external.Id == inputId) == 0)
                return false;

            foreach (ProjectElement element in this.Elements)
            {
                element.Matches.RemoveAll(match => match.LangId == inputId);
                element.States.RemoveAll(state => state.InputId == inputId);
                element.StatesBeforeExclusion.RemoveAll(state => state.InputId == inputId);
                element.Pieces.RemoveAll(piece => piece.InputId == inputId);
                element.ManualWork.RemoveAll(work => work.LangId == inputId);
            }
            this.Rows.RemoveAll(row => row.InputId == inputId);
            if (this.ChaptersInputId == inputId)
                this.ChaptersInputId = SOURCE_INPUT_ID;
            return true;
        }

        /// <summary>
        /// Allinea la tabella del risultato all'inventario: il video Source in testa e, in fondo, una riga per ogni gruppo che non ne ha
        /// ancora una, tenuta se il gruppo è del Source o di tracce esterne; nome e flag partono da quelli d'origine. La lingua di un gruppo
        /// di tracce esterne senza lingua viene dal nome del file, come nome.ita.srt. Le righe esistenti restano come sono.
        /// Senza un inventario completo di almeno un episodio incluso la tabella non cambia
        /// </summary>
        /// <param name="inventory">Inventario degli episodi inclusi</param>
        public void SyncRows(ProjectInventory inventory)
        {
            if (inventory == null || !inventory.Complete || inventory.EpisodeCount == 0)
                return;

            if (!this.Rows.Exists(row => row.Kind == ProjectRowKind.Video))
            {
                TrackInfo video = inventory.SourceVideo;
                this.Rows.Insert(0, new ProjectResultRow
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Kind = ProjectRowKind.Video,
                    Kept = true,
                    Name = video?.Name ?? "",
                    Default = video?.DefaultTrack ?? false,
                    Forced = video?.ForcedTrack ?? false
                });
            }
            foreach (ProjectTrackGroup group in inventory.Groups)
            {
                if (this.RowOf(group.InputId, group.Group.Key) != null)
                    continue;
                bool external = this.IsExternal(group.InputId);
                string language = "";
                if (external && (string.IsNullOrEmpty(group.Group.Language) || group.Group.Language == "und"))
                {
                    string file = this.Elements.Find(element => element.Id == group.Group.Members[0].PairKey)?.MatchOf(group.InputId)?.LangPath ?? "";
                    string stem = Path.GetFileNameWithoutExtension(file);
                    if (LanguageValidator.TryNormalizeToIso6392(Path.GetExtension(stem).TrimStart('.'), out string named))
                        language = named;
                }
                this.Rows.Add(new ProjectResultRow
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Kind = ProjectRowKind.Group,
                    InputId = group.InputId,
                    GroupKey = group.Group.Key,
                    Kept = group.InputId == SOURCE_INPUT_ID || external,
                    Language = language,
                    Name = group.Group.Title ?? "",
                    Default = group.Group.DefaultTrack,
                    Forced = group.Group.ForcedTrack
                });
            }
        }

        /// <summary>
        /// Toglie dalla tabella del risultato le righe dei gruppi che non sono più in nessun episodio del Project, incluso o escluso, con i
        /// loro tradotti; se il gruppo torna, entra come riga nuova. Senza le tracce lette di tutti i file degli episodi la tabella non
        /// cambia
        /// </summary>
        /// <param name="reading">Tracce appena lette dei file di tutti gli episodi</param>
        public void RemoveVanishedRows(ProjectTrackReading reading)
        {
            if (this.Elements.Count == 0 || !ProjectTrackReading.FilesOf(this.Elements).TrueForAll(reading.Files.ContainsKey))
                return;

            HashSet<(string InputId, string GroupKey)> present = new HashSet<(string InputId, string GroupKey)>();
            foreach (ProjectElement element in this.Elements)
            {
                foreach (TrackInfo track in reading.Files[element.SourcePath].Tracks)
                    present.Add((SOURCE_INPUT_ID, RemuxConfigurationPreviewService.CreateGroupKey(RemuxTrackSide.Source, track)));
                foreach (ProjectLangMatch match in element.Matches.Where(item => item.LangPath.Length > 0))
                {
                    foreach (TrackInfo track in reading.Files[match.LangPath].Tracks)
                        present.Add((match.LangId, RemuxConfigurationPreviewService.CreateGroupKey(RemuxTrackSide.Lang, track)));
                }
            }
            HashSet<string> vanished = this.Rows.Where(row => row.Kind == ProjectRowKind.Group && !present.Contains((row.InputId, row.GroupKey))).Select(row => row.Id)
                .ToHashSet(StringComparer.Ordinal);
            this.Rows.RemoveAll(row => vanished.Contains(row.Id) || (row.Kind == ProjectRowKind.Translation && vanished.Contains(row.TranslatedRowId)));
        }

        /// <summary>
        /// Riga di un gruppo di tracce
        /// </summary>
        /// <param name="inputId">Input del gruppo</param>
        /// <param name="groupKey">Chiave del gruppo</param>
        /// <returns>Riga, null se il gruppo non ne ha</returns>
        public ProjectResultRow RowOf(string inputId, string groupKey)
        {
            return this.Rows.Find(row => row.Kind == ProjectRowKind.Group && row.InputId == inputId && row.GroupKey == groupKey);
        }

        /// <summary>
        /// Porta una riga al posto di un'altra; il video resta primo
        /// </summary>
        /// <param name="rowId">Riga da spostare</param>
        /// <param name="targetRowId">Riga di cui prende il posto</param>
        /// <returns>True se la riga si è spostata</returns>
        public bool MoveRow(string rowId, string targetRowId)
        {
            int from = this.Rows.FindIndex(row => row.Id == rowId);
            int to = this.Rows.FindIndex(row => row.Id == targetRowId);
            if (from < 0 || to < 0 || from == to || this.Rows[from].Kind == ProjectRowKind.Video || this.Rows[to].Kind == ProjectRowKind.Video)
                return false;

            ProjectResultRow moved = this.Rows[from];
            this.Rows.RemoveAt(from);
            this.Rows.Insert(to, moved);
            return true;
        }

        /// <summary>
        /// Lavori di traduzione che le righe «traduci» usano
        /// </summary>
        /// <returns>Identificativi dei lavori</returns>
        public HashSet<string> TranslationTaskIds()
        {
            return this.Rows.Where(row => row.Translation != null && row.Translation.TaskId.Length > 0).Select(row => row.Translation.TaskId).ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>
        /// Riga del tradotto di un gruppo
        /// </summary>
        /// <param name="rowId">Riga del gruppo tradotto</param>
        /// <returns>Riga del tradotto, null se il gruppo non si traduce</returns>
        public ProjectResultRow TranslationOf(string rowId)
        {
            return this.Rows.Find(row => row.Kind == ProjectRowKind.Translation && row.TranslatedRowId == rowId);
        }

        /// <summary>
        /// «Traduci» di un gruppo di sottotitoli: con una lingua d'arrivo il tradotto è una riga propria subito sotto il gruppo, con la sua
        /// lingua, il suo nome, i suoi flag e il suo pannello Traduzione; senza lingua la riga del tradotto sparisce. Una lingua d'arrivo
        /// diversa toglie il glossario caricato nel pannello
        /// </summary>
        /// <param name="rowId">Riga del gruppo</param>
        /// <param name="language">Lingua d'arrivo, vuota per non tradurre</param>
        public void SetTranslation(string rowId, string language)
        {
            ProjectResultRow origin = this.Rows.Find(row => row.Id == rowId && row.Kind == ProjectRowKind.Group);
            if (origin == null)
                return;

            ProjectResultRow translated = this.TranslationOf(rowId);
            if (string.IsNullOrEmpty(language))
            {
                if (translated != null)
                    this.Rows.Remove(translated);
                return;
            }
            if (translated != null)
            {
                // Il glossario caricato vale per le lingue con cui è stato caricato: con un'altra lingua d'arrivo lo rigenera l'analisi
                if (translated.Language != language)
                {
                    translated.Translation.Glossary = null;
                    translated.Translation.GlossaryContent = null;
                }
                translated.Language = language;
                return;
            }
            this.Rows.Insert(this.Rows.IndexOf(origin) + 1, new ProjectResultRow
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = ProjectRowKind.Translation,
                InputId = origin.InputId,
                TranslatedRowId = rowId,
                Language = language,
                Translation = new ProjectTranslation(),
                Kept = true
            });
        }

        /// <summary>
        /// True se l'audio di una riga va convertito per forza: è audio tenuto di una Lang la cui sincronizzazione lo rielabora
        /// </summary>
        /// <param name="row">Riga</param>
        /// <param name="group">Gruppo della riga</param>
        /// <returns>True se «converti» è obbligatorio</returns>
        public bool IsConversionRequired(ProjectResultRow row, ProjectTrackGroup group)
        {
            ProjectLang lang = this.Langs.Find(item => item.Id == row.InputId);
            return row.Kept && lang != null && group != null && group.Group.Type == "audio" && lang.RequiresAudioConversion();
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
        /// Nome della Lang con il suo numero e la lingua letta, per esempio «Lang 1 · ita»
        /// </summary>
        /// <param name="lang">Lang</param>
        /// <returns>Nome della Lang</returns>
        public string LangLabel(ProjectLang lang)
        {
            string name = AppText.F("web.toolbox.project.lang", this.Langs.IndexOf(lang) + 1);
            return string.IsNullOrEmpty(lang.Language) ? name : name + " · " + lang.Language;
        }

        /// <summary>
        /// Nome di un ingresso di tracce esterne con il suo numero, per esempio «Esterne 1»
        /// </summary>
        /// <param name="external">Ingresso di tracce esterne</param>
        /// <returns>Nome dell'ingresso</returns>
        public string ExternalLabel(ProjectExternal external)
        {
            return AppText.F("web.toolbox.project.external", this.Externals.IndexOf(external) + 1);
        }

        /// <summary>
        /// Nome di un input: «Source», il nome della Lang o dell'ingresso di tracce esterne
        /// </summary>
        /// <param name="inputId">Input</param>
        /// <returns>Nome dell'input, vuoto per un input tolto</returns>
        public string InputLabel(string inputId)
        {
            if (inputId == SOURCE_INPUT_ID)
                return "Source";
            ProjectLang lang = this.Langs.Find(item => item.Id == inputId);
            if (lang != null)
                return this.LangLabel(lang);
            ProjectExternal external = this.Externals.Find(item => item.Id == inputId);
            return external != null ? this.ExternalLabel(external) : "";
        }

        /// <summary>
        /// True se l'input è un ingresso di tracce esterne
        /// </summary>
        /// <param name="inputId">Input</param>
        /// <returns>True per un ingresso di tracce esterne</returns>
        public bool IsExternal(string inputId)
        {
            return this.Externals.Exists(external => external.Id == inputId);
        }

        /// <summary>
        /// True se l'episodio ha il file in ogni Lang e in ogni ingresso di tracce esterne da cui non è stato escluso
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>True se l'episodio è abbinato</returns>
        public bool IsMatched(ProjectElement element)
        {
            return this.Langs.TrueForAll(lang => element.MatchOf(lang.Id) is { LangPath.Length: > 0 }) &&
                this.Externals.TrueForAll(external => element.MatchOf(external.Id) is { LangPath.Length: > 0 } or { Excluded: true });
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
    /// Ingresso di tracce esterne del Project: file o cartella di sottotitoli e audio sfusi
    /// </summary>
    public class ProjectExternal
    {
        #region Costanti

        /// <summary>
        /// Estensioni delle tracce sfuse che mkvmerge legge: sottotitoli di testo e PGS, audio elementari e contenitori solo audio
        /// </summary>
        public static readonly string[] Extensions =
        {
            ".srt", ".ass", ".ssa", ".sup",
            ".ac3", ".eac3", ".eb3", ".ec3", ".aac", ".m4a", ".caf", ".mlp", ".thd", ".truehd", ".dts", ".dtshd", ".dtsma", ".flac", ".mp2", ".mp3",
            ".mka", ".ogg", ".opus", ".tta", ".wav", ".wv", ".weba"
        };

        #endregion

        #region Proprietà

        /// <summary>
        /// Identificativo dell'ingresso, stabile per abbinamenti, righe, stati e pezzi
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// File o cartella delle tracce
        /// </summary>
        public string Path { get; set; } = "";

        #endregion
    }

    /// <summary>
    /// Lang del Project: file o cartella e impostazioni dei suoi pannelli di Preparazione
    /// </summary>
    public class ProjectLang : IRemuxLangSettings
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

        #region Metodi pubblici

        /// <summary>
        /// True se la sincronizzazione rielabora l'audio della Lang: Deep Analysis, correzione della velocità o riempimento dal Source
        /// </summary>
        /// <returns>True se l'audio della Lang va convertito</returns>
        public bool RequiresAudioConversion()
        {
            return this.MuxKind == RemuxMuxKind.DeepAnalysis || this.SpeedCorrectionMode != Options.SPEED_CORRECTION_OFF || IRemuxLangSettings.HasSourceFill(this);
        }

        /// <summary>
        /// Cambia il tipo di sincronizzazione e toglie i campi che il nuovo tipo non usa
        /// </summary>
        /// <param name="kind">Tipo di sincronizzazione</param>
        public void SetMuxKind(RemuxMuxKind kind)
        {
            this.MuxKind = kind;
            IRemuxLangSettings.ResetIncompatibleSynchronization(this, kind != RemuxMuxKind.Simple);
        }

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
            this.Delay = 0;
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
        /// Input che fornisce la traccia: il Source, una Lang o un ingresso di tracce esterne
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
        /// Lingua d'arrivo di un tradotto; per un gruppo di tracce esterne la lingua scelta, vuota per quella del gruppo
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

        /// <summary>
        /// Delay in millisecondi di un gruppo di tracce esterne, uguale in tutti gli episodi
        /// </summary>
        public int Delay { get; set; }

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
            this.Glossary = null;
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
        /// Glossario caricato: nome del file e voci lette, null senza caricamento
        /// </summary>
        public ImportedGlossaryInfo Glossary { get; set; }

        /// <summary>
        /// Byte del glossario caricato, null senza caricamento
        /// </summary>
        public byte[] GlossaryContent { get; set; }

        /// <summary>
        /// Codifica scelta per il sottotitolo di un episodio che non è UTF-8, per episodio
        /// </summary>
        public Dictionary<string, string> FileEncodings { get; set; }

        /// <summary>
        /// Lavoro di traduzione creato dal giro, vuoto finché il lavoro non nasce
        /// </summary>
        public string TaskId { get; set; }

        #endregion
    }
}
