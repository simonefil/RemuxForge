using RemuxForge.Core.Models;
using System;

namespace RemuxForge.Core.MediaCatalog
{
    /// <summary>
    /// Indirizzo della pagina di un titolo sul sito di un catalogo, scritto dall'utente al posto della ricerca
    /// </summary>
    public static class MediaCatalogUrl
    {
        #region Metodi pubblici

        /// <summary>
        /// Riconosce il catalogo dal dominio dell'indirizzo; senza schema vale https
        /// </summary>
        /// <param name="text">Indirizzo scritto</param>
        /// <param name="provider">Catalogo del dominio</param>
        /// <param name="url">Indirizzo letto</param>
        /// <returns>True se il dominio è di TheTVDB o di TMDB</returns>
        public static bool TryParse(string text, out MediaCatalogProvider provider, out Uri url)
        {
            string value = (text ?? "").Trim();
            provider = MediaCatalogProvider.Tvdb;
            url = null;
            if (value.Length > 0 && !value.Contains("://", StringComparison.Ordinal))
                value = "https://" + value;
            if (!Uri.TryCreate(value, UriKind.Absolute, out Uri parsed) || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
                return false;

            string host = parsed.Host.ToLowerInvariant();
            if (host == "thetvdb.com" || host.EndsWith(".thetvdb.com", StringComparison.Ordinal))
                provider = MediaCatalogProvider.Tvdb;
            else if (host == "themoviedb.org" || host.EndsWith(".themoviedb.org", StringComparison.Ordinal))
                provider = MediaCatalogProvider.Tmdb;
            else
                return false;

            url = parsed;
            return true;
        }

        /// <summary>
        /// Sezione e nome del titolo, i primi due segmenti del percorso: per esempio series e frieren-beyond-journeys-end
        /// </summary>
        /// <param name="url">Indirizzo</param>
        /// <returns>Sezione in minuscolo e nome, vuoti se il percorso è più corto</returns>
        public static (string Section, string Name) TitleSegments(Uri url)
        {
            string[] segments = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return segments.Length < 2 ? ("", "") : (segments[0].ToLowerInvariant(), Uri.UnescapeDataString(segments[1]));
        }

        #endregion
    }
}
