using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace RemuxForge.Core.Metadata
{
    /// <summary>
    /// Scrittura diretta di modifiche già decise su un file Matroska, senza preset: editor manuale e dati del catalogo
    /// </summary>
    public class MetadataDirectChangeService
    {
        #region Variabili di classe

        /// <summary>
        /// Percorso di mkvmerge
        /// </summary>
        private readonly string _mkvMergePath;

        /// <summary>
        /// Percorso di mkvpropedit
        /// </summary>
        private readonly string _mkvPropEditPath;

        /// <summary>
        /// Percorso di mkvextract
        /// </summary>
        private readonly string _mkvExtractPath;

        /// <summary>
        /// Percorso di MediaInfo
        /// </summary>
        private readonly string _mediaInfoPath;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="mkvMergePath">Percorso di mkvmerge</param>
        /// <param name="mkvPropEditPath">Percorso di mkvpropedit</param>
        /// <param name="mkvExtractPath">Percorso di mkvextract</param>
        /// <param name="mediaInfoPath">Percorso di MediaInfo, vuoto per quello nel PATH</param>
        public MetadataDirectChangeService(string mkvMergePath, string mkvPropEditPath, string mkvExtractPath, string mediaInfoPath)
        {
            this._mkvMergePath = mkvMergePath;
            this._mkvPropEditPath = mkvPropEditPath;
            this._mkvExtractPath = mkvExtractPath;
            this._mediaInfoPath = string.IsNullOrEmpty(mediaInfoPath) ? "mediainfo" : mediaInfoPath;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Legge un file con MediaInfo, tag, allegati e capitoli
        /// </summary>
        /// <param name="file">File Matroska</param>
        /// <returns>Record letto, null se il file non è un Matroska leggibile</returns>
        public MkvMetadataRecord Read(string file)
        {
            List<MkvMetadataRecord> records = new MetadataFileScanner(new MetadataMediaInfoReader(this._mediaInfoPath)).Scan(file, false);
            if (records.Count == 0)
                return null;

            new MetadataExecutionService("", "", this._mkvExtractPath).PopulateExistingTags(records[0]);
            new MetadataContainerReader(this._mkvMergePath, this._mkvExtractPath).PopulateContainerInfo(records[0]);
            return records[0];
        }

        /// <summary>
        /// Applica un preset a un file sul posto con la sequenza della CLI: lettura, valutazione delle regole, scrittura. Un errore esce
        /// come InvalidOperationException con il motivo
        /// </summary>
        /// <param name="file">File Matroska</param>
        /// <param name="preset">Preset valido</param>
        /// <returns>Record valutato: modo di esecuzione e numero di modifiche</returns>
        public MkvMetadataRecord ApplyPreset(string file, MkvMetadataPreset preset)
        {
            MkvMetadataRecord record = this.Read(file);
            if (record == null)
                throw new InvalidOperationException(AppText.F("metadata.error.unreadableFile", file));

            new MetadataPipelineEvaluator().AnalyzeRecord(record, preset, MkvMetadataOutputPolicy.Overwrite);
            if (record.ChangeCount == 0)
                return record;

            MkvMetadataOptions options = new MkvMetadataOptions();
            options.SourcePath = file;
            MkvMetadataExecutionResult result = new MetadataExecutionService(this._mkvMergePath, this._mkvPropEditPath, this._mkvExtractPath).Execute(record, options);
            if (result.ExitCode != 0)
                throw new InvalidOperationException(result.ErrorMessage);

            return record;
        }

        /// <summary>
        /// Valida e scrive le modifiche dirette sul file di un record letto, con la politica di uscita data; un errore esce come
        /// InvalidOperationException con il motivo
        /// </summary>
        /// <param name="source">Record letto del file</param>
        /// <param name="changes">Modifiche dirette, normalizzate sul posto</param>
        /// <param name="options">Politica e cartella di uscita</param>
        /// <returns>Esito con il file scritto</returns>
        public MkvMetadataExecutionResult Execute(MkvMetadataRecord source, List<MkvMetadataChange> changes, MkvMetadataOptions options)
        {
            // L'unico remux ammesso è lo spostamento di una traccia dentro il suo tipo: rimuovere tracce resta lavoro da preset
            foreach (MkvMetadataChange change in changes)
            {
                string errorMessage;
                string normalizedValue;
                bool isPosition = change.OperationType == MkvMetadataOperationType.SetField && MetadataTrackPositionHelper.IsPositionField(change.FieldKey);

                if ((change.RequiresRemux && !isPosition) || change.OperationType == MkvMetadataOperationType.RemoveTrack)
                    throw new InvalidOperationException(AppText.T("web.metadata.manualEdit.remuxNotAllowed"));

                if (change.OperationType == MkvMetadataOperationType.SetTagField || change.OperationType == MkvMetadataOperationType.ClearTagField)
                {
                    MetadataTagDefinition tag;
                    if (!MetadataTagRegistry.ValidateWritable(change.FieldKey, change.Scope, out errorMessage))
                        throw new InvalidOperationException(errorMessage);

                    if (change.OperationType == MkvMetadataOperationType.SetTagField)
                    {
                        if (!MetadataTagRegistry.TryGet(change.FieldKey, out tag))
                            throw new InvalidOperationException(AppText.F("metadata.validation.tagNotWritable", change.FieldKey));

                        if (!MetadataTagRegistry.ValidateWritableValue(change.FieldKey, change.Scope, change.AfterValue, tag.IsClearable, out normalizedValue, out errorMessage))
                            throw new InvalidOperationException(errorMessage);

                        change.AfterValue = normalizedValue;
                    }

                    continue;
                }

                if (change.OperationType == MkvMetadataOperationType.SetField || change.OperationType == MkvMetadataOperationType.ClearField)
                {
                    MetadataFieldDefinition field;
                    if (!MetadataFieldRegistry.TryGet(change.FieldKey, out field))
                        throw new InvalidOperationException(AppText.F("metadata.validation.unknownField", change.FieldKey));

                    if (!MetadataFieldRegistry.ValidateWritable(change.FieldKey, out errorMessage))
                        throw new InvalidOperationException(errorMessage);

                    if (change.OperationType == MkvMetadataOperationType.ClearField && !field.IsClearable)
                        throw new InvalidOperationException(AppText.F("web.metadata.manualEdit.fieldNotClearable", field.Label));

                    if (change.OperationType == MkvMetadataOperationType.SetField)
                    {
                        if (!MetadataFieldRegistry.ValidateWritableValue(change.FieldKey, change.AfterValue, field.IsClearable, out normalizedValue, out errorMessage))
                            throw new InvalidOperationException(errorMessage);

                        change.AfterValue = normalizedValue;
                    }

                    continue;
                }

                if (change.OperationType == MkvMetadataOperationType.EditChapters)
                {
                    HashSet<string> uids = new HashSet<string>(StringComparer.Ordinal);
                    for (int c = 0; c < change.Chapters.Count; c++)
                    {
                        MkvMetadataChapterInfo chapter = change.Chapters[c];
                        if (string.IsNullOrEmpty(chapter.Uid) || !uids.Add(chapter.Uid) || chapter.StartNs < 0 || chapter.EditionIndex < 0)
                            throw new InvalidOperationException(AppText.T("web.metadata.manualEdit.chaptersInvalid"));
                    }

                    continue;
                }

                if (change.OperationType == MkvMetadataOperationType.SetAttachment)
                {
                    if (change.Scope != MkvMetadataTargetScope.Container || string.IsNullOrEmpty(change.AttachmentName))
                        throw new InvalidOperationException(AppText.T("web.metadata.manualEdit.operationNotAllowed"));

                    if (string.IsNullOrEmpty(change.AttachmentSourcePath) || !File.Exists(change.AttachmentSourcePath))
                        throw new InvalidOperationException(AppText.F("metadata.execution.attachmentSourceMissing", change.AttachmentSourcePath));

                    continue;
                }

                throw new InvalidOperationException(AppText.T("web.metadata.manualEdit.operationNotAllowed"));
            }

            MkvMetadataRecord record = new MkvMetadataRecord();
            record.InputFile = source.InputFile;
            record.FileSize = source.FileSize;
            record.RelativeFolder = source.RelativeFolder;
            record.Status = MkvMetadataStatus.Running;
            record.AnalysisStatus = MkvMetadataAnalysisStatus.Analyzed;
            record.ExecutionMode = options.OutputPolicy == MkvMetadataOutputPolicy.OutputPath ? MkvMetadataExecutionMode.CopyPropEdit : MkvMetadataExecutionMode.PropEdit;
            record.FileInfo = MetadataModelCloner.CloneFileInfo(source.OriginalFileInfo != null ? source.OriginalFileInfo : source.FileInfo);
            record.OriginalFileInfo = MetadataModelCloner.CloneFileInfo(record.FileInfo);
            record.Changes = new List<MkvMetadataChange>(changes);
            record.ChangeCount = changes.Count;
            record.MatchCount = 0;

            // Le posizioni si applicano al modello come fa l'analisi: l'esecuzione ricava
            // --track-order dall'ordine in cui le tracce restano in FileInfo
            foreach (string trackKind in new string[] { "video", "audio", "subtitles" })
            {
                Dictionary<string, int> requested = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < changes.Count; i++)
                {
                    int position;
                    if (changes[i].OperationType != MkvMetadataOperationType.SetField || changes[i].TrackKind != trackKind || !MetadataTrackPositionHelper.IsPositionField(changes[i].FieldKey))
                        continue;

                    if (!int.TryParse(changes[i].AfterValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out position))
                        throw new InvalidOperationException(AppText.F("metadata.error.trackPositionInvalid", changes[i].TrackSelector, changes[i].AfterValue));

                    requested[changes[i].TrackSelector] = position;
                }

                if (requested.Count == 0)
                    continue;

                MetadataTrackPositionHelper.Apply(record.FileInfo, trackKind, requested, null);
                record.ExecutionMode = MkvMetadataExecutionMode.MkvMerge;
            }

            MkvMetadataOptions runtime = new MkvMetadataOptions();
            runtime.SourcePath = options.SourcePath;
            runtime.PresetPath = options.PresetPath;
            runtime.OutputPolicy = options.OutputPolicy;
            runtime.OutputDir = options.OutputDir;
            runtime.Recursive = options.Recursive;
            runtime.PreserveFolderStructure = options.PreserveFolderStructure;
            runtime.OverwriteOutput = options.OverwriteOutput;
            runtime.DryRun = false;

            string outputFile = MetadataExecutionService.BuildOutputFile(record, runtime);
            if (runtime.OutputPolicy == MkvMetadataOutputPolicy.OutputPath && !runtime.OverwriteOutput && File.Exists(outputFile))
                throw new InvalidOperationException(AppText.F("metadata.error.outputExists", outputFile));

            MkvMetadataExecutionResult result = new MetadataExecutionService(this._mkvMergePath, this._mkvPropEditPath, this._mkvExtractPath).Execute(record, runtime);
            if (result.ExitCode != 0)
                throw new InvalidOperationException(result.ErrorMessage);

            return result;
        }

        #endregion
    }
}
