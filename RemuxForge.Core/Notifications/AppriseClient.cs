using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Models;
using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RemuxForge.Core.Notifications
{
    /// <summary>
    /// Tipo Apprise della notifica, dall'esito del lavoro
    /// </summary>
    public enum AppriseNotificationType
    {
        /// <summary>Lavoro finito</summary>
        Success,

        /// <summary>Lavoro che attende l'utente</summary>
        Warning,

        /// <summary>Lavoro con errori</summary>
        Failure
    }

    /// <summary>
    /// Client di Apprise API: manda una notifica alla configurazione salvata sotto la chiave dell'URL
    /// </summary>
    public class AppriseClient : IDisposable
    {
        #region Costanti

        /// <summary>
        /// Tempo massimo di una richiesta: Apprise risponde dopo aver consegnato a tutti i servizi
        /// </summary>
        private static readonly TimeSpan REQUEST_TIMEOUT = TimeSpan.FromSeconds(60);

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Client HTTP di proprietà del servizio
        /// </summary>
        private readonly HttpClient _httpClient;

        #endregion

        #region Costruttore

        /// <summary>
        /// Prepara il client HTTP con lo User-Agent di RemuxForge
        /// </summary>
        public AppriseClient()
        {
            string version = Utils.GetVersion();
            int metadata = version.IndexOf('+');

            this._httpClient = new HttpClient();
            this._httpClient.Timeout = REQUEST_TIMEOUT;
            this._httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RemuxForge", metadata >= 0 ? version.Substring(0, metadata) : version));
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Manda una notifica con POST all'URL Apprise così come è scritto, con la Basic Auth se utente e password sono valorizzati;
        /// non solleva eccezioni di rete
        /// </summary>
        /// <param name="settings">Impostazioni con URL e credenziali</param>
        /// <param name="title">Titolo</param>
        /// <param name="body">Corpo</param>
        /// <param name="type">Tipo Apprise</param>
        /// <param name="cancellationToken">Token di annullamento</param>
        /// <returns>Esito con il codice HTTP o l'errore di rete</returns>
        public async Task<AppriseSendResult> SendAsync(NotificationSettings settings, string title, string body, AppriseNotificationType type, CancellationToken cancellationToken)
        {
            if (!Uri.TryCreate(settings.AppriseUrl, UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return AppriseSendResult.InvalidUrl();

            JsonObject payload = new JsonObject();
            payload["title"] = title;
            payload["body"] = body;
            payload["type"] = type.ToString().ToLowerInvariant();
            payload["format"] = "text";

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, uri);
            request.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
            if (settings.AuthUsername.Length > 0 && settings.AuthPassword.Length > 0)
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.AuthUsername + ":" + settings.AuthPassword)));

            try
            {
                using HttpResponseMessage response = await this._httpClient.SendAsync(request, cancellationToken);
                return AppriseSendResult.Response((int)response.StatusCode);
            }
            catch (HttpRequestException ex)
            {
                return AppriseSendResult.NetworkError(ex.HttpRequestError.ToString(), ex.Message);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Il tempo massimo scaduto arriva come annullamento senza che il chiamante l'abbia chiesto
                return AppriseSendResult.NetworkError("Timeout", ex.Message);
            }
        }

        /// <summary>
        /// Libera il client HTTP
        /// </summary>
        public void Dispose()
        {
            this._httpClient.Dispose();
        }

        #endregion
    }
}
