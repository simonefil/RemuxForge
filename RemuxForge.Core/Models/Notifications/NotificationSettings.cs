using RemuxForge.Core.Infrastructure;
using System;
using System.Collections.Generic;

namespace RemuxForge.Core.Models
{
    /// <summary>
    /// Lavoro che manda le notifiche
    /// </summary>
    public enum NotificationJob
    {
        /// <summary>Analisi del Remux</summary>
        RemuxAnalysis,

        /// <summary>Mux del Remux</summary>
        RemuxMerge,

        /// <summary>Traduzione AI dei sottotitoli</summary>
        Translation,

        /// <summary>Giro del Progetto</summary>
        Project
    }

    /// <summary>
    /// Esito di un lavoro che si può notificare
    /// </summary>
    public enum NotificationOutcome
    {
        /// <summary>Lavoro finito</summary>
        Finished,

        /// <summary>Lavoro finito con errori o fermato da un errore</summary>
        Errors,

        /// <summary>Lavoro fermo finché l'utente non interviene</summary>
        ActionRequired
    }

    /// <summary>
    /// Coppia lavoro × esito da notificare
    /// </summary>
    public class NotificationEvent
    {
        #region Proprietà

        /// <summary>
        /// Lavoro
        /// </summary>
        public NotificationJob Job { get; set; }

        /// <summary>
        /// Esito
        /// </summary>
        public NotificationOutcome Outcome { get; set; }

        #endregion
    }

    /// <summary>
    /// Contenuto del file privato delle impostazioni delle notifiche Apprise
    /// </summary>
    public class NotificationSettings : IPrivateSettings<NotificationSettings>
    {
        #region Costruttore

        /// <summary>
        /// Costruttore: notifiche spente, con tutti gli eventi spuntati
        /// </summary>
        public NotificationSettings()
        {
            this.Enabled = false;
            this.AppriseUrl = "";
            this.AuthUsername = "";
            this.AuthPassword = "";
            this.Events = new List<NotificationEvent>();
            foreach (NotificationJob job in Jobs)
            {
                foreach (NotificationOutcome outcome in Outcomes)
                {
                    if (IsApplicable(job, outcome))
                        this.Events.Add(new NotificationEvent { Job = job, Outcome = outcome });
                }
            }
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Lavori che mandano le notifiche, nell'ordine in cui si mostrano
        /// </summary>
        public static IReadOnlyList<NotificationJob> Jobs { get; } = Enum.GetValues<NotificationJob>();

        /// <summary>
        /// Esiti che si possono notificare, nell'ordine in cui si mostrano
        /// </summary>
        public static IReadOnlyList<NotificationOutcome> Outcomes { get; } = Enum.GetValues<NotificationOutcome>();

        /// <summary>
        /// True per mandare le notifiche
        /// </summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// URL Apprise API con la chiave della configurazione, es. http://apprise:8000/notify/remuxforge
        /// </summary>
        public string AppriseUrl { get; set; }

        /// <summary>
        /// Utente della Basic Auth del server Apprise
        /// </summary>
        public string AuthUsername { get; set; }

        /// <summary>
        /// Password della Basic Auth del server Apprise
        /// </summary>
        public string AuthPassword { get; set; }

        /// <summary>
        /// Coppie lavoro × esito da notificare
        /// </summary>
        public List<NotificationEvent> Events { get; set; }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Indica se un lavoro può avere un esito: il mux del Remux non attende mai l'utente
        /// </summary>
        /// <param name="job">Lavoro</param>
        /// <param name="outcome">Esito</param>
        /// <returns>True se la coppia esiste</returns>
        public static bool IsApplicable(NotificationJob job, NotificationOutcome outcome)
        {
            return !(job == NotificationJob.RemuxMerge && outcome == NotificationOutcome.ActionRequired);
        }

        /// <summary>
        /// Indica se la coppia lavoro × esito è spuntata
        /// </summary>
        /// <param name="job">Lavoro</param>
        /// <param name="outcome">Esito</param>
        /// <returns>True se va notificata</returns>
        public bool IsSelected(NotificationJob job, NotificationOutcome outcome)
        {
            return this.Events.Exists(item => item.Job == job && item.Outcome == outcome);
        }

        /// <summary>
        /// Spunta o toglie la coppia lavoro × esito
        /// </summary>
        /// <param name="job">Lavoro</param>
        /// <param name="outcome">Esito</param>
        /// <param name="selected">True per spuntarla</param>
        public void Select(NotificationJob job, NotificationOutcome outcome, bool selected)
        {
            this.Events.RemoveAll(item => item.Job == job && item.Outcome == outcome);
            if (selected && IsApplicable(job, outcome))
                this.Events.Add(new NotificationEvent { Job = job, Outcome = outcome });
        }

        /// <summary>
        /// Crea una copia
        /// </summary>
        /// <returns>Copia delle impostazioni</returns>
        public NotificationSettings Clone()
        {
            NotificationSettings copy = new NotificationSettings();
            copy.Enabled = this.Enabled;
            copy.AppriseUrl = this.AppriseUrl;
            copy.AuthUsername = this.AuthUsername;
            copy.AuthPassword = this.AuthPassword;
            copy.Events = new List<NotificationEvent>();
            foreach (NotificationEvent item in this.Events)
                copy.Events.Add(new NotificationEvent { Job = item.Job, Outcome = item.Outcome });
            return copy;
        }

        #endregion
    }
}
