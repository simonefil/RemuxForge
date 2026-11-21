using RemuxForge.Core.Toolbox.TrackExtraction;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Estrazione di una corsia salvata dalla card Estrazione: la scelta delle tracce e, per ogni video letto dalla card, le tracce che
    /// la scelta prendeva al salvataggio. Il giro rilegge i video e applica la scelta; le tracce salvate dicono cosa aspettarsi
    /// </summary>
    public class ProjectExtractionConfiguration
    {
        #region Proprietà

        /// <summary>
        /// Identificativo dello step nella corsia
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Scelta delle tracce
        /// </summary>
        public TrackExtractionSettings Settings { get; set; } = new TrackExtractionSettings();

        /// <summary>
        /// Video letti dalla card al salvataggio, con le tracce scelte
        /// </summary>
        public List<ProjectExtractionVideo> Videos { get; set; } = new List<ProjectExtractionVideo>();

        /// <summary>
        /// Lingua comune a tutte le tracce scelte, vuota se sono di più lingue o non ce ne sono
        /// </summary>
        [JsonIgnore]
        public string Language
        {
            get
            {
                List<string> languages = this.Videos.SelectMany(video => video.Tracks).Select(track => track.Language).Distinct().ToList();
                return languages.Count == 1 ? languages[0] : "";
            }
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Configurazione dalla card: la scelta e le tracce che prende in ogni video letto
        /// </summary>
        /// <param name="settings">Scelta della card</param>
        /// <param name="videos">Video letti con le loro tracce</param>
        /// <returns>Configurazione</returns>
        public static ProjectExtractionConfiguration Create(TrackExtractionSettings settings, IEnumerable<(string Path, List<ExtractableTrack> Tracks)> videos)
        {
            ProjectExtractionConfiguration configuration = new ProjectExtractionConfiguration { Id = Guid.NewGuid().ToString("N"), Settings = settings.Clone() };
            foreach ((string path, List<ExtractableTrack> tracks) in videos)
            {
                configuration.Videos.Add(new ProjectExtractionVideo
                {
                    Path = path,
                    Tracks = tracks.Where(track => settings.Selects(path, track)).Select(ProjectExtractionTrack.From).ToList()
                });
            }

            return configuration;
        }

        /// <summary>
        /// Video salvato con il percorso dato
        /// </summary>
        /// <param name="path">Percorso completo del video</param>
        /// <returns>Video, null se la card non l'aveva letto</returns>
        public ProjectExtractionVideo VideoOf(string path)
        {
            return this.Videos.Find(video => video.Path == path);
        }

        #endregion
    }

    /// <summary>
    /// Video della corsia nell'estrazione salvata, con le tracce scelte
    /// </summary>
    public class ProjectExtractionVideo
    {
        #region Proprietà

        /// <summary>
        /// Percorso completo del video
        /// </summary>
        public string Path { get; set; } = "";

        /// <summary>
        /// Tracce scelte, nell'ordine del file
        /// </summary>
        public List<ProjectExtractionTrack> Tracks { get; set; } = new List<ProjectExtractionTrack>();

        #endregion
    }

    /// <summary>
    /// Traccia scelta per l'estrazione, come la card l'ha letta
    /// </summary>
    public class ProjectExtractionTrack
    {
        #region Proprietà

        /// <summary>
        /// Numero della traccia per mkvextract o ffmpeg
        /// </summary>
        public int Number { get; set; }

        /// <summary>
        /// Tipo della traccia
        /// </summary>
        public TrackExtractionKind Kind { get; set; }

        /// <summary>
        /// Nome del formato di estrazione
        /// </summary>
        public string Format { get; set; } = "";

        /// <summary>
        /// Lingua ISO 639-2
        /// </summary>
        public string Language { get; set; } = "";

        /// <summary>
        /// Nome della traccia, vuoto se manca
        /// </summary>
        public string Name { get; set; } = "";

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Traccia salvata da una traccia letta
        /// </summary>
        /// <param name="track">Traccia letta</param>
        /// <returns>Traccia salvata</returns>
        public static ProjectExtractionTrack From(ExtractableTrack track)
        {
            return new ProjectExtractionTrack { Number = track.Number, Kind = track.Kind, Format = track.Format.Name, Language = track.Language, Name = track.Name };
        }

        /// <summary>
        /// True se una traccia letta è questa: stesso numero, tipo, formato e lingua
        /// </summary>
        /// <param name="track">Traccia letta</param>
        /// <returns>True se coincide</returns>
        public bool Matches(ExtractableTrack track)
        {
            return track.Number == this.Number && track.Kind == this.Kind && track.Format?.Name == this.Format && track.Language == this.Language;
        }

        #endregion
    }
}
