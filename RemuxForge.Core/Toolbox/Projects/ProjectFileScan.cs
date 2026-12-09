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
    /// ogni ingresso di tracce esterne. La fusione negli episodi del Project conserva identità, inclusione, abbinamenti scelti a mano ed
    /// esclusioni da un ingresso di tracce esterne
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
        /// Legge i file Source e, per ogni Lang e ogni ingresso di tracce esterne, il file abbinato dal pattern a ogni episodio. Come per le
        /// Lang, due file dello stesso episodio in un ingresso di tracce esterne sono un conflitto e l'episodio resta senza abbinamento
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

            foreach (ProjectLang lang in project.Langs)
            {
                Options langScan = new Options(false) { SourceFolder = project.SourcePath, LanguageFolder = lang.Path, MatchPattern = project.MatchPattern, Recursive = project.Recursive };
                foreach (FileProcessingRecord record in scanner.Scan(langScan, true, cancellationToken))
                {
                    if (bySource.TryGetValue(record.SourceFilePath, out ProjectScannedEpisode episode) && record.Status == FileStatus.Pending)
                        episode.LangPaths[lang.Id] = record.LangFilePath ?? "";
                }
                scan.LangFiles[lang.Id] = ListFiles(lang.Path, project.Recursive, MediaContainerFormats.Extensions);
            }

            bool sourceFile = File.Exists(project.SourcePath);
            foreach (ProjectExternal external in project.Externals)
            {
                List<string> files = ListFiles(external.Path, project.Recursive, ProjectExternal.Extensions);
                scan.LangFiles[external.Id] = files;
                foreach (ProjectScannedEpisode episode in scan.Episodes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Un Source a file singolo prende l'unico file; gli altri il file dello stesso episodio, se è uno solo
                    List<string> candidates = sourceFile ? files : files.FindAll(file => episode.EpisodeId.Length > 0 &&
                        string.Equals(PipelineFileScanner.GetEpisodeIdentifier(Path.GetFileName(file), project.MatchPattern), episode.EpisodeId, StringComparison.Ordinal));
                    if (candidates.Count == 1)
                        episode.LangPaths[external.Id] = candidates[0];
                }
            }

            return scan;
        }

        /// <summary>
        /// File di una Lang o di un ingresso di tracce esterne fra cui scegliere l'abbinamento a mano, per nome; un file singolo è l'unica
        /// scelta
        /// </summary>
        /// <param name="path">File o cartella dell'input</param>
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
        /// scelto a mano resta finché il suo file esiste, l'esclusione da un ingresso di tracce esterne resta finché non si abbina a mano. Un
        /// episodio nuovo è incluso se almeno una Lang lo abbina, o se il Project non ha Lang. Un episodio già presente entra quando una Lang
        /// comincia ad abbinarlo ed esce quando nessuna Lang lo abbina più; le tracce esterne non cambiano l'inclusione. Le Lang valgono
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

                // Abbinamenti in una lista nuova: chi mostra il Project mentre la lettura gira non vede la lista cambiare sotto di sé
                List<ProjectLangMatch> matches = new List<ProjectLangMatch>();
                bool appeared = false;
                bool disappeared = false;
                foreach (ProjectLang lang in project.Langs)
                {
                    ProjectLangMatch old = element.MatchOf(lang.Id);
                    bool wasMatched = old != null && old.LangPath.Length > 0;
                    if (old != null && old.Manual && File.Exists(old.LangPath))
                    {
                        matches.Add(new ProjectLangMatch { LangId = lang.Id, LangPath = old.LangPath, Manual = true });
                        continue;
                    }

                    string path = episode.LangPaths.TryGetValue(lang.Id, out string scanned) ? scanned : "";
                    matches.Add(new ProjectLangMatch { LangId = lang.Id, LangPath = path, Manual = false });
                    appeared |= !wasMatched && path.Length > 0;
                    disappeared |= wasMatched && path.Length == 0;
                }

                bool anyMatched = matches.Exists(match => match.LangPath.Length > 0);
                foreach (ProjectExternal external in project.Externals)
                {
                    ProjectLangMatch old = element.MatchOf(external.Id);
                    if (old != null && (old.Excluded || (old.Manual && File.Exists(old.LangPath))))
                        matches.Add(new ProjectLangMatch { LangId = external.Id, LangPath = old.LangPath, Manual = old.Manual, Excluded = old.Excluded });
                    else
                        matches.Add(new ProjectLangMatch { LangId = external.Id, LangPath = episode.LangPaths.GetValueOrDefault(external.Id, ""), Manual = false });
                }
                if (!known)
                    element.Included = project.Langs.Count == 0 || anyMatched;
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
        /// File di ogni Lang e di ogni ingresso di tracce esterne fra cui scegliere l'abbinamento a mano, per identificativo dell'input
        /// </summary>
        public Dictionary<string, List<string>> LangFiles { get; }

        #endregion
    }

    /// <summary>
    /// Episodio Source letto dal disco con il file abbinato dal pattern in ogni Lang e in ogni ingresso di tracce esterne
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
        /// File abbinato in ogni input, per identificativo della Lang o dell'ingresso di tracce esterne; manca per un input senza
        /// abbinamento
        /// </summary>
        public Dictionary<string, string> LangPaths { get; }

        #endregion
    }
}
