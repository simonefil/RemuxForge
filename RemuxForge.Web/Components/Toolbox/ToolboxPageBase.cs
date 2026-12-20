using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Radzen;
using RemuxForge.Web.Services;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace RemuxForge.Web.Components.Toolbox
{
    /// <summary>
    /// Base delle pagine dei tool aperte dalle card: la pagina disegna il workspace e fornisce i suoi comandi, mentre header, menu,
    /// toolbar, log, avanzamento e tastiera restano della dashboard
    /// </summary>
    public abstract class ToolboxPageBase : ComponentBase
    {
        #region Costanti

        /// <summary>
        /// Posizione dei toast delle pagine: in basso a destra, sopra il log, per non coprire uscita e risultati. Le parole lunghe
        /// come i percorsi vanno a capo per restare nel toast
        /// </summary>
        private const string TOAST_STYLE = "position: fixed; inset-block-start: auto; inset-block-end: 9rem; inset-inline-end: 1rem; margin: 0; overflow-wrap: anywhere";

        #endregion

        #region Servizi iniettati

        /// <summary>
        /// Servizio dei dialog, per il browser dei file
        /// </summary>
        [Inject] protected DialogService DialogService { get; set; }

        /// <summary>
        /// Servizio dei toast
        /// </summary>
        [Inject] protected NotificationService NotificationService { get; set; }

        #endregion

        #region Parametri

        /// <summary>
        /// Modulo JS interop della dashboard, per i dialog
        /// </summary>
        [Parameter] public IJSObjectReference JsModule { get; set; }

        /// <summary>
        /// Avvisa la dashboard che i comandi della pagina vanno ridisegnati
        /// </summary>
        [Parameter] public EventCallback OnStateChanged { get; set; }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Comandi della pagina per menu, toolbar e tastiera
        /// </summary>
        /// <param name="busy">True se una card sta eseguendo un'operazione</param>
        /// <returns>Comandi del tool, senza quelli comuni della dashboard</returns>
        public abstract IReadOnlyList<UiCommandDefinition> BuildUiCommands(bool busy);

        /// <summary>
        /// Chiude l'elemento aperto nella pagina e torna al suo elenco
        /// </summary>
        public virtual void CloseDetail()
        {
        }

        #endregion

        #region Metodi protected

        /// <summary>
        /// Al primo disegno la dashboard conosce la pagina e ridisegna menu e toolbar con i suoi comandi
        /// </summary>
        /// <param name="firstRender">True al primo disegno</param>
        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (firstRender)
                await this.OnStateChanged.InvokeAsync();
        }

        /// <summary>
        /// Toast in basso a destra, sopra il log: un esito riuscito resta meno degli altri
        /// </summary>
        /// <param name="severity">Gravità</param>
        /// <param name="summary">Titolo</param>
        /// <param name="detail">Testo</param>
        protected void Notify(NotificationSeverity severity, string summary, string detail)
        {
            Toast(this.NotificationService, severity, summary, detail);
        }

        /// <summary>
        /// Toast nella posizione delle pagine dei tool, anche dai componenti che la pagina ospita
        /// </summary>
        /// <param name="notificationService">Servizio delle notifiche</param>
        /// <param name="severity">Esito</param>
        /// <param name="summary">Titolo</param>
        /// <param name="detail">Dettaglio</param>
        public static void Toast(NotificationService notificationService, NotificationSeverity severity, string summary, string detail)
        {
            notificationService.Notify(new NotificationMessage
            {
                Severity = severity,
                Summary = summary,
                Detail = detail,
                Duration = severity == NotificationSeverity.Success ? 6000 : 8000,
                Style = TOAST_STYLE
            });
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Nome dell'elemento aperto nella pagina, mostrato nelle briciole dopo la card; vuoto con l'elenco
        /// </summary>
        public virtual string DetailTitle
        {
            get { return ""; }
        }

        #endregion
    }
}
