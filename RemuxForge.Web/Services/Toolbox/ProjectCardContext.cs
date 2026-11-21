using RemuxForge.Core.Localization;
using RemuxForge.Core.Toolbox.Projects;
using System;
using System.Threading.Tasks;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Modo in cui un Project apre una card
    /// </summary>
    public enum ProjectCardMode
    {
        /// <summary>Configura uno step: la card salva la sua configurazione nel Project</summary>
        Configure,

        /// <summary>Lavora su un episodio del Project</summary>
        Episode
    }

    /// <summary>
    /// Card aperta da un Project: per quale Project, in quale modo, per quale step ed episodio
    /// </summary>
    public sealed class ProjectCardSession
    {
        #region Proprietà

        /// <summary>
        /// Project che ha aperto la card
        /// </summary>
        public string ProjectId { get; init; } = "";

        /// <summary>
        /// Nome del Project per le briciole
        /// </summary>
        public string ProjectName { get; init; } = "";

        /// <summary>
        /// Card aperta
        /// </summary>
        public string CardId { get; init; } = "";

        /// <summary>
        /// Modo dell'apertura
        /// </summary>
        public ProjectCardMode Mode { get; init; }

        /// <summary>
        /// Corsia dello step, vuota per gli step in fondo
        /// </summary>
        public string LaneId { get; init; } = "";

        /// <summary>
        /// Step configurato o su cui si lavora
        /// </summary>
        public ProjectStepKind Step { get; init; }

        /// <summary>
        /// Estrazione o traduzione della corsia, vuoto per una nuova e per gli altri step; il primo salvataggio di una nuova la riempie,
        /// così i salvataggi seguenti cambiano lo stesso step
        /// </summary>
        public string StepId { get; set; } = "";

        /// <summary>
        /// Episodio, vuoto in configurazione
        /// </summary>
        public string ElementId { get; init; } = "";

        /// <summary>
        /// Codice dell'episodio per il log, vuoto in configurazione
        /// </summary>
        public string ElementLabel { get; init; } = "";

        #endregion
    }

    /// <summary>
    /// Contesto comune delle card aperte da un Project nella sessione: lo leggono la dashboard per le briciole e le card per i loro
    /// comandi. Il ritorno al Project è dalle briciole
    /// </summary>
    public sealed class ProjectCardContext
    {
        #region Eventi

        /// <summary>
        /// Una pagina del Project chiede alla dashboard di aprire una card
        /// </summary>
        public event Action<ProjectCardSession> OpenRequested;

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Apre una card da un Project: registra il contesto e chiede alla dashboard di mostrarla
        /// </summary>
        /// <param name="session">Card da aprire</param>
        public void Open(ProjectCardSession session)
        {
            this.Current = session;
            this.OpenRequested?.Invoke(session);
        }

        /// <summary>
        /// Chiude il contesto: la card torna a lavorare da sola
        /// </summary>
        public void Close()
        {
            this.Current = null;
        }

        /// <summary>
        /// Contesto della card indicata, null se la card non è aperta da un Project
        /// </summary>
        /// <param name="cardId">Card</param>
        /// <returns>Card aperta dal Project, o null</returns>
        public ProjectCardSession For(string cardId)
        {
            ProjectCardSession session = this.Current;
            return session != null && string.Equals(session.CardId, cardId, StringComparison.Ordinal) ? session : null;
        }

        /// <summary>
        /// Comando «Salva nel Project» che prende il posto di quello che avvia o conferma la card
        /// </summary>
        /// <param name="disabled">True se il salvataggio non è possibile</param>
        /// <param name="save">Salvataggio della configurazione</param>
        /// <returns>Comando per menu, barra e tastiera</returns>
        public static UiCommandDefinition CreateSaveCommand(bool disabled, Func<Task> save)
        {
            return new UiCommandDefinition(AppText.T("web.toolbox.project.saveToProject"), "F10", "save", UiCommandPlacement.Menu | UiCommandPlacement.Toolbar,
                UiCommandMenuSection.Actions, disabled, null)
            {
                AsyncCallback = save,
                ToolbarOrder = 12
            };
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Card aperta da un Project, null se nessuna
        /// </summary>
        public ProjectCardSession Current { get; private set; }

        #endregion
    }
}
