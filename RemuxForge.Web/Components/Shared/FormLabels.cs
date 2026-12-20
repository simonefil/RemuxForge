using RemuxForge.Core.Localization;

namespace RemuxForge.Web.Components.Shared
{
    /// <summary>
    /// Testo delle etichette dei campi: con i due punti nelle card, senza nelle pagine che mettono le etichette in una colonna, come il Project
    /// </summary>
    public static class FormLabels
    {
        #region Costanti

        /// <summary>
        /// Nome del valore a cascata che toglie i due punti alle etichette
        /// </summary>
        public const string PLAIN = "FormLabelsPlain";

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Testo di un'etichetta
        /// </summary>
        /// <param name="key">Chiave del testo</param>
        /// <param name="plain">True per toglierle i due punti finali</param>
        /// <returns>Testo</returns>
        public static string Text(string key, bool plain)
        {
            string text = AppText.T(key);
            return plain ? text.TrimEnd(':') : text;
        }

        #endregion
    }
}
