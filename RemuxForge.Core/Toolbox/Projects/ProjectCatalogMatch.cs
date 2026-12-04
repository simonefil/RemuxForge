using RemuxForge.Core.MediaCatalog;
using RemuxForge.Core.Models;
using System.Collections.Generic;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Abbinamento del Project a un titolo del catalogo, salvato con i dati già caricati: il giro non rifà la ricerca. Le righe sono
    /// legate agli episodi del Project, i percorsi si mettono solo al momento dell'uso
    /// </summary>
    public class ProjectCatalogMatch
    {
        #region Proprietà

        /// <summary>
        /// Catalogo
        /// </summary>
        public MediaCatalogProvider Provider { get; set; }

        /// <summary>
        /// Lingua dei testi
        /// </summary>
        public string Language { get; set; } = "";

        /// <summary>
        /// Serie abbinata, null per un film
        /// </summary>
        public MediaCatalogSeries Series { get; set; }

        /// <summary>
        /// Film abbinato, null per una serie
        /// </summary>
        public MediaCatalogMovie Movie { get; set; }

        /// <summary>
        /// Stagioni scelte
        /// </summary>
        public List<int> Seasons { get; set; } = new List<int>();

        /// <summary>
        /// Episodi scelti e completati, nell'ordine dell'abbinamento
        /// </summary>
        public List<MediaCatalogEpisode> Episodes { get; set; } = new List<MediaCatalogEpisode>();

        /// <summary>
        /// Righe dell'abbinamento della serie
        /// </summary>
        public List<ProjectCatalogRow> Rows { get; set; } = new List<ProjectCatalogRow>();

        /// <summary>
        /// Episodio del Project abbinato al film
        /// </summary>
        public string MovieElementId { get; set; } = "";

        /// <summary>
        /// Modello del titolo del segmento
        /// </summary>
        public string TitleTemplate { get; set; } = "";

        #endregion
    }

    /// <summary>
    /// Riga dell'abbinamento: un episodio del Project e gli episodi del catalogo che riceve
    /// </summary>
    public class ProjectCatalogRow
    {
        #region Proprietà

        /// <summary>
        /// Episodio del Project, vuoto per episodi del catalogo senza file
        /// </summary>
        public string ElementId { get; set; } = "";

        /// <summary>
        /// Indici degli episodi del catalogo nell'elenco salvato
        /// </summary>
        public List<int> Episodes { get; set; } = new List<int>();

        #endregion
    }
}
