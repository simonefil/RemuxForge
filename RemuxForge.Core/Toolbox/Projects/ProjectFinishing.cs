using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.MediaCatalog;
using RemuxForge.Core.Metadata;
using RemuxForge.Core.Models;
using RemuxForge.Core.Rename;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Episodio passato alla rinomina: percorso previsto del file nella destinazione e file risultato com'è ora
    /// </summary>
    /// <param name="Element">Episodio</param>
    /// <param name="PlannedPath">Percorso previsto del file nella destinazione</param>
    /// <param name="ResultPath">File risultato, vuoto se non c'è</param>
    public sealed record ProjectRenameEntry(ProjectElement Element, string PlannedPath, string ResultPath);

    /// <summary>
    /// Esito di un passo di rifinitura su un episodio
    /// </summary>
    /// <param name="Status">Stato del passo</param>
    /// <param name="Reason">Motivo, vuoto se fatto</param>
    /// <param name="ResultPath">File risultato dopo il passo: cambia solo con la rinomina</param>
    public sealed record ProjectFinishingOutcome(ProjectStepStatus Status, ProjectReason Reason, string ResultPath);

    /// <summary>
    /// Rifinitura sul posto dei file assemblati di un Project: dati del catalogo, preset Metadata per nome e rinomina
    /// </summary>
    public sealed class ProjectFinishing
    {
        #region Variabili di classe

        /// <summary>
        /// Scaricamento della copertina del catalogo
        /// </summary>
        private readonly MediaCatalogImageDownloader _downloader;

        /// <summary>
        /// Scrittura diretta dei metadati e applicazione dei preset
        /// </summary>
        private readonly MetadataDirectChangeService _metadata;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="downloader">Scaricamento della copertina del catalogo</param>
        public ProjectFinishing(MediaCatalogImageDownloader downloader)
        {
            this._downloader = downloader;
            this._metadata = new MetadataDirectChangeService(AppSettingsService.Instance.Settings.Tools.MkvMergePath, AppSettingsService.Instance.Settings.Tools.MkvPropEditPath,
                AppSettingsService.Instance.Settings.Tools.MkvExtractPath, AppSettingsService.Instance.Settings.Tools.MediaInfoPath);
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Scrive sul file risultato di un episodio i dati del catalogo dell'abbinamento, con il modello del titolo e la copertina
        /// scaricata
        /// </summary>
        /// <param name="catalog">Abbinamento del Project</param>
        /// <param name="element">Episodio</param>
        /// <param name="resultPath">File risultato</param>
        /// <param name="cancellationToken">Stop dell'utente: l'episodio torna in attesa</param>
        /// <returns>Esito; attende l'utente senza abbinamento</returns>
        public ProjectFinishingOutcome WriteCatalog(ProjectCatalogMatch catalog, ProjectElement element, string resultPath, CancellationToken cancellationToken)
        {
            if (catalog == null || !catalog.IsMatched(element.Id))
                return new ProjectFinishingOutcome(ProjectStepStatus.WaitingForUser, ProjectReason.Of("toolbox.project.catalogMissing"), resultPath);

            // L'abbinamento si rimette sul percorso del file risultato al momento della scrittura
            MediaCatalogMatch match = catalog.ToMatch(id => id == element.Id ? resultPath : "");
            MediaCatalogEdits edits = null;
            try
            {
                MkvMetadataRecord record = this._metadata.Read(resultPath);
                if (record == null)
                    return new ProjectFinishingOutcome(ProjectStepStatus.Error, ProjectReason.Of("metadata.error.unreadableFile", resultPath), resultPath);
                edits = MediaCatalogChangeBuilder.BuildEditsAsync(match, new List<MkvMetadataRecord> { record }, catalog.TitleTemplate, this._downloader, cancellationToken)
                    .GetAwaiter().GetResult();
                if (edits.Files.Count > 0)
                    this._metadata.Execute(record, edits.Files[0].Changes, new MkvMetadataOptions { SourcePath = resultPath });
                return edits.CoverDiscarded ? new ProjectFinishingOutcome(ProjectStepStatus.DoneWithWarnings, ProjectReason.Of("web.mediaCatalogMatch.coverDiscarded"), resultPath)
                    : new ProjectFinishingOutcome(ProjectStepStatus.Done, "", resultPath);
            }
            catch (OperationCanceledException)
            {
                return new ProjectFinishingOutcome(ProjectStepStatus.Pending, "", resultPath);
            }
            catch (Exception ex) when (ex is MediaCatalogException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                return new ProjectFinishingOutcome(ProjectStepStatus.Error, ex.Message, resultPath);
            }
            finally
            {
                if (edits != null)
                {
                    foreach (string tempFile in edits.TempFiles)
                        FileHelper.DeleteTempFile(tempFile);
                }
            }
        }

        /// <summary>
        /// Applica al file risultato il preset Metadata della libreria con il nome dato; un preset che rimuxa il file dà un avviso
        /// </summary>
        /// <param name="presetName">Nome del preset</param>
        /// <param name="resultPath">File risultato</param>
        /// <returns>Esito; errore che nomina il preset se non c'è più</returns>
        public ProjectFinishingOutcome ApplyPreset(string presetName, string resultPath)
        {
            try
            {
                MetadataPresetService presets = new MetadataPresetService(AppSettingsService.Instance.ConfigFolder);
                string path = presets.ListPresetFiles().Find(item => Path.GetFileNameWithoutExtension(item) == presetName);
                if (path == null)
                    return new ProjectFinishingOutcome(ProjectStepStatus.Error, ProjectReason.Of("toolbox.project.presetMissing", presetName), resultPath);
                MkvMetadataRecord record = this._metadata.ApplyPreset(resultPath, presets.Load(path));
                return record.ExecutionMode == MkvMetadataExecutionMode.MkvMerge ?
                    new ProjectFinishingOutcome(ProjectStepStatus.DoneWithWarnings, ProjectReason.Of("toolbox.project.presetRemuxed"), resultPath) :
                    new ProjectFinishingOutcome(ProjectStepStatus.Done, "", resultPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException)
            {
                return new ProjectFinishingOutcome(ProjectStepStatus.Error, ex.Message, resultPath);
            }
        }

        /// <summary>
        /// Rinomina in una volta sola i file risultato degli episodi dati. I nomi si calcolano con la pila del Project su tutti gli
        /// episodi del giro, nell'ordine dell'elenco e dal percorso previsto, così contatore e conflitti valgono per tutto il Project; i
        /// segnaposto tecnici si leggono dai file risultato. Un nome che collide ferma solo il suo episodio, che attende l'utente
        /// </summary>
        /// <param name="rename">Pila della rinomina</param>
        /// <param name="catalog">Abbinamento del Project, null senza</param>
        /// <param name="entries">Episodi del giro nell'ordine dell'elenco</param>
        /// <param name="batch">Episodi da rinominare</param>
        /// <param name="cancellationToken">Stop dell'utente: gli episodi non ancora rinominati tornano in attesa</param>
        /// <returns>Esito di ogni episodio da rinominare, con il percorso del file risultato dopo la rinomina</returns>
        public Dictionary<ProjectElement, ProjectFinishingOutcome> Rename(ProjectRenameConfiguration rename, ProjectCatalogMatch catalog, List<ProjectRenameEntry> entries,
            List<ProjectElement> batch, CancellationToken cancellationToken)
        {
            Dictionary<string, Dictionary<string, string>> values = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (ProjectRenameEntry entry in entries)
            {
                Dictionary<string, string> matched = catalog?.RenameValues(entry.Element.Id);
                if (matched != null)
                    values[entry.PlannedPath] = matched;
            }
            List<RenameMethod> methods = rename.ToMethods(catalog?.Title ?? "", values);
            bool usesCatalog = methods.Exists(method => method.MethodType == RenameMethodType.Catalog);
            List<RenameFileEntry> files = entries.Select(entry => new RenameFileEntry
            {
                FullPath = entry.PlannedPath,
                Name = Path.GetFileName(entry.PlannedPath),
                LastModified = entry.ResultPath.Length > 0 ? File.GetLastWriteTime(entry.ResultPath) : DateTime.MinValue
            }).ToList();

            // I segnaposto tecnici si leggono dai file risultato che esistono, anche degli episodi già rinominati, che così restano al
            // loro posto
            if (RenameMediaPlaceholders.UsesAny(methods))
            {
                MetadataMediaInfoReader reader = new MetadataMediaInfoReader(AppSettingsService.Instance.Settings.Tools.MediaInfoPath);
                for (int i = 0; i < files.Count && !cancellationToken.IsCancellationRequested; i++)
                {
                    if (entries[i].ResultPath.Length == 0)
                        continue;
                    try
                    {
                        files[i].MediaInfo = reader.ReadFile(entries[i].ResultPath);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or Win32Exception)
                    {
                        files[i].MediaInfoError = ex.Message;
                    }
                }
            }

            Dictionary<ProjectElement, ProjectFinishingOutcome> outcomes = new Dictionary<ProjectElement, ProjectFinishingOutcome>();
            List<RenamePreviewItem> moves = new List<RenamePreviewItem>();
            List<RenamePreviewItem> preview = RenameEngine.GeneratePreview(files, methods);
            foreach (ProjectElement element in batch)
            {
                int index = entries.FindIndex(entry => entry.Element == element);
                string resultPath = entries[index].ResultPath;
                RenamePreviewItem item = preview[index];
                if (cancellationToken.IsCancellationRequested)
                    outcomes[element] = new ProjectFinishingOutcome(ProjectStepStatus.Pending, "", resultPath);
                else if (resultPath.Length == 0)
                    outcomes[element] = new ProjectFinishingOutcome(ProjectStepStatus.Error, ProjectReason.Of("toolbox.project.resultMissing"), resultPath);
                else if (usesCatalog && (catalog == null || !catalog.IsMatched(element.Id)))
                    outcomes[element] = new ProjectFinishingOutcome(ProjectStepStatus.WaitingForUser, ProjectReason.Of("toolbox.project.catalogMissing"), resultPath);
                else if (item.Skipped)
                    outcomes[element] = new ProjectFinishingOutcome(ProjectStepStatus.Error, item.ErrorMessage, resultPath);
                else if (item.HasConflict)
                    outcomes[element] = new ProjectFinishingOutcome(ProjectStepStatus.WaitingForUser, ProjectReason.Of("toolbox.project.renameDuplicate"), resultPath);
                // Il file già al suo nome finale è fatto, anche se il nome previsto non c'è più
                else if (PathIdentity.IsSame(resultPath, item.TargetFullPath))
                    outcomes[element] = new ProjectFinishingOutcome(ProjectStepStatus.Done, "", resultPath);
                else if (item.HasError)
                    outcomes[element] = new ProjectFinishingOutcome(ProjectStepStatus.WaitingForUser, File.Exists(item.TargetFullPath) || Directory.Exists(item.TargetFullPath)
                        ? ProjectReason.Of("toolbox.project.renameExists") : item.ErrorMessage, resultPath);
                else
                {
                    // Si sposta il file risultato com'è ora, non il percorso previsto da cui il nome è calcolato
                    item.OriginalFullPath = resultPath;
                    moves.Add(item);
                }
            }

            RenameExecutionResult result = moves.Count > 0 ? new RenameExecutionService().Execute(moves) : new RenameExecutionResult();
            foreach (ProjectElement element in batch.Where(item => !outcomes.ContainsKey(item)))
            {
                string resultPath = entries.Find(entry => entry.Element == element).ResultPath;
                RenameFileOutcome file = result.Files.Find(item => item.OriginalFullPath == resultPath);
                outcomes[element] = file == null ? new ProjectFinishingOutcome(ProjectStepStatus.Error, result.ErrorMessage, resultPath) :
                    file.Renamed ? new ProjectFinishingOutcome(ProjectStepStatus.Done, "", file.TargetFullPath) :
                    new ProjectFinishingOutcome(ProjectStepStatus.Error, file.ErrorMessage, resultPath);
            }

            return outcomes;
        }

        #endregion
    }
}
