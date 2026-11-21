using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Stato di un episodio in uno step
    /// </summary>
    public enum ProjectStepStatus
    {
        /// <summary>In attesa</summary>
        Pending,

        /// <summary>In corso</summary>
        Running,

        /// <summary>Analizzato, in attesa del passo successivo dello step</summary>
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

        /// <summary>Superato da un artefatto rifatto a monte</summary>
        Superseded
    }

    /// <summary>
    /// Tipo di file di un episodio
    /// </summary>
    public enum ProjectArtifactKind
    {
        /// <summary>Video</summary>
        Video,

        /// <summary>Sottotitolo</summary>
        Subtitle,

        /// <summary>Audio</summary>
        Audio
    }

    /// <summary>
    /// Ruolo di un file nell'episodio
    /// </summary>
    public enum ProjectArtifactRole
    {
        /// <summary>Video Source</summary>
        Source,

        /// <summary>Video Lang di una corsia</summary>
        Lang,

        /// <summary>File finale</summary>
        Result,

        /// <summary>File intermedio fra due step</summary>
        Intermediate
    }

    /// <summary>
    /// Classe di un sottotitolo
    /// </summary>
    public enum ProjectArtifactClass
    {
        /// <summary>Testo</summary>
        Text,

        /// <summary>Immagine</summary>
        Image
    }

    /// <summary>
    /// Video a cui sono allineati i tempi di un file
    /// </summary>
    public enum ProjectTimeBase
    {
        /// <summary>Video Source</summary>
        Source,

        /// <summary>Video Lang della corsia</summary>
        Lang
    }

    /// <summary>
    /// Validità di un artefatto
    /// </summary>
    public enum ProjectArtifactState
    {
        /// <summary>Valido</summary>
        Valid,

        /// <summary>Superato da uno step rifatto</summary>
        Superseded
    }

    /// <summary>
    /// Episodio del Project: identificativo proprio, abbinamento per corsia, file prodotti e stato di ogni step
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
        /// Episodio spuntato: entra negli step
        /// </summary>
        public bool Included { get; set; }

        /// <summary>
        /// File Lang abbinato in ogni corsia
        /// </summary>
        public List<ProjectLaneMatch> Matches { get; set; } = new List<ProjectLaneMatch>();

        /// <summary>
        /// File prodotti dagli step
        /// </summary>
        public List<ProjectArtifact> Artifacts { get; set; } = new List<ProjectArtifact>();

        /// <summary>
        /// Stato dell'episodio negli step
        /// </summary>
        public List<ProjectStepState> States { get; set; } = new List<ProjectStepState>();

        /// <summary>
        /// Stato degli step al momento dell'esclusione, rimesso quando l'episodio torna nel giro
        /// </summary>
        public List<ProjectStepState> StatesBeforeExclusion { get; set; } = new List<ProjectStepState>();

        /// <summary>
        /// Lavoro fatto a mano sul remux di ogni corsia, rimesso alla riapertura del Project
        /// </summary>
        public List<ProjectRemuxWork> RemuxWork { get; set; } = new List<ProjectRemuxWork>();

        #endregion
    }

    /// <summary>
    /// File Lang di un episodio in una corsia
    /// </summary>
    public class ProjectLaneMatch
    {
        #region Proprietà

        /// <summary>
        /// Corsia
        /// </summary>
        public string LaneId { get; set; } = "";

        /// <summary>
        /// File Lang, vuoto senza abbinamento
        /// </summary>
        public string LangPath { get; set; } = "";

        /// <summary>
        /// Abbinamento scelto dall'utente: una rilettura dei file lo conserva finché il file esiste
        /// </summary>
        public bool Manual { get; set; }

        #endregion
    }

    /// <summary>
    /// File di un episodio prodotto o letto da uno step
    /// </summary>
    public class ProjectArtifact
    {
        #region Proprietà

        /// <summary>
        /// Identificativo dell'artefatto
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Tipo di file
        /// </summary>
        public ProjectArtifactKind Kind { get; set; }

        /// <summary>
        /// Ruolo nell'episodio
        /// </summary>
        public ProjectArtifactRole Role { get; set; }

        /// <summary>
        /// Lingua ISO 639-2, vuota se non nota
        /// </summary>
        public string Language { get; set; } = "";

        /// <summary>
        /// Formato del file, come ass, srt, sup, mkv
        /// </summary>
        public string Format { get; set; } = "";

        /// <summary>
        /// Classe di un sottotitolo
        /// </summary>
        public ProjectArtifactClass Class { get; set; }

        /// <summary>
        /// Video a cui sono allineati i tempi
        /// </summary>
        public ProjectTimeBase TimeBase { get; set; }

        /// <summary>
        /// Nome della traccia d'origine
        /// </summary>
        public string TrackName { get; set; } = "";

        /// <summary>
        /// Traccia d'origine predefinita
        /// </summary>
        public bool TrackDefault { get; set; }

        /// <summary>
        /// Traccia d'origine forzata
        /// </summary>
        public bool TrackForced { get; set; }

        /// <summary>
        /// Corsia dello step che l'ha prodotto, vuota per gli step in fondo e per i file di partenza
        /// </summary>
        public string LaneId { get; set; } = "";

        /// <summary>
        /// Estrazione o traduzione della corsia che l'ha prodotto, vuoto per gli altri step
        /// </summary>
        public string StepId { get; set; } = "";

        /// <summary>
        /// Step che l'ha prodotto, null per i file di partenza
        /// </summary>
        public ProjectStepKind? ProducedBy { get; set; }

        /// <summary>
        /// Percorso del file
        /// </summary>
        public string Path { get; set; } = "";

        /// <summary>
        /// Dimensione in byte al momento della registrazione
        /// </summary>
        public long Size { get; set; }

        /// <summary>
        /// Ultima modifica del file al momento della registrazione
        /// </summary>
        public DateTimeOffset ModifiedAt { get; set; }

        /// <summary>
        /// Impronta del contenuto al momento della registrazione
        /// </summary>
        public string Fingerprint { get; set; } = "";

        /// <summary>
        /// Codifica di un sottotitolo di testo scritto da uno step, vuota se non nota
        /// </summary>
        public string Encoding { get; set; } = "";

        /// <summary>
        /// Validità
        /// </summary>
        public ProjectArtifactState State { get; set; }

        #endregion
    }

    /// <summary>
    /// Stato di un episodio in uno step
    /// </summary>
    public class ProjectStepState
    {
        #region Proprietà

        /// <summary>
        /// Corsia dello step, vuota per gli step in fondo
        /// </summary>
        public string LaneId { get; set; } = "";

        /// <summary>
        /// Step
        /// </summary>
        public ProjectStepKind Step { get; set; }

        /// <summary>
        /// Estrazione o traduzione della corsia, vuoto per gli altri step
        /// </summary>
        public string StepId { get; set; } = "";

        /// <summary>
        /// Stato
        /// </summary>
        public ProjectStepStatus Status { get; set; }

        /// <summary>
        /// Motivo di un'attesa o di un errore
        /// </summary>
        public string Reason { get; set; } = "";

        /// <summary>
        /// Ultimo cambio di stato
        /// </summary>
        public DateTimeOffset UpdatedAt { get; set; }

        #endregion
    }

    /// <summary>
    /// Lavoro fatto a mano sul remux di un episodio in una corsia: ritardi e mappa corretta con le durate che l'editor ha letto
    /// </summary>
    public class ProjectRemuxWork
    {
        #region Proprietà

        /// <summary>
        /// Corsia
        /// </summary>
        public string LaneId { get; set; } = "";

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
        /// Durata del Lang letta dall'editor quando la mappa è stata corretta
        /// </summary>
        public double LanguageDurationMs { get; set; }

        /// <summary>
        /// Durata dell'ultimo fotogramma del Source letta dall'editor
        /// </summary>
        public double SourceTailToleranceMs { get; set; }

        #endregion
    }
}
