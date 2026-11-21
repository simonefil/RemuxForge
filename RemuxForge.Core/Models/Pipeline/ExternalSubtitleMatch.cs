using System;
using System.Collections.Generic;

namespace RemuxForge.Core.Models
{
    /// <summary>
    /// Abbinamento dei sottotitoli esterni di una cartella agli episodi
    /// </summary>
    public sealed class ExternalSubtitleMatch
    {
        #region Proprietà

        /// <summary>
        /// Sottotitoli per percorso del file Source, in ordine di nome
        /// </summary>
        public Dictionary<string, List<ExternalSubtitle>> BySource { get; } = new Dictionary<string, List<ExternalSubtitle>>(StringComparer.Ordinal);

        /// <summary>
        /// Nomi dei file rimasti senza episodio
        /// </summary>
        public List<string> Unmatched { get; } = new List<string>();

        /// <summary>
        /// Sottotitoli abbinati a un episodio
        /// </summary>
        public int MatchedCount { get; private set; }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Registra un sottotitolo abbinato
        /// </summary>
        /// <param name="sourceFilePath">File Source dell'episodio</param>
        /// <param name="subtitle">Sottotitolo abbinato</param>
        public void Add(string sourceFilePath, ExternalSubtitle subtitle)
        {
            if (!this.BySource.TryGetValue(sourceFilePath, out List<ExternalSubtitle> list))
            {
                list = new List<ExternalSubtitle>();
                this.BySource[sourceFilePath] = list;
            }
            list.Add(subtitle);
            this.MatchedCount++;
        }

        /// <summary>
        /// Sottotitoli di un episodio, in copie indipendenti
        /// </summary>
        /// <param name="sourceFilePath">File Source dell'episodio</param>
        /// <returns>Sottotitoli abbinati, vuota se non ce ne sono</returns>
        public List<ExternalSubtitle> For(string sourceFilePath)
        {
            List<ExternalSubtitle> result = new List<ExternalSubtitle>();
            if (this.BySource.TryGetValue(sourceFilePath, out List<ExternalSubtitle> list))
                foreach (ExternalSubtitle subtitle in list) result.Add(subtitle.Clone());
            return result;
        }

        #endregion
    }
}
