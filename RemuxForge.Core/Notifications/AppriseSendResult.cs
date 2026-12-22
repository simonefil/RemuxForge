using RemuxForge.Core.Localization;

namespace RemuxForge.Core.Notifications
{
    /// <summary>
    /// Esito di un invio ad Apprise API: codice HTTP della risposta, oppure errore di rete o URL non valida
    /// </summary>
    public class AppriseSendResult
    {
        #region Costanti

        /// <summary>
        /// Unico codice di riuscita di /notify
        /// </summary>
        private const int STATUS_OK = 200;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="statusCode">Codice HTTP, 0 senza risposta</param>
        /// <param name="errorKind">Tipo dell'errore di rete, vuoto con una risposta</param>
        /// <param name="errorMessage">Messaggio dell'errore di rete, vuoto con una risposta</param>
        /// <param name="invalidUrl">True se l'URL Apprise non è un indirizzo http o https</param>
        private AppriseSendResult(int statusCode, string errorKind, string errorMessage, bool invalidUrl)
        {
            this.StatusCode = statusCode;
            this.ErrorKind = errorKind;
            this.ErrorMessage = errorMessage;
            this.IsInvalidUrl = invalidUrl;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Codice HTTP della risposta, 0 senza risposta
        /// </summary>
        public int StatusCode { get; }

        /// <summary>
        /// Tipo dell'errore di rete, senza indirizzi: si può scrivere nel log del server
        /// </summary>
        public string ErrorKind { get; }

        /// <summary>
        /// Messaggio dell'errore di rete, che può contenere l'indirizzo del server
        /// </summary>
        public string ErrorMessage { get; }

        /// <summary>
        /// True se l'URL Apprise non è un indirizzo http o https
        /// </summary>
        public bool IsInvalidUrl { get; }

        /// <summary>
        /// True se Apprise ha consegnato la notifica
        /// </summary>
        public bool Succeeded { get { return this.StatusCode == STATUS_OK; } }

        /// <summary>
        /// Esito per l'utente nella lingua corrente, dal codice HTTP o dall'errore
        /// </summary>
        public string Message
        {
            get
            {
                if (this.IsInvalidUrl)
                    return AppText.T("notifications.result.invalidUrl");
                if (this.StatusCode == 0)
                    return AppText.F("notifications.result.unreachable", this.ErrorMessage);
                return this.StatusCode switch
                {
                    STATUS_OK => AppText.T("notifications.result.sent"),
                    401 or 403 => AppText.T("notifications.result.denied"),
                    404 => AppText.T("notifications.result.keyNotFound"),
                    424 => AppText.T("notifications.result.partial"),
                    400 => AppText.T("notifications.result.badRequest"),
                    _ => AppText.F("notifications.result.unexpected", this.StatusCode)
                };
            }
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Esito con la risposta del server
        /// </summary>
        /// <param name="statusCode">Codice HTTP</param>
        /// <returns>Esito</returns>
        public static AppriseSendResult Response(int statusCode)
        {
            return new AppriseSendResult(statusCode, "", "", false);
        }

        /// <summary>
        /// Esito senza risposta per un errore di rete o il tempo massimo scaduto
        /// </summary>
        /// <param name="errorKind">Tipo dell'errore</param>
        /// <param name="errorMessage">Messaggio dell'errore</param>
        /// <returns>Esito</returns>
        public static AppriseSendResult NetworkError(string errorKind, string errorMessage)
        {
            return new AppriseSendResult(0, errorKind, errorMessage, false);
        }

        /// <summary>
        /// Esito di un'URL Apprise che non è un indirizzo http o https
        /// </summary>
        /// <returns>Esito</returns>
        public static AppriseSendResult InvalidUrl()
        {
            return new AppriseSendResult(0, "InvalidUrl", "", true);
        }

        #endregion
    }
}
