using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Toolbox.Common;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace RemuxForge.Core.Toolbox.SubtitleTranslation
{
    /// <summary>
    /// Archivio di un lavoro di traduzione: lavoro, job, registri e sorgenti in uno .zip col manifest degli hash. Le voci di
    /// glossario e file tradotti parziali di un archivio si controllano come le altre e non si usano. L'import controlla tutto prima di scrivere, estrae in una cartella temporanea dentro la
    /// configurazione, scrive i sorgenti nella cartella scelta e sposta le cartelle al loro posto
    /// </summary>
    public sealed class TranslationTaskArchive
    {
        #region Costanti

        /// <summary>
        /// Estensione dell'archivio
        /// </summary>
        public const string EXTENSION = ".rf-translation.zip";

        /// <summary>
        /// Voce del manifest
        /// </summary>
        private const string MANIFEST_ENTRY = "manifest.json";

        /// <summary>
        /// Cartella del lavoro nell'archivio
        /// </summary>
        private const string TASK_FOLDER = "task/";

        /// <summary>
        /// Cartella dei job nell'archivio
        /// </summary>
        private const string JOBS_FOLDER = "jobs/";

        /// <summary>
        /// Cartella dei sorgenti nell'archivio
        /// </summary>
        private const string SOURCES_FOLDER = "sources/";

        /// <summary>
        /// Prefisso della cartella temporanea dell'import dentro la configurazione
        /// </summary>
        private const string IMPORT_FOLDER_PREFIX = ".translation-import-";

        /// <summary>
        /// Tetto del manifest in byte
        /// </summary>
        private const long MAX_MANIFEST_BYTES = 8L * 1024 * 1024;

        /// <summary>
        /// Tetto delle voci dell'archivio
        /// </summary>
        private const int MAX_ENTRIES = 10000;

        /// <summary>
        /// Tetto della somma delle dimensioni delle voci, tutte lette in memoria dal controllo
        /// </summary>
        private const long MAX_TOTAL_BYTES = 512L * 1024 * 1024;

        #endregion

        #region Variabili statiche

        /// <summary>
        /// Identificativo di lavoro e job come lo genera RemuxForge: GUID in forma N
        /// </summary>
        private static readonly Regex s_idPattern = new Regex(@"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant);

        /// <summary>
        /// Identificativo di un file del lavoro come lo genera RemuxForge: f e il numero progressivo
        /// </summary>
        private static readonly Regex s_fileIdPattern = new Regex(@"\Af[0-9]+\z", RegexOptions.CultureInvariant);

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Lavori su disco
        /// </summary>
        private readonly TranslationTaskStore _tasks;

        /// <summary>
        /// Job su disco
        /// </summary>
        private readonly TranslationJobStore _jobs;

        /// <summary>
        /// Cartella di configurazione, che ospita la cartella temporanea dell'import
        /// </summary>
        private readonly string _configFolder;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="tasks">Lavori su disco</param>
        /// <param name="jobs">Job su disco</param>
        /// <param name="configFolder">Cartella di configurazione</param>
        public TranslationTaskArchive(TranslationTaskStore tasks, TranslationJobStore jobs, string configFolder)
        {
            this._tasks = tasks;
            this._jobs = jobs;
            this._configFolder = configFolder;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Scrive l'archivio di un lavoro col job del giro nella cartella scelta, senza sovrascrivere: il lavoro tiene solo i file
        /// del job, i percorsi assoluti dei sorgenti diventano relativi all'archivio. Un sorgente mancante o cambiato dà l'eccezione col motivo: l'import vuole tutti i sorgenti del lavoro
        /// </summary>
        /// <param name="task">Lavoro salvato, col job del giro</param>
        /// <param name="folder">Cartella di destinazione</param>
        /// <param name="name">Nome dell'archivio senza estensione</param>
        /// <returns>File scritto</returns>
        public string Export(TranslationTask task, string folder, string name)
        {
            name = ToFileName(name);

            TranslationTaskArchiveManifest manifest = new TranslationTaskArchiveManifest();
            manifest.TaskId = task.Id;
            manifest.JobId = task.JobId;

            TranslationJob job = this._jobs.Load(task.JobId);
            List<TranslationTaskFile> files = task.Files.FindAll(f => job.FileIds.Contains(f.Id));
            string path = new OutputPathAllocator(new string[0]).Reserve(Path.Combine(folder, name + EXTENSION));
            using (StagedOutputFile staged = new StagedOutputFile(path))
            {
                using (FileStream stream = new FileStream(staged.TempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    // Copia del lavoro coi soli file del job e i percorsi dei sorgenti dentro l'archivio
                    TranslationTask copy = TranslationJsonFile.Clone(task);
                    copy.Files.RemoveAll(f => !job.FileIds.Contains(f.Id));
                    foreach (TranslationTaskFile file in copy.Files)
                    {
                        string archivePath = SOURCES_FOLDER + file.Id + "/" + Path.GetFileName(file.Path);
                        if (!File.Exists(file.Path))
                            throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.sourceMissing", file.Path));
                        byte[] source = File.ReadAllBytes(file.Path);
                        if (TranslationFilePreparer.ComputeSha256(source) != file.SourceSha256)
                            throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.sourceChanged", file.Path));

                        this.AddEntry(zip, manifest, archivePath, source, TranslationArchiveRole.Source);
                        manifest.Sources.Add(new TranslationArchiveSource { FileId = file.Id, ArchivePath = archivePath, OriginalFileName = Path.GetFileName(file.Path), Sha256 = file.SourceSha256 });
                        file.Path = archivePath;
                    }

                    this.AddEntry(zip, manifest, TASK_FOLDER + TranslationTaskStore.TASK_FILE, TranslationJsonFile.Serialize(copy), TranslationArchiveRole.Task);
                    this.AddFile(zip, manifest, TASK_FOLDER + TranslationTaskStore.CALLS_FILE, Path.Combine(this._tasks.GetFolder(task.Id), TranslationTaskStore.CALLS_FILE),
                        TranslationArchiveRole.TaskCalls);

                    string jobFolder = this._jobs.GetFolder(job.Id);
                    string prefix = JOBS_FOLDER + job.Id + "/";
                    this.AddFile(zip, manifest, prefix + TranslationJobStore.JOB_FILE, Path.Combine(jobFolder, TranslationJobStore.JOB_FILE), TranslationArchiveRole.Job);
                    this.AddFile(zip, manifest, prefix + TranslationJobStore.CALLS_FILE, Path.Combine(jobFolder, TranslationJobStore.CALLS_FILE), TranslationArchiveRole.JobCalls);
                    foreach (TranslationTaskFile file in files)
                    {
                        // L'export dei sottotitoli tradotti resta di questa macchina: un job importato non sovrascrive per percorso
                        if (!File.Exists(Path.Combine(jobFolder, TranslationJobStore.FILES_FOLDER, file.Id + ".json")))
                            continue;
                        TranslationJobFileState state = this._jobs.LoadFile(job.Id, file.Id);
                        state.ExportedPath = "";
                        state.ExportedSha256 = "";
                        this.AddEntry(zip, manifest, prefix + TranslationJobStore.FILES_FOLDER + "/" + file.Id + ".json", TranslationJsonFile.Serialize(state), TranslationArchiveRole.JobFile);
                    }

                    ZipArchiveEntry entry = zip.CreateEntry(MANIFEST_ENTRY, CompressionLevel.Optimal);
                    using (Stream target = entry.Open())
                    {
                        byte[] bytes = TranslationJsonFile.Serialize(manifest);
                        target.Write(bytes, 0, bytes.Length);
                    }
                }

                staged.Commit();
            }

            return path;
        }

        /// <summary>
        /// Controlla un archivio senza scrivere niente: voci, manifest, hash, sorgenti e coerenza del job
        /// </summary>
        /// <param name="zipPath">Archivio scelto</param>
        /// <returns>Contenuto controllato, col lavoro già presente se c'è</returns>
        public TranslationArchiveInspection Inspect(string zipPath)
        {
            using (ZipArchive zip = ZipFile.OpenRead(zipPath))
            {
                return this.Check(zip, zipPath);
            }
        }

        /// <summary>
        /// Importa un archivio: i sorgenti nella cartella scelta, lavoro e job nella configurazione. Un lavoro con lo stesso
        /// identificativo si sostituisce solo con la conferma; un job con l'identificativo di un altro lavoro prende un id nuovo;
        /// un job rimasto in corso torna in uno stato da cui il giro prosegue. Il lavoro sostituito si cancella solo a import riuscito
        /// </summary>
        /// <param name="zipPath">Archivio scelto</param>
        /// <param name="sourceFolder">Cartella dei sorgenti</param>
        /// <param name="replaceExisting">True se l'utente ha confermato la sostituzione del lavoro presente</param>
        /// <returns>Lavoro importato</returns>
        public TranslationTask Import(string zipPath, string sourceFolder, bool replaceExisting)
        {
            string temp = Path.Combine(this._configFolder, IMPORT_FOLDER_PREFIX + Guid.NewGuid().ToString("N"));
            List<string> written = new List<string>();
            List<KeyValuePair<string, string>> parked = new List<KeyValuePair<string, string>>();
            List<string> installed = new List<string>();
            bool completed = false;

            try
            {
                TranslationArchiveInspection inspection;
                using (ZipArchive zip = ZipFile.OpenRead(zipPath))
                {
                    inspection = this.Check(zip, zipPath);
                }
                if (inspection.Existing != null && !replaceExisting)
                    throw new InvalidOperationException(AppText.F("toolbox.subtitleTranslation.archive.taskExists", inspection.Existing.Name));

                TranslationTask task = inspection.Task;
                TranslationJob job = inspection.Job;
                string jobId = job != null ? job.Id : null;
                if (job != null && this._jobs.Exists(jobId) && !(inspection.Existing != null && inspection.Existing.JobId == jobId))
                    jobId = Guid.NewGuid().ToString("N");

                // Sorgenti nella cartella scelta: stesso nome e stesso hash si usano, altrimenti il suffisso della politica comune
                OutputPathAllocator allocator = new OutputPathAllocator(new string[0]);
                foreach (TranslationTaskFile file in task.Files)
                {
                    TranslationArchiveSource source = inspection.Manifest.Sources.Find(s => s.FileId == file.Id);
                    string desired = Path.Combine(sourceFolder, source.OriginalFileName);
                    if (File.Exists(desired) && TranslationFilePreparer.ComputeSha256(File.ReadAllBytes(desired)) == source.Sha256 && !task.Files.Exists(f => !ReferenceEquals(f, file) && f.Path == desired))
                    {
                        file.Path = desired;
                        continue;
                    }

                    string target = allocator.Reserve(desired);
                    using (StagedOutputFile staged = new StagedOutputFile(target))
                    {
                        File.WriteAllBytes(staged.TempPath, inspection.Contents[source.ArchivePath]);
                        staged.Commit();
                    }
                    written.Add(target);
                    file.Path = target;
                }

                // Cartelle estratte nella configurazione, col job rinominato e fermato se era rimasto in corso
                string taskTemp = Path.Combine(temp, "task");
                Directory.CreateDirectory(taskTemp);
                File.WriteAllBytes(Path.Combine(taskTemp, TranslationTaskStore.CALLS_FILE), inspection.Contents[TASK_FOLDER + TranslationTaskStore.CALLS_FILE]);
                task.JobId = jobId;
                TranslationJsonFile.Write(Path.Combine(taskTemp, TranslationTaskStore.TASK_FILE), task);

                string jobTemp = Path.Combine(temp, "job");
                if (job != null)
                {
                    string prefix = JOBS_FOLDER + job.Id + "/";
                    Directory.CreateDirectory(Path.Combine(jobTemp, TranslationJobStore.FILES_FOLDER));
                    foreach (TranslationArchiveFile entry in inspection.Manifest.Files)
                    {
                        if (entry.Role == TranslationArchiveRole.JobFile && entry.Path.StartsWith(prefix, StringComparison.Ordinal))
                            File.WriteAllBytes(Path.Combine(jobTemp, TranslationJobStore.FILES_FOLDER, Path.GetFileName(entry.Path)), inspection.Contents[entry.Path]);
                    }
                    File.WriteAllBytes(Path.Combine(jobTemp, TranslationJobStore.CALLS_FILE), inspection.Contents[prefix + TranslationJobStore.CALLS_FILE]);

                    job.Id = jobId;
                    job.RecoverAfterCrash();
                    TranslationJsonFile.Write(Path.Combine(jobTemp, TranslationJobStore.JOB_FILE), job);
                }

                // Il lavoro presente col suo job si sposta nel temporaneo e lascia il posto ai nuovi; i suoi sorgenti restano dove sono
                string taskFolder = this._tasks.GetFolder(task.Id);
                if (inspection.Existing != null)
                {
                    string existingTemp = Path.Combine(temp, "existing");
                    Directory.CreateDirectory(existingTemp);
                    if (Directory.Exists(taskFolder))
                    {
                        Directory.Move(taskFolder, Path.Combine(existingTemp, "task"));
                        parked.Add(new KeyValuePair<string, string>(taskFolder, Path.Combine(existingTemp, "task")));
                    }
                    string existingJob = string.IsNullOrEmpty(inspection.Existing.JobId) ? "" : this._jobs.GetFolder(inspection.Existing.JobId);
                    if (existingJob != "" && Directory.Exists(existingJob))
                    {
                        Directory.Move(existingJob, Path.Combine(existingTemp, "job"));
                        parked.Add(new KeyValuePair<string, string>(existingJob, Path.Combine(existingTemp, "job")));
                    }
                }

                Directory.CreateDirectory(Path.GetDirectoryName(taskFolder));
                Directory.CreateDirectory(this._jobs.Root);
                Directory.Move(taskTemp, taskFolder);
                installed.Add(taskFolder);
                if (job != null)
                {
                    Directory.Move(jobTemp, this._jobs.GetFolder(jobId));
                    installed.Add(this._jobs.GetFolder(jobId));
                }

                TranslationTask imported = this._tasks.Load(task.Id);
                completed = true;
                return imported;
            }
            finally
            {
                // Import fallito: via le cartelle installate e i sorgenti scritti, il lavoro presente torna al suo posto
                bool restored = true;
                if (!completed)
                {
                    foreach (string folder in installed)
                        FileHelper.DeleteTempDirectory(folder);

                    for (int i = parked.Count - 1; i >= 0; i--)
                    {
                        try
                        {
                            Directory.Move(parked[i].Value, parked[i].Key);
                        }
                        catch (Exception ex)
                        {
                            if (!(ex is IOException || ex is UnauthorizedAccessException))
                                throw;
                            restored = false;
                        }
                    }

                    foreach (string path in written)
                        FileHelper.DeleteTempFile(path);
                }

                // Il temporaneo resta se tiene ancora una parte del lavoro presente che non è tornata al suo posto
                if (restored)
                    FileHelper.DeleteTempDirectory(temp);
            }
        }

        /// <summary>
        /// Nome di file da un nome del lavoro: i caratteri non ammessi diventano trattini bassi
        /// </summary>
        /// <param name="name">Nome del lavoro</param>
        /// <returns>Nome di file senza estensione</returns>
        public static string ToFileName(string name)
        {
            foreach (char invalid in Path.GetInvalidFileNameChars())
                name = name.Replace(invalid, '_');
            return name;
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Controlli dell'import nell'ordine: voci, manifest, hash, sorgenti, coerenza; il primo che fallisce ferma l'import. Le voci
        /// si leggono una volta sola, entro le dimensioni del manifest
        /// </summary>
        /// <param name="zip">Archivio aperto</param>
        /// <param name="zipPath">Archivio, per i messaggi</param>
        /// <returns>Contenuto controllato, coi byte delle voci</returns>
        private TranslationArchiveInspection Check(ZipArchive zip, string zipPath)
        {
            string invalid = AppText.F("toolbox.subtitleTranslation.archive.invalid", Path.GetFileName(zipPath));
            ZipArchiveEntry manifestEntry = zip.GetEntry(MANIFEST_ENTRY);
            if (manifestEntry == null || zip.Entries.Count > MAX_ENTRIES)
                throw new InvalidDataException(invalid);

            TranslationTaskArchiveManifest manifest = TranslationJsonFile.ParseVersioned<TranslationTaskArchiveManifest>(ReadEntry(manifestEntry, MAX_MANIFEST_BYTES, invalid),
                TranslationTaskArchiveManifest.SCHEMA_VERSION, AppText.F("toolbox.subtitleTranslation.archive.tooNew", Path.GetFileName(zipPath)),
                AppText.F("toolbox.subtitleTranslation.archive.outdated", Path.GetFileName(zipPath)), invalid);
            if (manifest.Files == null || manifest.Sources == null || manifest.FileSchemaVersions == null || manifest.Files.Count > MAX_ENTRIES ||
                manifest.Files.Exists(f => f == null || string.IsNullOrEmpty(f.Path) || f.SizeBytes < 0 || f.SizeBytes > MAX_TOTAL_BYTES) ||
                manifest.Sources.Exists(s => s == null) || (!string.IsNullOrEmpty(manifest.JobId) && !s_idPattern.IsMatch(manifest.JobId)))
                throw new InvalidDataException(invalid);

            long total = 0;
            foreach (TranslationArchiveFile file in manifest.Files)
                total += file.SizeBytes;
            if (total > MAX_TOTAL_BYTES)
                throw new InvalidDataException(invalid);

            // Voci: niente percorsi assoluti, niente risalite, niente doppioni, niente voci fuori dal manifest
            string root = Path.GetFullPath(Path.Combine(this._configFolder, IMPORT_FOLDER_PREFIX + "check")) + Path.DirectorySeparatorChar;
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                string name = entry.FullName;
                string full = Path.GetFullPath(Path.Combine(root, name));
                if (Path.IsPathRooted(name) || name.StartsWith("/", StringComparison.Ordinal) || name.StartsWith("\\", StringComparison.Ordinal) ||
                    Array.IndexOf(name.Replace('\\', '/').Split('/'), "..") >= 0 || !full.StartsWith(root, StringComparison.Ordinal) || !names.Add(name))
                    throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.entryUnsafe", name));

                if (name != MANIFEST_ENTRY && !manifest.Files.Exists(f => f.Path == name))
                    throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.entryUnlisted", name));
            }

            // Manifest: tipo giusto e versioni note
            if (manifest.Kind != TranslationTaskArchiveManifest.KIND)
                throw new InvalidDataException(invalid);
            if (manifest.FileSchemaVersions.Task > TranslationTask.SCHEMA_VERSION || manifest.FileSchemaVersions.Job > TranslationJob.SCHEMA_VERSION ||
                manifest.FileSchemaVersions.JobFile > TranslationJobFileState.SCHEMA_VERSION || manifest.FileSchemaVersions.Calls > TranslationCallRecord.SCHEMA_VERSION ||
                manifest.FileSchemaVersions.Glossary > TranslationArchiveSchemaVersions.GLOSSARY_SCHEMA_VERSION)
                throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.tooNew", Path.GetFileName(zipPath)));
            if (manifest.FileSchemaVersions.Task < TranslationTask.SCHEMA_VERSION
                || (!string.IsNullOrEmpty(manifest.JobId) && (manifest.FileSchemaVersions.Job < TranslationJob.SCHEMA_VERSION || manifest.FileSchemaVersions.JobFile < TranslationJobFileState.SCHEMA_VERSION)))
                throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.outdated", Path.GetFileName(zipPath)));

            // Hash e dimensione di ogni voce: la dimensione dichiarata dalla voce prima di aprirla, quella letta entro il manifest
            Dictionary<string, byte[]> contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (TranslationArchiveFile file in manifest.Files)
            {
                string mismatch = AppText.F("toolbox.subtitleTranslation.archive.hashMismatch", file.Path);
                ZipArchiveEntry entry = zip.GetEntry(file.Path);
                if (entry == null || entry.Length != file.SizeBytes)
                    throw new InvalidDataException(mismatch);

                byte[] bytes = ReadEntry(entry, file.SizeBytes, mismatch);
                if (bytes.LongLength != file.SizeBytes || TranslationFilePreparer.ComputeSha256(bytes) != file.Sha256)
                    throw new InvalidDataException(mismatch);
                contents[file.Path] = bytes;
            }

            byte[] taskBytes;
            if (!contents.TryGetValue(TASK_FOLDER + TranslationTaskStore.TASK_FILE, out taskBytes) || !contents.ContainsKey(TASK_FOLDER + TranslationTaskStore.CALLS_FILE))
                throw new InvalidDataException(invalid);
            TranslationTask task = TranslationJsonFile.Parse<TranslationTask>(taskBytes, invalid);
            if (task.SchemaVersion > TranslationTask.SCHEMA_VERSION)
                throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.tooNew", Path.GetFileName(zipPath)));

            // Identificativi nel formato in cui li genera RemuxForge, perché diventano nomi di cartelle e di file
            if (task.Files == null || task.Files.Exists(f => f == null || f.Id == null || !s_fileIdPattern.IsMatch(f.Id)) ||
                task.Id == null || !s_idPattern.IsMatch(task.Id) || (!string.IsNullOrEmpty(task.JobId) && !s_idPattern.IsMatch(task.JobId)))
                throw new InvalidDataException(invalid);
            HashSet<string> fileIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (TranslationTaskFile file in task.Files)
            {
                if (!fileIds.Add(file.Id))
                    throw new InvalidDataException(invalid);
            }

            // Sorgenti: ognuno con l'hash del lavoro e un nome di file semplice
            foreach (TranslationTaskFile file in task.Files)
            {
                TranslationArchiveSource source = manifest.Sources.Find(s => s.FileId == file.Id);
                byte[] bytes;
                if (source == null || string.IsNullOrEmpty(source.ArchivePath) || !contents.TryGetValue(source.ArchivePath, out bytes) || TranslationFilePreparer.ComputeSha256(bytes) != file.SourceSha256 ||
                    source.Sha256 != file.SourceSha256 || string.IsNullOrEmpty(source.OriginalFileName) || source.OriginalFileName == "." || source.OriginalFileName == ".." ||
                    source.OriginalFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || source.OriginalFileName.IndexOfAny(new char[] { '/', '\\' }) >= 0)
                    throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.sourceInvalid", file.Id));
            }

            // Coerenza: job del giro del lavoro, coi suoi file fra quelli del lavoro e lo stato di ognuno sugli stessi sorgenti
            if (manifest.TaskId != task.Id || (task.JobId ?? "") != (manifest.JobId ?? ""))
                throw new InvalidDataException(invalid);

            TranslationArchiveInspection inspection = new TranslationArchiveInspection(manifest, task, contents);
            if (!string.IsNullOrEmpty(manifest.JobId))
            {
                string jobId = manifest.JobId;
                string prefix = JOBS_FOLDER + jobId + "/";
                byte[] jobBytes;
                if (!contents.TryGetValue(prefix + TranslationJobStore.JOB_FILE, out jobBytes) || !contents.ContainsKey(prefix + TranslationJobStore.CALLS_FILE))
                    throw new InvalidDataException(invalid);

                TranslationJob job = TranslationJsonFile.Parse<TranslationJob>(jobBytes, invalid);
                if (job.SchemaVersion > TranslationJob.SCHEMA_VERSION)
                    throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.tooNew", Path.GetFileName(zipPath)));
                if (job.Id != jobId || job.TaskId != task.Id || job.FileIds == null || new HashSet<string>(job.FileIds, StringComparer.Ordinal).Count != job.FileIds.Count ||
                    !job.FileIds.TrueForAll(id => id != null && fileIds.Contains(id) && contents.ContainsKey(prefix + TranslationJobStore.FILES_FOLDER + "/" + id + ".json")))
                    throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.jobMismatch", jobId));

                foreach (TranslationArchiveFile file in manifest.Files)
                {
                    if (file.Role != TranslationArchiveRole.JobFile || !file.Path.StartsWith(prefix, StringComparison.Ordinal))
                        continue;

                    TranslationJobFileState state = TranslationJsonFile.Parse<TranslationJobFileState>(contents[file.Path], invalid);
                    if (state.SchemaVersion > TranslationJobFileState.SCHEMA_VERSION)
                        throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.tooNew", Path.GetFileName(zipPath)));
                    TranslationTaskFile taskFile = state.FileId != null ? task.Files.Find(f => f.Id == state.FileId) : null;
                    if (taskFile == null || state.SourceSha256 != taskFile.SourceSha256 || file.Path != prefix + TranslationJobStore.FILES_FOLDER + "/" + state.FileId + ".json" ||
                        state.Cues == null || state.Blocks == null || state.Translations == null)
                        throw new InvalidDataException(AppText.F("toolbox.subtitleTranslation.archive.jobMismatch", jobId));
                }
                inspection.Job = job;
            }

            try
            {
                inspection.Existing = this._tasks.Load(task.Id);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException))
                    throw;
                inspection.Existing = null;
            }

            return inspection;
        }

        /// <summary>
        /// Aggiunge una voce all'archivio e al manifest
        /// </summary>
        /// <param name="zip">Archivio in scrittura</param>
        /// <param name="manifest">Manifest</param>
        /// <param name="path">Percorso nell'archivio</param>
        /// <param name="bytes">Contenuto</param>
        /// <param name="role">Ruolo della voce</param>
        private void AddEntry(ZipArchive zip, TranslationTaskArchiveManifest manifest, string path, byte[] bytes, TranslationArchiveRole role)
        {
            ZipArchiveEntry entry = zip.CreateEntry(path, CompressionLevel.Optimal);
            using (Stream target = entry.Open())
            {
                target.Write(bytes, 0, bytes.Length);
            }

            manifest.Files.Add(new TranslationArchiveFile { Path = path, Sha256 = TranslationFilePreparer.ComputeSha256(bytes), SizeBytes = bytes.LongLength, Role = role });
        }

        /// <summary>
        /// Aggiunge all'archivio un file della configurazione, vuoto se non c'è ancora, come il registro senza chiamate
        /// </summary>
        /// <param name="zip">Archivio in scrittura</param>
        /// <param name="manifest">Manifest</param>
        /// <param name="path">Percorso nell'archivio</param>
        /// <param name="source">File sul disco</param>
        /// <param name="role">Ruolo della voce</param>
        private void AddFile(ZipArchive zip, TranslationTaskArchiveManifest manifest, string path, string source, TranslationArchiveRole role)
        {
            this.AddEntry(zip, manifest, path, File.Exists(source) ? File.ReadAllBytes(source) : new byte[0], role);
        }

        /// <summary>
        /// Legge una voce dell'archivio senza decomprimere oltre il tetto, contro una voce che si gonfia più di quanto dichiara; una
        /// voce guasta, come quella col CRC diverso dai dati, dà lo stesso messaggio
        /// </summary>
        /// <param name="entry">Voce</param>
        /// <param name="limit">Byte ammessi</param>
        /// <param name="message">Messaggio per la voce guasta o oltre il tetto</param>
        /// <returns>Byte della voce</returns>
        private static byte[] ReadEntry(ZipArchiveEntry entry, long limit, string message)
        {
            if (entry.Length > limit)
                throw new InvalidDataException(message);

            byte[] buffer = new byte[81920];
            try
            {
                using (Stream source = entry.Open())
                using (MemoryStream target = new MemoryStream())
                {
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (target.Length + read > limit)
                            throw new InvalidDataException(message);
                        target.Write(buffer, 0, read);
                    }
                    return target.ToArray();
                }
            }
            catch (InvalidDataException ex)
            {
                // Anche la voce oltre il tetto passa di qui, con lo stesso messaggio
                throw new InvalidDataException(message, ex);
            }
        }

        #endregion
    }

    /// <summary>
    /// Ruolo di una voce dell'archivio
    /// </summary>
    public enum TranslationArchiveRole
    {
        /// <summary>task.json</summary>
        Task,

        /// <summary>Registro delle chiamate del lavoro</summary>
        TaskCalls,

        /// <summary>job.json</summary>
        Job,

        /// <summary>Stato di un file del job</summary>
        JobFile,

        /// <summary>Registro delle chiamate del job</summary>
        JobCalls,

        /// <summary>Sottotitolo sorgente</summary>
        Source,

        /// <summary>File tradotto parziale</summary>
        Partial,

        /// <summary>Glossario come file a sé</summary>
        Glossary
    }

    /// <summary>
    /// Manifest dell'archivio: versioni, job del giro, hash di ogni voce e sorgenti
    /// </summary>
    public sealed class TranslationTaskArchiveManifest
    {
        #region Costanti

        /// <summary>
        /// Versione del formato dell'archivio
        /// </summary>
        public const int SCHEMA_VERSION = 2;

        /// <summary>
        /// Tipo dell'archivio
        /// </summary>
        public const string KIND = "remuxforge.translationArchive";

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public TranslationTaskArchiveManifest()
        {
            this.SchemaVersion = SCHEMA_VERSION;
            this.Kind = KIND;
            this.TaskId = "";
            this.JobId = null;
            this.FileSchemaVersions = new TranslationArchiveSchemaVersions();
            this.Files = new List<TranslationArchiveFile>();
            this.Sources = new List<TranslationArchiveSource>();
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Versione del formato
        /// </summary>
        public int SchemaVersion { get; set; }

        /// <summary>
        /// Tipo dell'archivio
        /// </summary>
        public string Kind { get; set; }

        /// <summary>
        /// Lavoro
        /// </summary>
        public string TaskId { get; set; }

        /// <summary>
        /// Job del giro incluso, null senza giro
        /// </summary>
        public string JobId { get; set; }

        /// <summary>
        /// Versioni dei file interni
        /// </summary>
        public TranslationArchiveSchemaVersions FileSchemaVersions { get; set; }

        /// <summary>
        /// Voci dell'archivio tranne il manifest
        /// </summary>
        public List<TranslationArchiveFile> Files { get; set; }

        /// <summary>
        /// Sorgenti per file del lavoro
        /// </summary>
        public List<TranslationArchiveSource> Sources { get; set; }

        #endregion
    }

    /// <summary>
    /// Versioni dei file interni dell'archivio
    /// </summary>
    public sealed class TranslationArchiveSchemaVersions
    {
        #region Costanti

        /// <summary>
        /// Versione del formato del glossario come file a sé
        /// </summary>
        public const int GLOSSARY_SCHEMA_VERSION = 1;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        public TranslationArchiveSchemaVersions()
        {
            this.Task = TranslationTask.SCHEMA_VERSION;
            this.Job = TranslationJob.SCHEMA_VERSION;
            this.JobFile = TranslationJobFileState.SCHEMA_VERSION;
            this.Calls = TranslationCallRecord.SCHEMA_VERSION;
            this.Glossary = GLOSSARY_SCHEMA_VERSION;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// task.json
        /// </summary>
        public int Task { get; set; }

        /// <summary>
        /// job.json
        /// </summary>
        public int Job { get; set; }

        /// <summary>
        /// Stati dei file del job
        /// </summary>
        public int JobFile { get; set; }

        /// <summary>
        /// Righe dei registri
        /// </summary>
        public int Calls { get; set; }

        /// <summary>
        /// Glossario come file a sé
        /// </summary>
        public int Glossary { get; set; }

        #endregion
    }

    /// <summary>
    /// Voce dell'archivio con hash e dimensione
    /// </summary>
    public sealed class TranslationArchiveFile
    {
        #region Proprietà

        /// <summary>
        /// Percorso nell'archivio
        /// </summary>
        public string Path { get; set; }

        /// <summary>
        /// SHA-256
        /// </summary>
        public string Sha256 { get; set; }

        /// <summary>
        /// Dimensione in byte
        /// </summary>
        public long SizeBytes { get; set; }

        /// <summary>
        /// Ruolo
        /// </summary>
        public TranslationArchiveRole Role { get; set; }

        #endregion
    }

    /// <summary>
    /// Sorgente di un file del lavoro nell'archivio
    /// </summary>
    public sealed class TranslationArchiveSource
    {
        #region Proprietà

        /// <summary>
        /// File del lavoro
        /// </summary>
        public string FileId { get; set; }

        /// <summary>
        /// Percorso nell'archivio
        /// </summary>
        public string ArchivePath { get; set; }

        /// <summary>
        /// Nome originale del file
        /// </summary>
        public string OriginalFileName { get; set; }

        /// <summary>
        /// SHA-256
        /// </summary>
        public string Sha256 { get; set; }

        #endregion
    }

    /// <summary>
    /// Archivio controllato: manifest, lavoro e job dell'archivio, lavoro già presente con lo stesso identificativo
    /// </summary>
    public sealed class TranslationArchiveInspection
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="manifest">Manifest</param>
        /// <param name="task">Lavoro dell'archivio</param>
        /// <param name="contents">Byte controllati delle voci per percorso</param>
        public TranslationArchiveInspection(TranslationTaskArchiveManifest manifest, TranslationTask task, Dictionary<string, byte[]> contents)
        {
            this.Manifest = manifest;
            this.Task = task;
            this.Contents = contents;
            this.Job = null;
            this.Existing = null;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Manifest
        /// </summary>
        public TranslationTaskArchiveManifest Manifest { get; }

        /// <summary>
        /// Lavoro dell'archivio, coi percorsi dei sorgenti relativi
        /// </summary>
        public TranslationTask Task { get; }

        /// <summary>
        /// Job del giro dell'archivio, null senza giro
        /// </summary>
        public TranslationJob Job { get; set; }

        /// <summary>
        /// Byte controllati delle voci per percorso, che l'import scrive senza rileggere l'archivio
        /// </summary>
        public Dictionary<string, byte[]> Contents { get; }

        /// <summary>
        /// Lavoro già presente con lo stesso identificativo, null se non c'è
        /// </summary>
        public TranslationTask Existing { get; set; }

        #endregion
    }
}
