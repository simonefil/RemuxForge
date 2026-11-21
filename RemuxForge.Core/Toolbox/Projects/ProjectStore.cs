using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Project salvati nella cartella di configurazione: projects/&lt;id&gt;/project.json, scritto in modo atomico
    /// </summary>
    public class ProjectStore
    {
        #region Costanti

        /// <summary>
        /// Cartella dei Project dentro la cartella di configurazione
        /// </summary>
        public const string FOLDER_NAME = "projects";

        /// <summary>
        /// File del Project
        /// </summary>
        public const string PROJECT_FILE = "project.json";

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Cartella dei Project
        /// </summary>
        private readonly string _root;

        /// <summary>
        /// Protegge i file scritti da più chiamanti
        /// </summary>
        private readonly object _lock;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="configFolder">Cartella di configurazione di RemuxForge</param>
        public ProjectStore(string configFolder)
        {
            this._root = Path.Combine(configFolder ?? "", FOLDER_NAME);
            this._lock = new object();
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Elenca i Project salvati, dal più recente; un Project illeggibile resta fuori dall'elenco
        /// </summary>
        /// <returns>Project letti</returns>
        public List<Project> List()
        {
            List<Project> projects = new List<Project>();
            if (!Directory.Exists(this._root))
                return projects;

            foreach (string folder in Directory.GetDirectories(this._root))
            {
                try
                {
                    projects.Add(this.Load(Path.GetFileName(folder)));
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is JsonException || ex is InvalidDataException || ex is UnauthorizedAccessException))
                        throw;
                }
            }

            projects.Sort((a, b) => b.UpdatedAt.CompareTo(a.UpdatedAt));
            return projects;
        }

        /// <summary>
        /// Legge un Project; un file guasto, di una versione più recente o di una precedente che non si apre più dà
        /// InvalidDataException
        /// </summary>
        /// <param name="id">Identificativo del Project</param>
        /// <returns>Project letto</returns>
        public Project Load(string id)
        {
            string path = Path.Combine(this.GetFolder(id), PROJECT_FILE);

            lock (this._lock)
            {
                return ConfigJsonFile.ReadVersioned<Project>(path, Project.SCHEMA_VERSION, AppText.F("toolbox.project.tooNew", path),
                    AppText.F("toolbox.project.outdated", path), AppText.F("toolbox.project.unreadable", path));
            }
        }

        /// <summary>
        /// Crea un Project nuovo, non ancora salvato, con una corsia Lang e gli step in fondo spenti
        /// </summary>
        /// <returns>Project con identificativo e date</returns>
        public Project Create()
        {
            Project project = new Project();
            project.Id = Guid.NewGuid().ToString("N");
            project.Lanes.Add(new ProjectLane { Id = Guid.NewGuid().ToString("N") });
            project.FinalSteps.Add(new ProjectFinalStep { Kind = ProjectStepKind.Catalog });
            project.FinalSteps.Add(new ProjectFinalStep { Kind = ProjectStepKind.Preset });
            project.FinalSteps.Add(new ProjectFinalStep { Kind = ProjectStepKind.Rename });
            return project;
        }

        /// <summary>
        /// Salva un Project con scrittura atomica e ne aggiorna l'ultima modifica
        /// </summary>
        /// <param name="project">Project da salvare</param>
        public void Save(Project project)
        {
            if (project == null)
                throw new ArgumentNullException(nameof(project));

            lock (this._lock)
            {
                project.UpdatedAt = DateTimeOffset.Now;
                ConfigJsonFile.Write(Path.Combine(this.GetFolder(project.Id), PROJECT_FILE), project);
            }
        }

        /// <summary>
        /// Cancella un Project con tutto il suo stato su disco
        /// </summary>
        /// <param name="id">Identificativo del Project</param>
        public void Delete(string id)
        {
            string folder = this.GetFolder(id);

            lock (this._lock)
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
        }

        /// <summary>
        /// Cartella di un Project
        /// </summary>
        /// <param name="id">Identificativo del Project</param>
        /// <returns>Percorso della cartella, anche se non esiste</returns>
        public string GetFolder(string id)
        {
            return Path.Combine(this._root, id);
        }

        #endregion
    }
}
