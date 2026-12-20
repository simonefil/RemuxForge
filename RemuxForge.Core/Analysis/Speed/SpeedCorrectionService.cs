using RemuxForge.Core.Models;

namespace RemuxForge.Core.Analysis.Speed
{
    /// <summary>
    /// Fattore di velocità manuale applicato dalla sincronizzazione automatica
    /// </summary>
    public static class SpeedCorrectionService
    {
        #region Metodi pubblici

        /// <summary>
        /// Converte un fattore decimale o frazionario in rapporto positivo normalizzato
        /// </summary>
        public static bool TryParseStretchFactor(string value, out double ratio, out string normalized)
        {
            if (string.IsNullOrEmpty(value != null ? value.Trim() : null))
            {
                ratio = 0.0;
                normalized = "";
                return false;
            }

            return EditMapTimelineHelper.TryParseStretchFactor(value, out ratio, out normalized);
        }

        #endregion
    }
}
