using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using RemuxForge.Core.Toolbox.TrackExtraction;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Tracce lette dai file del Project, per percorso
    /// </summary>
    public sealed class ProjectTrackReading
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="files">Informazioni dei file letti</param>
        /// <param name="errors">Errori dei file non letti</param>
        private ProjectTrackReading(Dictionary<string, MkvFileInfo> files, List<RemuxPreviewError> errors)
        {
            this.Files = files;
            this.Errors = errors;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// File di episodi: il Source e i file abbinati di ogni Lang
        /// </summary>
        /// <param name="elements">Episodi</param>
        /// <returns>Percorsi distinti, nell'ordine degli episodi</returns>
        public static List<string> FilesOf(IEnumerable<ProjectElement> elements)
        {
            return elements.SelectMany(element => new[] { element.SourcePath }.Concat(element.Matches.Select(match => match.LangPath)))
                .Where(path => path.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Legge le tracce dei file, una sola volta per file
        /// </summary>
        /// <param name="files">File da leggere</param>
        /// <param name="mkvMergePath">Percorso di mkvmerge</param>
        /// <param name="progress">Avanzamento</param>
        /// <param name="cancellationToken">Token di annullamento</param>
        /// <returns>Lettura</returns>
        public static ProjectTrackReading Read(IReadOnlyList<string> files, string mkvMergePath, IProgress<RemuxPreviewProgress> progress, CancellationToken cancellationToken)
        {
            List<RemuxPreviewError> errors = new List<RemuxPreviewError>();
            Dictionary<string, MkvFileInfo> read = new RemuxConfigurationPreviewService(mkvMergePath).ReadTracks(files, errors, progress, cancellationToken);
            return new ProjectTrackReading(read, errors);
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Informazioni dei file letti, per percorso
        /// </summary>
        public Dictionary<string, MkvFileInfo> Files { get; }

        /// <summary>
        /// File che non si sono letti, con il motivo
        /// </summary>
        public List<RemuxPreviewError> Errors { get; }

        #endregion
    }

    /// <summary>
    /// Gruppo di tracce di un input del Project: la chiave è quella di CreateGroupKey senza il nome della traccia, così una traccia che in
    /// qualche episodio ha un nome diverso resta nella stessa riga; i membri hanno come chiave l'identificativo
    /// dell'episodio
    /// </summary>
    /// <param name="InputId">Input che fornisce le tracce: il Source o una Lang</param>
    /// <param name="Group">Tracce con le stesse caratteristiche negli episodi inclusi</param>
    public sealed record ProjectTrackGroup(string InputId, RemuxTrackGroup Group)
    {
        /// <summary>
        /// True per un gruppo di sottotitoli di testo che la traduzione legge dopo l'estrazione: SubRip, ASS o SSA
        /// </summary>
        public bool IsTranslatable
        {
            get
            {
                TrackInfo track = this.Group.Members[0].Track;
                TrackExtractionFormat format = TrackExtractionFormat.FromMatroskaCodecId(track.CodecId);
                // Un sottotitolo sfuso letto da mkvmerge non ha codec ID: vale il nome del codec
                bool text = format != null ? TranslationFilePreparer.TryGetFormat(format.Extension, out _) : new ExternalSubtitle { Codec = track.Codec ?? "" }.IsText;
                return this.Group.Type == "subtitles" && text;
            }
        }
    }

    /// <summary>
    /// Inventario delle tracce degli episodi inclusi: gruppi di audio e sottotitoli del Source e di ogni Lang, con gli episodi che contengono ciascun gruppo. È completo solo se tutti i file degli episodi inclusi sono stati letti
    /// </summary>
    public sealed class ProjectInventory
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="groups">Gruppi</param>
        /// <param name="errors">File degli episodi inclusi senza tracce lette</param>
        /// <param name="episodeCount">Episodi inclusi</param>
        /// <param name="sourceVideos">Video del Source di ogni episodio incluso, per episodio</param>
        /// <param name="sourceVideo">Video del primo Source incluso, null senza</param>
        private ProjectInventory(List<ProjectTrackGroup> groups, List<RemuxPreviewError> errors, int episodeCount, Dictionary<string, TrackInfo> sourceVideos,
            TrackInfo sourceVideo)
        {
            this.Groups = groups;
            this.Errors = errors;
            this.EpisodeCount = episodeCount;
            this.SourceVideos = sourceVideos;
            this.SourceVideo = sourceVideo;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Inventario degli episodi inclusi del Project dalle tracce lette; senza tutte le tracce non ha gruppi
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="reading">Tracce lette</param>
        /// <returns>Inventario</returns>
        public static ProjectInventory Build(Project project, ProjectTrackReading reading)
        {
            List<ProjectElement> included = project.Elements.Where(element => element.Included).ToList();
            List<RemuxPreviewError> errors = new List<RemuxPreviewError>();
            foreach (string file in ProjectTrackReading.FilesOf(included))
            {
                if (reading.Files.ContainsKey(file))
                    continue;
                RemuxPreviewError error = reading.Errors.Find(item => item.FilePath == file);
                errors.Add(error ?? new RemuxPreviewError(file, AppText.T("toolbox.project.tracksNotRead")));
            }

            List<ProjectTrackGroup> groups = new List<ProjectTrackGroup>();
            Dictionary<string, TrackInfo> videos = new Dictionary<string, TrackInfo>(StringComparer.Ordinal);
            if (errors.Count > 0 || included.Count == 0)
                return new ProjectInventory(groups, errors, included.Count, videos, null);

            List<RemuxTrackMember> sourceMembers = included.SelectMany(element => reading.Files[element.SourcePath].Tracks
                .Select(track => new RemuxTrackMember(element.Id, RemuxTrackSide.Source, track))).ToList();
            groups.AddRange(RemuxConfigurationPreviewService.BuildGroups(sourceMembers, included.Count, false).Select(group => new ProjectTrackGroup(Project.SOURCE_INPUT_ID, group)));
            foreach (string inputId in project.Langs.Select(lang => lang.Id))
            {
                List<RemuxTrackMember> langMembers = new List<RemuxTrackMember>();
                foreach (ProjectElement element in included)
                {
                    ProjectLangMatch match = element.MatchOf(inputId);
                    if (match != null && match.LangPath.Length > 0)
                        langMembers.AddRange(reading.Files[match.LangPath].Tracks.Select(track => new RemuxTrackMember(element.Id, RemuxTrackSide.Lang, track)));
                }
                groups.AddRange(RemuxConfigurationPreviewService.BuildGroups(langMembers, included.Count, false).Select(group => new ProjectTrackGroup(inputId, group)));
            }

            foreach (ProjectElement element in included)
            {
                TrackInfo video = reading.Files[element.SourcePath].Tracks.Find(track => track.Type == "video");
                if (video != null)
                    videos[element.Id] = video;
            }
            return new ProjectInventory(groups, errors, included.Count, videos, videos.GetValueOrDefault(included[0].Id));
        }

        /// <summary>
        /// Lingua di una Lang: quella dell'audio presente nel maggior numero di episodi; per una Lang di tracce sfuse conta la lingua
        /// scelta nella riga, e senza audio vale quella dei sottotitoli
        /// </summary>
        /// <param name="langId">Lang</param>
        /// <param name="rows">Righe della tabella del risultato</param>
        /// <returns>Lingua, vuota se la Lang non ha tracce con lingua</returns>
        public string LanguageOf(string langId, List<ProjectResultRow> rows)
        {
            return this.Groups.Where(item => item.InputId == langId && item.Group.Type != "video")
                .Select(item => (item.Group, Row: rows.Find(row => row.Kind == ProjectRowKind.Group && row.InputId == langId && row.GroupKey == item.Group.Key)))
                .Select(item => (item.Group, Language: item.Row?.Language.Length > 0 ? item.Row.Language : item.Group.Language))
                .Where(item => !string.IsNullOrEmpty(item.Language) && item.Language != "und")
                .OrderBy(item => item.Group.Type == "audio" ? 0 : 1).ThenByDescending(item => item.Group.CoveredPairs)
                .Select(item => item.Language).FirstOrDefault() ?? "";
        }

        /// <summary>
        /// Gruppo di una riga della tabella del risultato
        /// </summary>
        /// <param name="row">Riga</param>
        /// <returns>Gruppo con l'input e la chiave della riga, null per video, tradotti e gruppi assenti dagli episodi inclusi</returns>
        public ProjectTrackGroup GroupOf(ProjectResultRow row)
        {
            return this.Groups.Find(item => item.InputId == row.InputId && item.Group.Key == row.GroupKey);
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Gruppi del Source, poi di ogni Lang nell'ordine del Project
        /// </summary>
        public List<ProjectTrackGroup> Groups { get; }

        /// <summary>
        /// File degli episodi inclusi senza tracce lette, con il motivo
        /// </summary>
        public List<RemuxPreviewError> Errors { get; }

        /// <summary>
        /// Episodi inclusi
        /// </summary>
        public int EpisodeCount { get; }

        /// <summary>
        /// Traccia video del Source di ogni episodio incluso che ne ha una, per episodio
        /// </summary>
        public Dictionary<string, TrackInfo> SourceVideos { get; }

        /// <summary>
        /// Traccia video del primo Source incluso, null senza episodi inclusi o senza video
        /// </summary>
        public TrackInfo SourceVideo { get; }

        /// <summary>
        /// True se tutte le tracce degli episodi inclusi sono state lette
        /// </summary>
        public bool Complete
        {
            get { return this.Errors.Count == 0; }
        }

        #endregion
    }
}
