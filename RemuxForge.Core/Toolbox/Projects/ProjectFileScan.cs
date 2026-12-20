using RemuxForge.Core.Media;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Lettura dei file di un Project: gli episodi Source e il file che il pattern abbina in ogni Lang, con lo scanner del remux, e in
    /// ogni Lang di tracce sfuse. La fusione negli episodi del Project conserva identità, inclusione, abbinamenti scelti a mano ed
    /// esclusioni da una Lang di tracce sfuse
    /// </summary>
    public sealed class ProjectFileScan
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        private ProjectFileScan()
        {
            this.Episodes = new List<ProjectScannedEpisode>();
            this.LangFiles = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Legge i file Source e, per ogni Lang, il file abbinato dal pattern a ogni episodio. Più file dello stesso episodio in una Lang,
        /// di video o di tracce sfuse, sono un conflitto: l'episodio resta senza abbinamento, con i file fra cui sceglierlo. Più file Source
        /// con lo stesso episodio si segnano a vicenda
        /// </summary>
        /// <param name="project">Project con Source, Lang, pattern e ricorsione</param>
        /// <param name="cancellationToken">Token di annullamento</param>
        /// <returns>Lettura</returns>
        public static ProjectFileScan Read(Project project, CancellationToken cancellationToken)
        {
            ProjectFileScan scan = new ProjectFileScan();
            PipelineFileScanner scanner = new PipelineFileScanner((section, level, text) => { });
            Dictionary<string, ProjectScannedEpisode> bySource = new Dictionary<string, ProjectScannedEpisode>(StringComparer.Ordinal);

            // Senza Lang lo scanner abbina ogni Source a sé stesso: ne vengono tutti gli episodi Source con il loro identificativo
            Options sourceScan = new Options(false) { SourceFolder = project.SourcePath, LanguageFolder = "", MatchPattern = project.MatchPattern, Recursive = project.Recursive };
            foreach (FileProcessingRecord record in scanner.Scan(sourceScan, true, cancellationToken))
            {
                ProjectScannedEpisode episode = new ProjectScannedEpisode(record.SourceFilePath, record.EpisodeId ?? "");
                scan.Episodes.Add(episode);
                bySource[record.SourceFilePath] = episode;
            }
            bool sourceFile = File.Exists(project.SourcePath);
            if (!sourceFile)
            {
                foreach (IGrouping<string, ProjectScannedEpisode> same in scan.Episodes.Where(episode => episode.EpisodeId.Length > 0).GroupBy(episode => episode.EpisodeId)
                    .Where(group => group.Count() > 1))
                {
                    foreach (ProjectScannedEpisode episode in same)
                        episode.SameEpisodeSources.AddRange(same.Where(other => other != episode).Select(other => other.SourcePath));
                }
            }

            foreach (ProjectLang lang in project.Langs.Where(item => !item.Tracks))
            {
                Options langScan = new Options(false) { SourceFolder = project.SourcePath, LanguageFolder = lang.Path, MatchPattern = project.MatchPattern, Recursive = project.Recursive };
                foreach (FileProcessingRecord record in scanner.Scan(langScan, true, cancellationToken))
                {
                    if (bySource.TryGetValue(record.SourceFilePath, out ProjectScannedEpisode episode) && record.Status == FileStatus.Pending)
                        episode.LangPaths[lang.Id] = record.LangFilePath ?? "";
                }
                List<string> files = ListFiles(lang.Path, project.Recursive, MediaContainerFormats.Extensions);
                scan.LangFiles[lang.Id] = files;
                foreach (ProjectScannedEpisode episode in scan.Episodes.Where(item => !item.LangPaths.ContainsKey(lang.Id)))
                {
                    List<string> candidates = Candidates(files, episode, sourceFile, project.MatchPattern);
                    if (candidates.Count > 1)
                        episode.Candidates[lang.Id] = candidates;
                }
            }

            foreach (ProjectLang lang in project.Langs.Where(item => item.Tracks))
            {
                List<string> files = ListFiles(lang.Path, project.Recursive, ProjectLang.TrackExtensions);
                scan.LangFiles[lang.Id] = files;
                foreach (ProjectScannedEpisode episode in scan.Episodes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    List<string> candidates = Candidates(files, episode, sourceFile, project.MatchPattern);
                    if (candidates.Count == 1)
                        episode.LangPaths[lang.Id] = candidates[0];
                    else if (candidates.Count > 1)
                        episode.Candidates[lang.Id] = candidates;
                }
            }

            return scan;
        }

        /// <summary>
        /// File di una Lang dello stesso episodio: con un Source a file singolo tutti, altrimenti quelli con l'identificativo dell'episodio
        /// </summary>
        /// <param name="files">File della Lang</param>
        /// <param name="episode">Episodio</param>
        /// <param name="sourceFile">True con un Source a file singolo</param>
        /// <param name="pattern">Pattern dell'identificativo</param>
        /// <returns>File dell'episodio</returns>
        private static List<string> Candidates(List<string> files, ProjectScannedEpisode episode, bool sourceFile, string pattern)
        {
            return sourceFile ? files : files.FindAll(file => episode.EpisodeId.Length > 0 &&
                string.Equals(PipelineFileScanner.GetEpisodeIdentifier(Path.GetFileName(file), pattern), episode.EpisodeId, StringComparison.Ordinal));
        }

        /// <summary>
        /// File di una Lang di video o di tracce sfuse fra cui scegliere l'abbinamento a mano, per nome; un file singolo è l'unica
        /// scelta
        /// </summary>
        /// <param name="path">File o cartella della Lang</param>
        /// <param name="recursive">Cerca anche nelle sottocartelle</param>
        /// <param name="extensions">Estensioni accettate</param>
        /// <returns>Percorsi, vuoto se il percorso non si legge</returns>
        public static List<string> ListFiles(string path, bool recursive, IReadOnlyCollection<string> extensions)
        {
            List<string> files = new List<string>();
            try
            {
                if (File.Exists(path))
                    files.Add(path);
                else if (Directory.Exists(path))
                    files.AddRange(Directory.GetFiles(path, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                        .Where(file => extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)));
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException))
                    throw;
            }

            files.Sort((a, b) => string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase));
            return files;
        }

        /// <summary>
        /// Fonde la lettura negli episodi del Project. Un episodio già presente conserva identificativo, stato e lavoro; un abbinamento
        /// scelto a mano resta finché il suo file esiste, l'esclusione da una Lang di tracce sfuse resta finché non si abbina a mano. Un
        /// episodio nuovo è incluso se almeno una Lang di video lo abbina, o se il Project non ha Lang di video. Un episodio già presente
        /// entra quando una Lang di video comincia ad abbinarlo ed esce quando nessuna lo abbina più; le Lang di tracce sfuse non cambiano
        /// l'inclusione. Le Lang valgono
        /// tutte insieme, in qualunque ordine. Gli episodi senza più il file Source escono dal Project
        /// </summary>
        /// <param name="project">Project da aggiornare</param>
        public void MergeInto(Project project)
        {
            Dictionary<string, ProjectElement> previous = new Dictionary<string, ProjectElement>(StringComparer.Ordinal);
            List<ProjectElement> elements = new List<ProjectElement>();
            foreach (ProjectElement element in project.Elements)
                previous[element.SourcePath] = element;

            foreach (ProjectScannedEpisode episode in this.Episodes)
            {
                bool known = previous.TryGetValue(episode.SourcePath, out ProjectElement element);
                if (!known)
                    element = new ProjectElement { Id = Guid.NewGuid().ToString("N"), SourcePath = episode.SourcePath, Included = true };
                element.EpisodeId = episode.EpisodeId;
                element.SameEpisodeSources = episode.SameEpisodeSources;

                // Abbinamenti in una lista nuova: chi mostra il Project mentre la lettura gira non vede la lista cambiare sotto di sé
                List<ProjectLangMatch> matches = new List<ProjectLangMatch>();
                bool appeared = false;
                bool disappeared = false;
                foreach (ProjectLang lang in project.Langs.Where(item => !item.Tracks))
                {
                    ProjectLangMatch old = element.MatchOf(lang.Id);
                    bool wasMatched = old != null && old.LangPath.Length > 0;
                    if (old != null && old.Manual && File.Exists(old.LangPath))
                    {
                        matches.Add(new ProjectLangMatch { LangId = lang.Id, LangPath = old.LangPath, Manual = true });
                        continue;
                    }

                    string path = episode.LangPaths.TryGetValue(lang.Id, out string scanned) ? scanned : "";
                    matches.Add(new ProjectLangMatch { LangId = lang.Id, LangPath = path, Manual = false, Candidates = episode.Candidates.GetValueOrDefault(lang.Id, new List<string>()) });
                    appeared |= !wasMatched && path.Length > 0;
                    disappeared |= wasMatched && path.Length == 0;
                }

                bool anyMatched = matches.Exists(match => match.LangPath.Length > 0);
                foreach (ProjectLang lang in project.Langs.Where(item => item.Tracks))
                {
                    ProjectLangMatch old = element.MatchOf(lang.Id);
                    if (old != null && (old.Excluded || (old.Manual && File.Exists(old.LangPath))))
                        matches.Add(new ProjectLangMatch { LangId = lang.Id, LangPath = old.LangPath, Manual = old.Manual, Excluded = old.Excluded });
                    else
                        matches.Add(new ProjectLangMatch { LangId = lang.Id, LangPath = episode.LangPaths.GetValueOrDefault(lang.Id, ""), Manual = false,
                            Candidates = episode.Candidates.GetValueOrDefault(lang.Id, new List<string>()) });
                }
                if (!known)
                    element.Included = !project.Langs.Exists(lang => !lang.Tracks) || anyMatched;
                else if (appeared)
                    element.Included = true;
                else if (disappeared && !anyMatched)
                    element.Included = false;
                element.Matches = matches;
                elements.Add(element);
            }

            elements.Sort((a, b) =>
            {
                int byEpisode = string.Compare(project.EpisodeLabel(a), project.EpisodeLabel(b), StringComparison.OrdinalIgnoreCase);
                return byEpisode != 0 ? byEpisode : string.Compare(Path.GetFileName(a.SourcePath), Path.GetFileName(b.SourcePath), StringComparison.OrdinalIgnoreCase);
            });
            project.Elements = elements;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Episodi Source nell'ordine dello scanner
        /// </summary>
        public List<ProjectScannedEpisode> Episodes { get; }

        /// <summary>
        /// File di ogni Lang fra cui scegliere l'abbinamento a mano, per identificativo dell'input
        /// </summary>
        public Dictionary<string, List<string>> LangFiles { get; }

        #endregion
    }

    /// <summary>
    /// Episodio Source letto dal disco con il file abbinato dal pattern in ogni Lang
    /// </summary>
    public sealed class ProjectScannedEpisode
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="sourcePath">File Source</param>
        /// <param name="episodeId">Identificativo dell'episodio</param>
        public ProjectScannedEpisode(string sourcePath, string episodeId)
        {
            this.SourcePath = sourcePath;
            this.EpisodeId = episodeId;
            this.LangPaths = new Dictionary<string, string>(StringComparer.Ordinal);
            this.Candidates = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            this.SameEpisodeSources = new List<string>();
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// File Source
        /// </summary>
        public string SourcePath { get; }

        /// <summary>
        /// Identificativo dell'episodio, o nome del file Source quando il pattern non trova nulla
        /// </summary>
        public string EpisodeId { get; }

        /// <summary>
        /// File abbinato in ogni input, per identificativo della Lang o dell'Lang di tracce sfuse; manca per un input senza
        /// abbinamento
        /// </summary>
        public Dictionary<string, string> LangPaths { get; }

        /// <summary>
        /// File dello stesso episodio in ogni Lang in cui sono più d'uno, per identificativo della Lang
        /// </summary>
        public Dictionary<string, List<string>> Candidates { get; }

        /// <summary>
        /// Altri file Source con lo stesso identificativo dell'episodio
        /// </summary>
        public List<string> SameEpisodeSources { get; }

        #endregion
    }
}
