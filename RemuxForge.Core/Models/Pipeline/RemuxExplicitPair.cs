using System;
using System.Collections.Generic;

namespace RemuxForge.Core.Models
{
    /// <summary>
    /// Coppia Source/Lang scelta da chi pilota il remux: con l'elenco nelle opzioni lo scanner non abbina per pattern e restituisce
    /// solo queste coppie
    /// </summary>
    public sealed class RemuxExplicitPair
    {
        #region Metodi pubblici

        /// <summary>
        /// Copia della coppia
        /// </summary>
        /// <returns>Coppia con gli stessi valori</returns>
        public RemuxExplicitPair Clone()
        {
            return new RemuxExplicitPair { SourceFilePath = this.SourceFilePath, LangFilePath = this.LangFilePath, EpisodeId = this.EpisodeId };
        }

        /// <summary>
        /// Confronta due elenchi per valore, nell'ordine: due elenchi assenti sono uguali, uno assente e uno presente no
        /// </summary>
        /// <param name="left">Primo elenco</param>
        /// <param name="right">Secondo elenco</param>
        /// <returns>True se gli elenchi hanno le stesse coppie nello stesso ordine</returns>
        public static bool SameLists(IReadOnlyList<RemuxExplicitPair> left, IReadOnlyList<RemuxExplicitPair> right)
        {
            if (left == null || right == null)
                return left == null && right == null;
            if (left.Count != right.Count)
                return false;

            for (int i = 0; i < left.Count; i++)
            {
                if (!string.Equals(left[i].SourceFilePath, right[i].SourceFilePath, StringComparison.Ordinal) ||
                    !string.Equals(left[i].LangFilePath, right[i].LangFilePath, StringComparison.Ordinal) ||
                    !string.Equals(left[i].EpisodeId, right[i].EpisodeId, StringComparison.Ordinal))
                    return false;
            }

            return true;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// File Source della coppia
        /// </summary>
        public string SourceFilePath { get; set; } = "";

        /// <summary>
        /// File Lang della coppia, vuoto per un Source rimasto senza abbinamento
        /// </summary>
        public string LangFilePath { get; set; } = "";

        /// <summary>
        /// Identificativo dell'episodio, vuoto per usare il nome del file Source
        /// </summary>
        public string EpisodeId { get; set; } = "";

        #endregion
    }
}
