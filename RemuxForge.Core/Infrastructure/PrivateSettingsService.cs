using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using System;
using System.IO;
using System.Text.Json;

namespace RemuxForge.Core.Infrastructure
{
    /// <summary>
    /// Base dei servizi di impostazioni in un file privato della cartella di configurazione, tenute in memoria dopo la prima lettura
    /// </summary>
    /// <typeparam name="T">Tipo delle impostazioni</typeparam>
    public abstract class PrivateSettingsService<T> where T : class, IPrivateSettings<T>, new()
    {
        #region Variabili di classe

        /// <summary>
        /// File delle impostazioni
        /// </summary>
        private readonly PrivateJsonFile<T> _file;

        /// <summary>
        /// Nome del file, per il messaggio di errore
        /// </summary>
        private readonly string _fileName;

        /// <summary>
        /// Chiave del messaggio di file illeggibile, con il nome del file e l'errore
        /// </summary>
        private readonly string _loadErrorKey;

        /// <summary>
        /// Serializza lettura e scrittura
        /// </summary>
        private readonly object _fileLock;

        /// <summary>
        /// Impostazioni correnti, null finché non lette
        /// </summary>
        private T _current;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="configFolder">Cartella configurazione RemuxForge</param>
        /// <param name="fileName">Nome del file delle impostazioni</param>
        /// <param name="loadErrorKey">Chiave del messaggio di file illeggibile</param>
        protected PrivateSettingsService(string configFolder, string fileName, string loadErrorKey)
        {
            this._file = new PrivateJsonFile<T>(configFolder, fileName);
            this._fileName = fileName;
            this._loadErrorKey = loadErrorKey;
            this._fileLock = new object();
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Restituisce una copia delle impostazioni correnti, leggendo il file al primo uso; un file illeggibile vale come assente
        /// </summary>
        /// <returns>Impostazioni</returns>
        public T Load()
        {
            lock (this._fileLock)
            {
                if (this._current == null)
                {
                    T read = null;
                    try
                    {
                        read = this._file.Read();
                    }
                    catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
                    {
                        ConsoleHelper.Write(LogSection.Config, LogLevel.Warning, AppText.F(this._loadErrorKey, this._fileName, ex.Message));
                    }

                    // Senza file valgono le impostazioni nuove
                    this._current = this.Normalize(read != null ? read : new T());
                }

                return this._current.Clone();
            }
        }

        /// <summary>
        /// Salva le impostazioni con scrittura atomica e le rende correnti
        /// </summary>
        /// <param name="settings">Impostazioni da salvare</param>
        public void Save(T settings)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));

            T normalized = this.Normalize(settings.Clone());

            lock (this._fileLock)
            {
                this._file.Write(normalized);
                this._current = normalized;
            }
        }

        #endregion

        #region Metodi protetti

        /// <summary>
        /// Ripulisce i valori letti dal file o da salvare
        /// </summary>
        /// <param name="settings">Impostazioni da normalizzare</param>
        /// <returns>Le stesse impostazioni</returns>
        protected abstract T Normalize(T settings);

        #endregion
    }
}
