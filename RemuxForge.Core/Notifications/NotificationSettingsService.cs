using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;

namespace RemuxForge.Core.Notifications
{
    /// <summary>
    /// Impostazioni delle notifiche Apprise: file privato nella cartella di configurazione, tenuto in memoria dopo la prima lettura
    /// </summary>
    public class NotificationSettingsService : PrivateSettingsService<NotificationSettings>
    {
        #region Costanti

        /// <summary>
        /// Nome del file delle impostazioni
        /// </summary>
        public const string FILE_NAME = "notification-settings.json";

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="configFolder">Cartella configurazione RemuxForge</param>
        public NotificationSettingsService(string configFolder) : base(configFolder, FILE_NAME, "notifications.settingsLoadError")
        {
        }

        #endregion

        #region Metodi protetti

        /// <summary>
        /// Ripulisce URL e credenziali e tiene solo le coppie lavoro × esito esistenti, una volta ciascuna
        /// </summary>
        /// <param name="settings">Impostazioni da normalizzare</param>
        /// <returns>Le stesse impostazioni</returns>
        protected override NotificationSettings Normalize(NotificationSettings settings)
        {
            List<NotificationEvent> events = settings.Events != null ? settings.Events : new List<NotificationEvent>();

            settings.AppriseUrl = settings.AppriseUrl != null ? settings.AppriseUrl.Trim() : "";
            settings.AuthUsername = settings.AuthUsername != null ? settings.AuthUsername.Trim() : "";
            settings.AuthPassword = settings.AuthPassword != null ? settings.AuthPassword : "";
            settings.Events = new List<NotificationEvent>();
            foreach (NotificationEvent item in events)
            {
                if (item != null && Enum.IsDefined(item.Job) && Enum.IsDefined(item.Outcome))
                    settings.Select(item.Job, item.Outcome, true);
            }

            return settings;
        }

        #endregion
    }
}
