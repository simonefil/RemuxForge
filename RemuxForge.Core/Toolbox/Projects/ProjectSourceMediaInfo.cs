using RemuxForge.Core.Configuration;
using RemuxForge.Core.Metadata;
using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Dati tecnici dei file Source letti con MediaInfo, come li legge la rinomina vera, tenuti in memoria finché il file non cambia
    /// dimensione o data e finché resta lo stesso MediaInfo. La lettura avviene in background, un file alla volta; anche un file che
    /// MediaInfo non legge resta in memoria con il motivo
    /// </summary>
    public sealed class ProjectSourceMediaInfo
    {
        #region Variabili di classe

        /// <summary>
        /// Letture fatte, per percorso: dimensione e data del file letto, MediaInfo usato, dati tecnici o motivo dell'errore
        /// </summary>
        private readonly Dictionary<string, (long Length, long Ticks, string Tool, MkvMetadataFileInfo Info, string Error)> _read;

        /// <summary>
        /// Letture in corso, per percorso
        /// </summary>
        private readonly Dictionary<string, Task> _reading;

        /// <summary>
        /// Sincronizza letture fatte e in corso
        /// </summary>
        private readonly object _lock;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore privato singleton
        /// </summary>
        private ProjectSourceMediaInfo()
        {
            this._read = new Dictionary<string, (long, long, string, MkvMetadataFileInfo, string)>(StringComparer.Ordinal);
            this._reading = new Dictionary<string, Task>(StringComparer.Ordinal);
            this._lock = new object();
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Dati tecnici di un file Source già letto così com'è ora
        /// </summary>
        /// <param name="path">File Source</param>
        /// <param name="info">Dati tecnici, null se MediaInfo non lo ha letto</param>
        /// <param name="error">Motivo per cui MediaInfo non lo ha letto, vuoto se letto</param>
        /// <returns>True se il file è già stato letto dopo l'ultima modifica, con il MediaInfo delle impostazioni</returns>
        public bool TryGet(string path, out MkvMetadataFileInfo info, out string error)
        {
            FileInfo file = new FileInfo(path);
            info = null;
            error = "";
            lock (this._lock)
            {
                if (!this._read.TryGetValue(path, out (long Length, long Ticks, string Tool, MkvMetadataFileInfo Info, string Error) read) ||
                    read.Length != (file.Exists ? file.Length : -1) || read.Ticks != file.LastWriteTimeUtc.Ticks ||
                    read.Tool != AppSettingsService.Instance.Settings.Tools.MediaInfoPath)
                    return false;
                info = read.Info;
                error = read.Error;
                return true;
            }
        }

        /// <summary>
        /// Legge in background i file Source non ancora letti così come sono ora; un file già in lettura non si rilegge
        /// </summary>
        /// <param name="paths">File Source</param>
        /// <returns>Lettura che finisce quando tutti i file sono letti</returns>
        public Task ReadAsync(IEnumerable<string> paths)
        {
            lock (this._lock)
            {
                List<string> unread = paths.Distinct(StringComparer.Ordinal).Where(path => !this._reading.ContainsKey(path) && !this.TryGet(path, out _, out _)).ToList();
                List<Task> tasks = paths.Where(this._reading.ContainsKey).Select(path => this._reading[path]).ToList();
                if (unread.Count > 0)
                {
                    Task batch = Task.Run(() =>
                    {
                        string tool = AppSettingsService.Instance.Settings.Tools.MediaInfoPath;
                        MetadataMediaInfoReader reader = new MetadataMediaInfoReader(tool);
                        foreach (string path in unread)
                        {
                            MkvMetadataFileInfo info = null;
                            string error = "";
                            long length = -1;
                            long ticks = 0;
                            try
                            {
                                FileInfo file = new FileInfo(path);
                                length = file.Exists ? file.Length : -1;
                                ticks = file.LastWriteTimeUtc.Ticks;
                                info = reader.ReadFile(path);
                            }
                            catch (Exception ex)
                            {
                                // Ogni errore resta con il file, come nella lettura della card Rinomina: la lettura non si ripete finché il file
                                // o MediaInfo non cambiano
                                error = ex.Message;
                            }
                            finally
                            {
                                lock (this._lock)
                                {
                                    this._read[path] = (length, ticks, tool, info, error);
                                    this._reading.Remove(path);
                                }
                            }
                        }
                    });
                    foreach (string path in unread)
                        this._reading[path] = batch;
                    tasks.Add(batch);
                }

                return Task.WhenAll(tasks.Distinct());
            }
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Istanza singleton, comune a tutti i pannelli
        /// </summary>
        public static ProjectSourceMediaInfo Instance { get; } = new ProjectSourceMediaInfo();

        #endregion
    }
}
