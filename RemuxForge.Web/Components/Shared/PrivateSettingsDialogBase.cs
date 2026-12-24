using Microsoft.AspNetCore.Components;
using Radzen;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using System;
using System.IO;

namespace RemuxForge.Web.Components.Shared
{
    /// <summary>
    /// Base dei dialog di impostazioni in un file privato: le legge all'apertura e le salva alla chiusura con Salva
    /// </summary>
    /// <typeparam name="TService">Servizio delle impostazioni</typeparam>
    /// <typeparam name="TSettings">Tipo delle impostazioni</typeparam>
    public abstract class PrivateSettingsDialogBase<TService, TSettings> : AppDialogContentBase
        where TService : PrivateSettingsService<TSettings>
        where TSettings : class, IPrivateSettings<TSettings>, new()
    {
        #region Servizi iniettati

        /// <summary>
        /// Servizio delle impostazioni
        /// </summary>
        [Inject]
        protected TService SettingsService { get; set; }

        /// <summary>
        /// Servizio dei toast
        /// </summary>
        [Inject]
        protected NotificationService NotificationService { get; set; }

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Impostazioni in modifica
        /// </summary>
        protected TSettings _settings;

        #endregion

        #region Ciclo di vita

        /// <summary>
        /// Legge le impostazioni correnti
        /// </summary>
        protected override void OnInitialized()
        {
            this._settings = this.SettingsService.Load();
        }

        #endregion

        #region Metodi protetti

        /// <summary>
        /// Salva le impostazioni e chiude il dialog; se il file non si scrive il dialog resta aperto con l'errore in un toast
        /// </summary>
        /// <param name="savedText">Testo del toast a salvataggio riuscito</param>
        /// <param name="failedText">Titolo del toast a salvataggio fallito</param>
        protected void SaveAndClose(string savedText, string failedText)
        {
            try
            {
                this.SettingsService.Save(this._settings);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                this.NotificationService.Notify(NotificationSeverity.Error, failedText, ex.Message, 8000);
                return;
            }

            this.NotificationService.Notify(NotificationSeverity.Success, savedText, "", 4000);
            this.CloseDialog();
        }

        #endregion
    }
}
