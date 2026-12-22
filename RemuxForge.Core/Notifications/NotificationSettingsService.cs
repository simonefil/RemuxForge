using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace RemuxForge.Core.Notifications
{
    /// <summary>
    /// Impostazioni delle notifiche Apprise: file privato nella cartella di configurazione, tenuto in memoria dopo la prima lettura
    /// </summary>
    public class NotificationSettingsService
    {
        #region Costanti

        /// <summary>
        /// Nome del file delle impostazioni
        /// </summary>
        public const string FILE_NAME = "notification-settings.json";

        #endregion

        #region Variabili di classe

        /// <summary>
        /// File delle impostazioni
        /// </summary>
        private readonly PrivateJsonFile<NotificationSettings> _file;

        /// <summary>
        /// Serializza lettura e scrittura
        /// </summary>
        private readonly object _fileLock;

        /// <summary>
        /// Impostazioni correnti, null finché non lette
        /// </summary>
        private NotificationSettings _current;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="configFolder">Cartella configurazione RemuxForge</param>
        public NotificationSettingsService(string configFolder)
        {
            this._file = new PrivateJsonFile<NotificationSettings>(configFolder, FILE_NAME);
            this._fileLock = new object();
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Restituisce una copia delle impostazioni correnti, leggendo il file al primo uso; un file illeggibile vale come assente
        /// </summary>
        /// <returns>Impostazioni</returns>
        public NotificationSettings Load()
        {
            lock (this._fileLock)
            {
                if (this._current == null)
                {
                    NotificationSettings read = null;
                    try
                    {
                        read = this._file.Read();
                    }
                    catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
                    {
                        ConsoleHelper.Write(LogSection.Config, LogLevel.Warning, AppText.F("notifications.settingsLoadError", FILE_NAME, ex.Message));
                    }

                    // Senza file valgono le impostazioni nuove, con tutti gli eventi spuntati
                    this._current = Normalize(read != null ? read : new NotificationSettings());
                }

                return this._current.Clone();
            }
        }

        /// <summary>
        /// Salva le impostazioni con scrittura atomica e le rende correnti
        /// </summary>
        /// <param name="settings">Impostazioni da salvare</param>
        public void Save(NotificationSettings settings)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));

            NotificationSettings normalized = Normalize(settings.Clone());

            lock (this._fileLock)
            {
                this._file.Write(normalized);
                this._current = normalized;
            }
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Ripulisce URL e credenziali e tiene solo le coppie lavoro × esito esistenti, una volta ciascuna
        /// </summary>
        /// <param name="settings">Impostazioni da normalizzare</param>
        /// <returns>Le stesse impostazioni</returns>
        private static NotificationSettings Normalize(NotificationSettings settings)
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
