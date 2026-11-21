using RemuxForge.Core.MediaCatalog;
using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;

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

        /// <summary>
        /// Titolo abbinato con l'anno fra parentesi, se noto
        /// </summary>
        [JsonIgnore]
        public string Title
        {
            get
            {
                string title = this.Movie != null ? this.Movie.Title : this.Series?.Title ?? "";
                int? year = this.Movie != null ? this.Movie.Year : this.Series?.Year;
                return title + (year.HasValue ? " (" + year.Value.ToString(CultureInfo.InvariantCulture) + ")" : "");
            }
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Abbinamento salvabile dall'abbinamento del dialog
        /// </summary>
        /// <param name="match">Abbinamento con i percorsi</param>
        /// <param name="language">Lingua dei testi</param>
        /// <param name="seasons">Stagioni scelte</param>
        /// <param name="episodes">Episodi scelti e completati</param>
        /// <param name="titleTemplate">Modello del titolo</param>
        /// <param name="elementOf">Episodio del Project di un percorso, vuoto se il percorso non è del Project</param>
        /// <returns>Abbinamento salvabile</returns>
        public static ProjectCatalogMatch FromMatch(MediaCatalogMatch match, string language, List<int> seasons, List<MediaCatalogEpisode> episodes,
            string titleTemplate, Func<string, string> elementOf)
        {
            ProjectCatalogMatch result = new ProjectCatalogMatch
            {
                Provider = match.Provider,
                Language = language,
                Series = match.Series,
                Movie = match.Movie,
                TitleTemplate = titleTemplate
            };
            if (match.Movie != null)
            {
                result.MovieElementId = elementOf(match.MovieFile);
                return result;
            }

            result.Seasons = new List<int>(seasons);
            result.Episodes = new List<MediaCatalogEpisode>(episodes);
            foreach (MediaCatalogMatchRow row in match.Rows)
            {
                result.Rows.Add(new ProjectCatalogRow
                {
                    ElementId = row.FilePath.Length > 0 ? elementOf(row.FilePath) : "",
                    Episodes = row.Episodes.Select(episode => episodes.IndexOf(episode)).Where(index => index >= 0).ToList()
                });
            }

            return result;
        }

        /// <summary>
        /// Abbinamento con i percorsi dati agli episodi del Project
        /// </summary>
        /// <param name="pathOf">Percorso di un episodio del Project, vuoto se non c'è più</param>
        /// <returns>Abbinamento per il dialog o per la scrittura</returns>
        public MediaCatalogMatch ToMatch(Func<string, string> pathOf)
        {
            if (this.Movie != null)
                return new MediaCatalogMatch(this.Provider, this.Movie, pathOf(this.MovieElementId));

            List<MediaCatalogMatchRow> rows = new List<MediaCatalogMatchRow>();
            foreach (ProjectCatalogRow row in this.Rows)
            {
                string path = row.ElementId.Length > 0 ? pathOf(row.ElementId) : "";
                List<MediaCatalogEpisode> episodes = this.EpisodesAt(row);
                if (path.Length > 0 || episodes.Count > 0)
                    rows.Add(new MediaCatalogMatchRow(path, episodes));
            }

            return new MediaCatalogMatch(this.Provider, this.Series, rows);
        }

        /// <summary>
        /// Episodi del catalogo abbinati a un episodio del Project
        /// </summary>
        /// <param name="elementId">Episodio del Project</param>
        /// <returns>Episodi, vuoto senza abbinamento o per un film</returns>
        public List<MediaCatalogEpisode> EpisodesOf(string elementId)
        {
            ProjectCatalogRow row = this.Rows.Find(item => item.ElementId == elementId);
            return row != null ? this.EpisodesAt(row) : new List<MediaCatalogEpisode>();
        }

        /// <summary>
        /// True se l'episodio del Project riceve dati dal catalogo
        /// </summary>
        /// <param name="elementId">Episodio del Project</param>
        /// <returns>True se abbinato</returns>
        public bool IsMatched(string elementId)
        {
            return this.Movie != null ? this.MovieElementId == elementId : this.EpisodesOf(elementId).Count > 0;
        }

        /// <summary>
        /// Valori dei segnaposto del metodo Catalogo della rinomina per un episodio del Project
        /// </summary>
        /// <param name="elementId">Episodio del Project</param>
        /// <returns>Valori per nome del segnaposto, null senza abbinamento</returns>
        public Dictionary<string, string> RenameValues(string elementId)
        {
            if (!this.IsMatched(elementId))
                return null;
            return this.Movie != null ? MediaCatalogPlaceholders.FromMovie(this.Movie) : MediaCatalogPlaceholders.FromEpisodes(this.Series, this.EpisodesOf(elementId));
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Episodi di una riga, senza gli indici che non esistono più
        /// </summary>
        /// <param name="row">Riga</param>
        /// <returns>Episodi</returns>
        private List<MediaCatalogEpisode> EpisodesAt(ProjectCatalogRow row)
        {
            return row.Episodes.Where(index => index >= 0 && index < this.Episodes.Count).Select(index => this.Episodes[index]).ToList();
        }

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
