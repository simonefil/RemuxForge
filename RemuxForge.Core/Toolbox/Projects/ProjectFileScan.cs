using RemuxForge.Core.Media;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Lettura dei file di un Project: gli episodi Source e il file che il pattern abbina in ogni Lang, con lo scanner del remux. La
    /// fusione negli episodi del Project conserva identità, inclusione e abbinamenti scelti a mano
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
        /// Legge i file Source e, per ogni Lang, il file abbinato dal pattern a ogni episodio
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
                scan.LangFiles[lang.Id] = ListLangFiles(lang, project.Recursive);
            }

            return scan;
        }

        /// <summary>
        /// File di una Lang fra cui scegliere l'abbinamento a mano, per nome; un file Lang singolo è l'unica scelta
        /// </summary>
        /// <param name="lang">Lang</param>
        /// <param name="recursive">Cerca anche nelle sottocartelle</param>
        /// <returns>Percorsi, vuoto se il percorso non si legge</returns>
        public static List<string> ListLangFiles(ProjectLang lang, bool recursive)
        {
            List<string> files = new List<string>();
            try
            {
                if (File.Exists(lang.Path))
                    files.Add(lang.Path);
                else if (Directory.Exists(lang.Path))
                    files.AddRange(MediaContainerFormats.EnumerateSupported(lang.Path, recursive));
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
        /// scelto a mano resta finché il suo file esiste. Un episodio nuovo è incluso se almeno una Lang lo abbina, o se il Project non ha
        /// Lang. Un episodio già presente entra quando una Lang comincia ad abbinarlo ed esce quando nessuna Lang lo abbina più. Le Lang
        /// valgono tutte insieme, in qualunque ordine. Gli episodi senza più il file Source escono dal Project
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
        /// File di ogni Lang fra cui scegliere l'abbinamento a mano, per identificativo della Lang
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
        /// File abbinato in ogni Lang, per identificativo della Lang; manca per una Lang senza abbinamento
        /// </summary>
        public Dictionary<string, string> LangPaths { get; }

        #endregion
    }
}
