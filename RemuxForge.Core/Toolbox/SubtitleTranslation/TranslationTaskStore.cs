using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace RemuxForge.Core.Toolbox.SubtitleTranslation
{
    /// <summary>
    /// Lavori di traduzione nella cartella di configurazione: translation-tasks/&lt;id&gt;/task.json, scritto in modo
    /// atomico, e il registro calls.jsonl delle chiamate di analisi, in sola aggiunta
    /// </summary>
    public class TranslationTaskStore : TranslationStoreBase
    {
        #region Costanti

        /// <summary>
        /// Cartella dei lavori dentro la cartella di configurazione
        /// </summary>
        public const string FOLDER_NAME = "translation-tasks";

        /// <summary>
        /// File del lavoro
        /// </summary>
        public const string TASK_FILE = "task.json";

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="configFolder">Cartella di configurazione di RemuxForge</param>
        public TranslationTaskStore(string configFolder)
            : base(configFolder, FOLDER_NAME)
        {
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Elenca i lavori salvati, dal più recente; un lavoro illeggibile resta fuori dall'elenco
        /// </summary>
        /// <returns>Lavori letti</returns>
        public List<TranslationTask> List()
        {
            List<TranslationTask> tasks = new List<TranslationTask>();
            if (!Directory.Exists(this._root))
                return tasks;

            foreach (string folder in Directory.GetDirectories(this._root))
            {
                try
                {
                    tasks.Add(this.Load(Path.GetFileName(folder)));
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is JsonException || ex is InvalidDataException || ex is UnauthorizedAccessException))
                        throw;
                }
            }

            tasks.Sort((a, b) => b.UpdatedAt.CompareTo(a.UpdatedAt));
            return tasks;
        }

        /// <summary>
        /// Legge un lavoro; un file guasto, di una versione più recente o di una precedente che non si apre più dà
        /// InvalidDataException
        /// </summary>
        /// <param name="id">Identificativo del lavoro</param>
        /// <returns>Lavoro letto</returns>
        public TranslationTask Load(string id)
        {
            string path = Path.Combine(this.GetFolder(id), TASK_FILE);
            TranslationTask task;

            lock (this._lock)
            {
                task = ConfigJsonFile.ReadVersioned<TranslationTask>(path, TranslationTask.SCHEMA_VERSION, AppText.F("toolbox.subtitleTranslation.taskTooNew", path),
                    AppText.F("toolbox.subtitleTranslation.taskOutdated", path), AppText.F("toolbox.subtitleTranslation.taskUnreadable", path));
            }

            return task;
        }

        /// <summary>
        /// Crea un lavoro nuovo, non ancora salvato
        /// </summary>
        /// <returns>Lavoro con identificativo, date e tabella degli stili vuota</returns>
        public TranslationTask Create()
        {
            TranslationTask task = new TranslationTask();
            task.Id = Guid.NewGuid().ToString("N");
            return task;
        }

        /// <summary>
        /// Salva un lavoro con scrittura atomica e ne aggiorna l'ultima modifica
        /// </summary>
        /// <param name="task">Lavoro da salvare</param>
        public void Save(TranslationTask task)
        {
            if (task == null)
                throw new ArgumentNullException(nameof(task));

            lock (this._lock)
            {
                task.UpdatedAt = DateTimeOffset.Now;
                ConfigJsonFile.Write(Path.Combine(this.GetFolder(task.Id), TASK_FILE), task);
            }
        }

        #endregion
    }
}
