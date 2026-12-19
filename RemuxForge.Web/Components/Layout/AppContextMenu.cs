using Microsoft.JSInterop;
using Radzen.Blazor;
using System;
using System.Threading.Tasks;

namespace RemuxForge.Web.Components.Layout
{
    /// <summary>
    /// Menu contestuale dell'app: quando il circuito si chiude con un menu aperto, il browser non c'è più e il popup non va chiuso
    /// </summary>
    public class AppContextMenu : RadzenContextMenu, IAsyncDisposable
    {
        #region Metodi pubblici

        /// <summary>
        /// Rilascia il menu; a circuito disconnesso la chiusura del popup nel browser si salta
        /// </summary>
        /// <returns>Task del rilascio</returns>
        public new async ValueTask DisposeAsync()
        {
            try
            {
                await base.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
            }
        }

        #endregion
    }
}
