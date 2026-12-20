using System;

namespace RemuxForge.Core.Infrastructure
{
    /// <summary>
    /// Progress che consegna i valori nell'ordine in cui arrivano, nel thread di chi li riporta, senza passare dal contesto di
    /// sincronizzazione: quando chi riporta ha finito, nessun valore arriva più
    /// </summary>
    /// <typeparam name="T">Valore dell'avanzamento</typeparam>
    public sealed class SynchronousProgress<T> : IProgress<T>
    {
        #region Variabili di classe

        /// <summary>
        /// Destinatario dei valori
        /// </summary>
        private readonly Action<T> _handler;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="handler">Destinatario dei valori</param>
        public SynchronousProgress(Action<T> handler)
        {
            this._handler = handler;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Consegna subito il valore
        /// </summary>
        /// <param name="value">Valore</param>
        public void Report(T value)
        {
            this._handler(value);
        }

        #endregion
    }
}
