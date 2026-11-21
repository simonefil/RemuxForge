using System;
using System.Collections.Generic;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Step di un Project: quelli di una corsia e quelli in fondo, eseguiti una volta sul risultato
    /// </summary>
    public enum ProjectStepKind
    {
        /// <summary>Estrazione dei sottotitoli</summary>
        Extraction,

        /// <summary>Traduzione AI</summary>
        Translation,

        /// <summary>Remux della corsia</summary>
        Remux,

        /// <summary>Metadati da TVDB/TMDB</summary>
        Catalog,

        /// <summary>Metadati da preset</summary>
        Preset,

        /// <summary>Rinomina</summary>
        Rename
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
    /// Fase del remux in cui è il giro
    /// </summary>
    public enum ProjectRunPhase
    {
        /// <summary>Analisi</summary>
        Analysis,

        /// <summary>Mux, dopo il passaggio della fermata</summary>
        Mux
    }

    /// <summary>
    /// Project: file di partenza caricati una volta, corsie di step in catena e step in fondo fino al file finale
    /// </summary>
    public class Project
    {
        #region Costanti

        /// <summary>
        /// Versione del formato di project.json
        /// </summary>
        public const int SCHEMA_VERSION = 1;

        /// <summary>
        /// Identificativo della corsia Source
        /// </summary>
        public const string SOURCE_LANE_ID = "source";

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
            this.SourcePath = "";
            this.Recursive = true;
            this.MatchPattern = @"S(\d+)E(\d+)";
            this.DestinationFolder = "";
            this.SourceLane = new ProjectLane { Id = SOURCE_LANE_ID };
            this.Lanes = new List<ProjectLane>();
            this.Elements = new List<ProjectElement>();
            this.FinalSteps = new List<ProjectFinalStep>();
            this.AutoRemux = false;
            this.AutoTranslation = false;
            this.RunState = ProjectRunState.NotStarted;
            this.RunPhase = ProjectRunPhase.Analysis;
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
        /// Cartella o file Source
        /// </summary>
        public string SourcePath { get; set; }

        /// <summary>
        /// Cerca i file anche nelle sottocartelle
        /// </summary>
        public bool Recursive { get; set; }

        /// <summary>
        /// Espressione che ricava l'episodio dal nome dei file
        /// </summary>
        public string MatchPattern { get; set; }

        /// <summary>
        /// Cartella dove nascono i file finali
        /// </summary>
        public string DestinationFolder { get; set; }

        /// <summary>
        /// Corsia Source: estrazioni e traduzioni dal Source, che entrano nel primo remux; senza corsie Lang ha il remux del solo Source
        /// </summary>
        public ProjectLane SourceLane { get; set; }

        /// <summary>
        /// Corsie Lang nell'ordine della catena
        /// </summary>
        public List<ProjectLane> Lanes { get; set; }

        /// <summary>
        /// Episodi letti dalla cartella Source, nell'ordine dell'elenco
        /// </summary>
        public List<ProjectElement> Elements { get; set; }

        /// <summary>
        /// Step in fondo nell'ordine di esecuzione, ciascuno con il suo interruttore
        /// </summary>
        public List<ProjectFinalStep> FinalSteps { get; set; }

        /// <summary>
        /// Dopo l'analisi del remux prosegue al mux senza fermarsi, se nessuna analisi è in errore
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
        /// Fase del remux in cui è il giro: alla riapertura un giro che era al mux prosegue al mux
        /// </summary>
        public ProjectRunPhase RunPhase { get; set; }

        /// <summary>
        /// Abbinamento al catalogo, null finché non è configurato
        /// </summary>
        public ProjectCatalogMatch Catalog { get; set; }

        /// <summary>
        /// Preset dei metadati, null finché non è configurato
        /// </summary>
        public ProjectPresetConfiguration Preset { get; set; }

        /// <summary>
        /// Pila di rinomina, null finché non è configurata
        /// </summary>
        public ProjectRenameConfiguration Rename { get; set; }

        #endregion
    }

    /// <summary>
    /// Corsia Lang: la cartella dei file da unire al Source e gli step che lavorano su quei file
    /// </summary>
    public class ProjectLane
    {
        #region Proprietà

        /// <summary>
        /// Identificativo della corsia, stabile anche se la corsia cambia posto
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Cartella o file Lang
        /// </summary>
        public string LangPath { get; set; } = "";

        /// <summary>
        /// Lingua dell'audio letta dai file della corsia, vuota prima della lettura delle tracce
        /// </summary>
        public string Language { get; set; } = "";

        /// <summary>
        /// Configurazione del remux salvata dalla card, null finché non è configurato
        /// </summary>
        public ProjectRemuxConfiguration Remux { get; set; }

        /// <summary>
        /// Estrazioni salvate dalla card, nell'ordine in cui girano
        /// </summary>
        public List<ProjectExtractionConfiguration> Extractions { get; set; } = new List<ProjectExtractionConfiguration>();

        /// <summary>
        /// Traduzioni salvate dalla card, ciascuna con il suo lavoro
        /// </summary>
        public List<ProjectTranslationConfiguration> Translations { get; set; } = new List<ProjectTranslationConfiguration>();

        #endregion
    }

    /// <summary>
    /// Step in fondo con il suo interruttore
    /// </summary>
    public class ProjectFinalStep
    {
        #region Proprietà

        /// <summary>
        /// Step
        /// </summary>
        public ProjectStepKind Kind { get; set; }

        /// <summary>
        /// Step acceso
        /// </summary>
        public bool Enabled { get; set; }

        #endregion
    }
}
