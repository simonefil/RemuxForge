using RemuxForge.Core.Localization;
using RemuxForge.Core.MediaCatalog;
using RemuxForge.Core.Models;
using System.Collections.Generic;
using System.Linq;

namespace RemuxForge.Web.Services
{
    /// <summary>
    /// Stato dell'abbinamento a TVDB / TMDB, tenuto da chi ospita ricerca del titolo, scelta degli episodi e abbinamento dei file: i
    /// componenti lo mostrano e lo cambiano, l'ospite lo ritrova passando da un passo all'altro
    /// </summary>
    public sealed class MediaCatalogMatchState
    {
        #region Metodi pubblici

        /// <summary>
        /// Prende la serie caricata: stagioni fra cui scegliere con gli episodi dichiarati, nessun episodio caricato
        /// </summary>
        /// <param name="series">Serie</param>
        public void SetSeries(MediaCatalogSeries series)
        {
            this.Series = series;
            this.Movie = null;
            this.SeasonOptions = series.Seasons.ConvertAll(season => new KeyValuePair<int, string>(season.Number,
                (season.Number == 0 ? AppText.T("web.mediaCatalogMatch.specials") : AppText.F("web.mediaCatalogMatch.seasonNumber", season.Number))
                + (season.EpisodeCount.HasValue ? " (" + AppText.F("web.mediaCatalogMatch.seasonEpisodes", season.EpisodeCount.Value) + ")" : "")));
            this.Episodes = new List<MediaCatalogEpisode>();
            this.SelectedEpisodes.Clear();
        }

        /// <summary>
        /// Episodi spuntati, nell'ordine dell'elenco
        /// </summary>
        /// <returns>Episodi</returns>
        public List<MediaCatalogEpisode> GetSelectedEpisodes()
        {
            return this.Episodes.Where(this.SelectedEpisodes.Contains).ToList();
        }

        /// <summary>
        /// Lingua dei testi, quella di default del catalogo se il campo è vuoto
        /// </summary>
        /// <param name="settings">Impostazioni del catalogo</param>
        /// <returns>Codice ISO 639-2/T</returns>
        public string GetLanguage(MediaCatalogSettingsService settings)
        {
            return string.IsNullOrEmpty(this.Language) ? settings.Load().DefaultLanguage : this.Language;
        }

        /// <summary>
        /// Episodi come S01E01-E02 — Titolo — data
        /// </summary>
        /// <param name="episodes">Episodi consecutivi</param>
        /// <returns>Testo</returns>
        public static string FormatEpisodes(List<MediaCatalogEpisode> episodes)
        {
            MediaCatalogEpisode first = episodes[0];
            MediaCatalogEpisode last = episodes[episodes.Count - 1];
            string code = "S" + first.SeasonNumber.ToString("00") + "E" + first.EpisodeNumber.ToString("00") + (episodes.Count > 1 ? "-E" + last.EpisodeNumber.ToString("00") : "");
            string title = string.Join(MediaCatalogPlaceholders.TITLE_SEPARATOR, episodes.Select(episode => episode.Title));
            return code + " — " + title + (first.AiredDate.HasValue ? " — " + first.AiredDate.Value.ToString("yyyy-MM-dd") : "");
        }

        /// <summary>
        /// Titolo seguito dall'anno fra parentesi, se noto
        /// </summary>
        /// <param name="title">Titolo</param>
        /// <param name="year">Anno</param>
        /// <returns>Titolo (Anno)</returns>
        public static string FormatTitleWithYear(string title, int? year)
        {
            return title + (year.HasValue ? " (" + year.Value.ToString() + ")" : "");
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Catalogo scelto
        /// </summary>
        public MediaCatalogProvider Provider { get; set; } = MediaCatalogProvider.Tvdb;

        /// <summary>
        /// Tipo di titolo scelto
        /// </summary>
        public MediaCatalogKind Kind { get; set; } = MediaCatalogKind.Series;

        /// <summary>
        /// Testo cercato
        /// </summary>
        public string Query { get; set; } = "";

        /// <summary>
        /// Indirizzo della pagina del titolo sul catalogo
        /// </summary>
        public string Url { get; set; } = "";

        /// <summary>
        /// Anno cercato, null per non filtrare
        /// </summary>
        public int? Year { get; set; }

        /// <summary>
        /// Lingua dei testi, vuota per quella di default
        /// </summary>
        public string Language { get; set; } = "";

        /// <summary>
        /// Catalogo dei risultati mostrati, che resta quello del caricamento anche se il catalogo scelto cambia dopo la ricerca
        /// </summary>
        public MediaCatalogProvider HitsProvider { get; set; } = MediaCatalogProvider.Tvdb;

        /// <summary>
        /// Risultati della ricerca
        /// </summary>
        public List<MediaCatalogSearchHit> Hits { get; set; } = new List<MediaCatalogSearchHit>();

        /// <summary>
        /// True durante ricerca, caricamento o applicazione
        /// </summary>
        public bool Busy { get; set; }

        /// <summary>
        /// Fonte che ha caricato il titolo
        /// </summary>
        public IMediaCatalogSource Source { get; set; }

        /// <summary>
        /// Serie caricata
        /// </summary>
        public MediaCatalogSeries Series { get; set; }

        /// <summary>
        /// Film caricato
        /// </summary>
        public MediaCatalogMovie Movie { get; set; }

        /// <summary>
        /// Stagioni della serie fra cui scegliere: numero ed etichetta con gli episodi dichiarati
        /// </summary>
        public List<KeyValuePair<int, string>> SeasonOptions { get; set; } = new List<KeyValuePair<int, string>>();

        /// <summary>
        /// Stagioni scelte
        /// </summary>
        public IEnumerable<int> Seasons { get; set; } = new List<int>();

        /// <summary>
        /// Episodi caricati delle stagioni scelte, ordinati per stagione e numero
        /// </summary>
        public List<MediaCatalogEpisode> Episodes { get; set; } = new List<MediaCatalogEpisode>();

        /// <summary>
        /// Episodi spuntati, gli unici che entrano nell'abbinamento
        /// </summary>
        public HashSet<MediaCatalogEpisode> SelectedEpisodes { get; set; } = new HashSet<MediaCatalogEpisode>();

        /// <summary>
        /// Episodi già completati di testi e persone, che tornando all'abbinamento non si richiedono
        /// </summary>
        public HashSet<MediaCatalogEpisode> CompletedEpisodes { get; set; } = new HashSet<MediaCatalogEpisode>();

        /// <summary>
        /// Righe dell'abbinamento della serie
        /// </summary>
        public List<MediaCatalogMatchRow> Rows { get; set; } = new List<MediaCatalogMatchRow>();

        #endregion
    }
}
