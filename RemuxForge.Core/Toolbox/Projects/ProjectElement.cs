using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Passo del giro di un episodio
    /// </summary>
    public enum ProjectStepKind
    {
        /// <summary>Estrazione del sottotitolo di una riga da tradurre</summary>
        Extraction,

        /// <summary>Traduzione di una riga</summary>
        Translation,

        /// <summary>Sincronizzazione di una Lang</summary>
        Synchronization,

        /// <summary>Scrittura dei pezzi di un input</summary>
        Pieces,

        /// <summary>Mux del file finale</summary>
        Assembly,

        /// <summary>Rifinitura Catalogo</summary>
        Catalog,

        /// <summary>Rifinitura Preset Metadata</summary>
        Preset,

        /// <summary>Rifinitura Rinomina</summary>
        Rename
    }

    /// <summary>
    /// Stato di un episodio in un passo
    /// </summary>
    public enum ProjectStepStatus
    {
        /// <summary>In attesa</summary>
        Pending,

        /// <summary>In corso</summary>
        Running,

        /// <summary>Analizzato, in attesa del passo successivo</summary>
        Analyzed,

        /// <summary>Fatto</summary>
        Done,

        /// <summary>Fatto con avvisi</summary>
        DoneWithWarnings,

        /// <summary>Attende l'utente, con il motivo</summary>
        WaitingForUser,

        /// <summary>In errore, con il motivo</summary>
        Error,

        /// <summary>Escluso dall'utente</summary>
        Excluded,

        /// <summary>Da rifare per una modifica a monte</summary>
        Superseded
    }

    /// <summary>
    /// Tipo di pezzo di un episodio
    /// </summary>
    public enum ProjectPieceKind
    {
        /// <summary>Audio e sottotitoli scelti di una Lang, allineati al Source</summary>
        LangMedia,

        /// <summary>Capitoli di una Lang allineati al Source</summary>
        Chapters,

        /// <summary>Audio convertito di una riga del Source o di una Lang di tracce sfuse</summary>
        SourceAudio,

        /// <summary>Sottotitolo estratto da tradurre di una riga</summary>
        Extracted,

        /// <summary>Sottotitolo tradotto di una riga</summary>
        Translated,

        /// <summary>File finale nella destinazione</summary>
        Result
    }

    /// <summary>
    /// Validità di un pezzo
    /// </summary>
    public enum ProjectPieceState
    {
        /// <summary>Valido</summary>
        Valid,

        /// <summary>Da rifare per una modifica a monte</summary>
        Superseded
    }

    /// <summary>
    /// Episodio del Project: identificativo proprio, abbinamento per Lang, pezzi prodotti, stato di ogni passo e lavoro a mano
    /// </summary>
    public class ProjectElement
    {
        #region Proprietà

        /// <summary>
        /// Identificativo dell'elemento, stabile fra le riletture dei file
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Episodio ricavato dal pattern, o nome del file Source quando il pattern non trova nulla
        /// </summary>
        public string EpisodeId { get; set; } = "";

        /// <summary>
        /// Video Source
        /// </summary>
        public string SourcePath { get; set; } = "";

        /// <summary>
        /// Episodio incluso nel Project
        /// </summary>
        public bool Included { get; set; }

        /// <summary>
        /// File abbinato di ogni Lang
        /// </summary>
        public List<ProjectLangMatch> Matches { get; set; } = new List<ProjectLangMatch>();

        /// <summary>
        /// Altri file Source con lo stesso episodio: il pattern non li distingue e nessuna Lang li abbina
        /// </summary>
        public List<string> SameEpisodeSources { get; set; } = new List<string>();

        /// <summary>
        /// Pezzi prodotti dai passi
        /// </summary>
        public List<ProjectPiece> Pieces { get; set; } = new List<ProjectPiece>();

        /// <summary>
        /// Stato dell'episodio nei passi
        /// </summary>
        public List<ProjectStepState> States { get; set; } = new List<ProjectStepState>();

        /// <summary>
        /// Stato dei passi al momento dell'esclusione, rimesso quando l'episodio torna nel giro
        /// </summary>
        public List<ProjectStepState> StatesBeforeExclusion { get; set; } = new List<ProjectStepState>();

        /// <summary>
        /// Lavoro fatto a mano sulla sincronizzazione di ogni Lang
        /// </summary>
        public List<ProjectRemuxWork> ManualWork { get; set; } = new List<ProjectRemuxWork>();

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Abbinamento dell'episodio con una Lang
        /// </summary>
        /// <param name="langId">Lang</param>
        /// <returns>Abbinamento, null se l'input non è mai stato abbinato</returns>
        public ProjectLangMatch MatchOf(string langId)
        {
            return this.Matches.Find(match => match.LangId == langId);
        }

        /// <summary>
        /// Stato dell'episodio in un passo di un input o di una sua riga, se il giro lo ha già toccato
        /// </summary>
        /// <param name="step">Passo</param>
        /// <param name="inputId">Input del passo</param>
        /// <param name="rowId">Riga del passo, vuota per i passi dell'input intero</param>
        /// <returns>Stato, null per un passo mai toccato</returns>
        public ProjectStepState FindState(ProjectStepKind step, string inputId, string rowId = "")
        {
            return this.States.Find(item => item.Step == step && item.InputId == inputId && item.RowId == rowId);
        }

        /// <summary>
        /// Stato dell'episodio in un passo di un input o di una sua riga; un passo mai toccato nasce in attesa
        /// </summary>
        /// <param name="step">Passo</param>
        /// <param name="inputId">Input del passo</param>
        /// <param name="rowId">Riga del passo, vuota per i passi dell'input intero</param>
        /// <returns>Stato</returns>
        public ProjectStepState StateOf(ProjectStepKind step, string inputId, string rowId = "")
        {
            ProjectStepState state = this.FindState(step, inputId, rowId);
            if (state == null)
            {
                state = new ProjectStepState { Step = step, InputId = inputId, RowId = rowId, Status = ProjectStepStatus.Pending, UpdatedAt = DateTimeOffset.Now };
                this.States.Add(state);
            }
            return state;
        }

        /// <summary>
        /// Cambia lo stato dell'episodio in un passo di un input o di una sua riga
        /// </summary>
        /// <param name="step">Passo</param>
        /// <param name="inputId">Input del passo</param>
        /// <param name="status">Stato</param>
        /// <param name="reason">Motivo di un'attesa o di un errore</param>
        /// <param name="rowId">Riga del passo, vuota per i passi dell'input intero</param>
        public void SetState(ProjectStepKind step, string inputId, ProjectStepStatus status, ProjectReason reason, string rowId = "")
        {
            this.StateOf(step, inputId, rowId).Change(status, reason);
        }

        #endregion
    }

    /// <summary>
    /// File di una Lang abbinato a un episodio
    /// </summary>
    public class ProjectLangMatch
    {
        #region Proprietà

        /// <summary>
        /// Lang
        /// </summary>
        public string LangId { get; set; } = "";

        /// <summary>
        /// File abbinato, vuoto senza abbinamento
        /// </summary>
        public string LangPath { get; set; } = "";

        /// <summary>
        /// Abbinamento scelto dall'utente: una rilettura dei file lo conserva finché il file esiste
        /// </summary>
        public bool Manual { get; set; }

        /// <summary>
        /// Episodio escluso dalla Lang di tracce sfuse: prosegue senza quelle tracce finché non gli si abbina a mano un file
        /// </summary>
        public bool Excluded { get; set; }

        /// <summary>
        /// File della Lang con lo stesso episodio quando sono più d'uno: un conflitto, l'abbinamento si sceglie a mano fra loro
        /// </summary>
        public List<string> Candidates { get; set; } = new List<string>();

        #endregion
    }

    /// <summary>
    /// Pezzo di un episodio scritto da un passo nella cartella di lavoro, o file finale
    /// </summary>
    public class ProjectPiece
    {
        #region Proprietà

        /// <summary>
        /// Tipo di pezzo
        /// </summary>
        public ProjectPieceKind Kind { get; set; }

        /// <summary>
        /// Input del pezzo: il Source o una Lang
        /// </summary>
        public string InputId { get; set; } = "";

        /// <summary>
        /// Riga della tabella del pezzo, vuota per i pezzi di una Lang intera e per il file finale
        /// </summary>
        public string RowId { get; set; } = "";

        /// <summary>
        /// Percorso del file
        /// </summary>
        public string Path { get; set; } = "";

        /// <summary>
        /// Dimensione in byte al momento della scrittura
        /// </summary>
        public long Size { get; set; }

        /// <summary>
        /// Ultima modifica del file al momento della scrittura
        /// </summary>
        public DateTimeOffset ModifiedAt { get; set; }

        /// <summary>
        /// Codifica di un sottotitolo di testo, vuota se non nota
        /// </summary>
        public string Encoding { get; set; } = "";

        /// <summary>
        /// Impronta SHA-256 del contenuto di un sottotitolo estratto, vuota per gli altri pezzi
        /// </summary>
        public string Sha256 { get; set; } = "";

        /// <summary>
        /// Validità
        /// </summary>
        public ProjectPieceState State { get; set; }

        /// <summary>
        /// Origine di ogni traccia del file audio e sottotitoli di una Lang, per posizione: l'indice è l'ID della traccia nel pezzo
        /// </summary>
        public List<ProjectPieceTrack> Tracks { get; set; } = new List<ProjectPieceTrack>();

        #endregion
    }

    /// <summary>
    /// Origine di una traccia del file audio e sottotitoli di una Lang: una traccia del file Lang oppure il tradotto di una riga
    /// «traduci»
    /// </summary>
    public class ProjectPieceTrack
    {
        #region Proprietà

        /// <summary>
        /// ID della traccia nel file Lang, -1 per il tradotto
        /// </summary>
        public int TrackId { get; set; }

        /// <summary>
        /// Riga «traduci» del tradotto, vuota per una traccia del file Lang
        /// </summary>
        public string RowId { get; set; } = "";

        #endregion
    }

    /// <summary>
    /// Stato di un episodio in un passo
    /// </summary>
    public class ProjectStepState
    {
        #region Metodi pubblici

        /// <summary>
        /// Changes status and reason of the step
        /// </summary>
        /// <param name="status">Status</param>
        /// <param name="reason">Reason of a wait or an error</param>
        public void Change(ProjectStepStatus status, ProjectReason reason)
        {
            this.Status = status;
            this.Reason = reason.Text;
            this.ReasonKey = reason.Key;
            this.ReasonArgs = reason.Args.ToList();
            this.UpdatedAt = DateTimeOffset.Now;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Passo
        /// </summary>
        public ProjectStepKind Step { get; set; }

        /// <summary>
        /// Input del passo: il Source o una Lang, vuoto per Assemblaggio e rifiniture
        /// </summary>
        public string InputId { get; set; } = "";

        /// <summary>
        /// Riga della tabella del passo, vuota per i passi di un input intero, per Assemblaggio e rifiniture
        /// </summary>
        public string RowId { get; set; } = "";

        /// <summary>
        /// Stato
        /// </summary>
        public ProjectStepStatus Status { get; set; }

        /// <summary>
        /// Message of a tool or an error that a wait or an error came with, empty with a text resource
        /// </summary>
        public string Reason { get; set; } = "";

        /// <summary>
        /// Text resource of the reason of a wait or an error, empty with a message
        /// </summary>
        public string ReasonKey { get; set; } = "";

        /// <summary>
        /// Arguments of the text resource of the reason
        /// </summary>
        public List<string> ReasonArgs { get; set; } = new List<string>();

        /// <summary>
        /// Reason of a wait or an error, shown in the language of the moment
        /// </summary>
        [JsonIgnore]
        public ProjectReason Cause
        {
            get { return new ProjectReason(this.ReasonKey, this.ReasonArgs, this.Reason); }
        }

        /// <summary>
        /// Impronta degli ingressi con cui il passo è stato fatto, vuota prima
        /// </summary>
        public string Fingerprint { get; set; } = "";

        /// <summary>
        /// Ultimo cambio di stato
        /// </summary>
        public DateTimeOffset UpdatedAt { get; set; }

        #endregion
    }

    /// <summary>
    /// Lavoro fatto a mano sulla sincronizzazione di un episodio con una Lang: ritardi e mappa corretta con le durate che l'editor ha letto
    /// </summary>
    public class ProjectRemuxWork
    {
        #region Proprietà

        /// <summary>
        /// Lang
        /// </summary>
        public string LangId { get; set; } = "";

        /// <summary>
        /// File Lang della coppia su cui il lavoro è stato fatto
        /// </summary>
        public string LangPath { get; set; } = "";

        /// <summary>
        /// Ritardo manuale dell'audio in ms
        /// </summary>
        public int ManualAudioDelayMs { get; set; }

        /// <summary>
        /// Ritardo manuale dei sottotitoli in ms
        /// </summary>
        public int ManualSubDelayMs { get; set; }

        /// <summary>
        /// Mappa corretta a mano, null se l'episodio usa quella dell'analisi
        /// </summary>
        public EditMap ManualMap { get; set; }

        /// <summary>
        /// Durata del Source letta dall'editor quando la mappa è stata corretta
        /// </summary>
        public double SourceDurationMs { get; set; }

        /// <summary>
        /// Durata della Lang letta dall'editor quando la mappa è stata corretta
        /// </summary>
        public double LanguageDurationMs { get; set; }

        /// <summary>
        /// Durata dell'ultimo fotogramma del Source letta dall'editor
        /// </summary>
        public double SourceTailToleranceMs { get; set; }

        #endregion
    }
}
