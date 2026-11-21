using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;

namespace RemuxForge.Core.Rename
{
    /// <summary>
    /// Esegue Advanced Rename con strategia two-pass
    /// </summary>
    public class RenameExecutionService
    {
        #region Metodi pubblici

        /// <summary>
        /// Esegue rename dei file da spostare, dal percorso dove si trovano adesso, creando le cartelle che il nome chiede. Un file che
        /// non si sposta sul nome temporaneo resta com'è e gli altri proseguono; un errore nella seconda passata riporta indietro solo quel
        /// file. Le cartelle d'origine rimaste vuote restano
        /// </summary>
        /// <param name="previewItems">Preview validata</param>
        /// <returns>Risultato esecuzione, con l'esito di ogni file da rinominare</returns>
        public RenameExecutionResult Execute(List<RenamePreviewItem> previewItems)
        {
            RenameExecutionResult result = new RenameExecutionResult();
            List<RenameTempEntry> tempEntries = new List<RenameTempEntry>();
            Dictionary<RenamePreviewItem, string> errors = new Dictionary<RenamePreviewItem, string>();
            string tempSuffix = ".remuxforge_rename_temp_" + Guid.NewGuid().ToString("N");

            if (!this.ValidatePreview(previewItems, result))
                return result;

            for (int i = 0; i < previewItems.Count; i++)
            {
                RenamePreviewItem item = previewItems[i];
                string tempPath = item.CurrentFullPath + tempSuffix;

                if (string.Equals(item.CurrentFullPath, item.TargetFullPath, StringComparison.Ordinal))
                    continue;

                try
                {
                    File.Move(item.CurrentFullPath, tempPath);
                    RenameTempEntry tempEntry = new RenameTempEntry();
                    tempEntry.Item = item;
                    tempEntry.TempPath = tempPath;
                    tempEntries.Add(tempEntry);
                }
                catch (Exception ex)
                {
                    errors[item] = AppText.F("rename.error.tempRename", item.OriginalName, ex.Message);
                }
            }

            for (int i = 0; i < tempEntries.Count; i++)
            {
                RenameTempEntry tempEntry = tempEntries[i];
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(tempEntry.Item.TargetFullPath));
                    File.Move(tempEntry.TempPath, tempEntry.Item.TargetFullPath);
                }
                catch (Exception ex)
                {
                    errors[tempEntry.Item] = AppText.F("rename.error.finalRename", tempEntry.Item.NewName, ex.Message);
                    this.RollbackSingle(tempEntry);
                }
            }

            for (int i = 0; i < previewItems.Count; i++)
            {
                RenamePreviewItem item = previewItems[i];
                string error;

                if (string.Equals(item.CurrentFullPath, item.TargetFullPath, StringComparison.Ordinal))
                    continue;

                if (errors.TryGetValue(item, out error))
                {
                    result.FailCount++;
                    result.Errors.Add(error);
                    if (result.ErrorMessage.Length == 0)
                        result.ErrorMessage = error;
                }
                else
                {
                    result.SuccessCount++;
                    error = "";
                }

                result.Files.Add(new RenameFileOutcome(item.OriginalFullPath, item.TargetFullPath, error));
            }

            result.Success = result.FailCount == 0;
            return result;
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Valida che la preview sia eseguibile
        /// </summary>
        /// <param name="previewItems">Elementi preview</param>
        /// <param name="result">Risultato esecuzione da popolare</param>
        /// <returns>Vero se la preview è valida</returns>
        private bool ValidatePreview(List<RenamePreviewItem> previewItems, RenameExecutionResult result)
        {
            if (previewItems == null)
            {
                result.Success = false;
                result.ErrorMessage = AppText.T("rename.error.nullPreview");
                result.Errors.Add(result.ErrorMessage);
                return false;
            }

            for (int i = 0; i < previewItems.Count; i++)
            {
                if (previewItems[i].HasConflict || previewItems[i].HasError)
                {
                    result.Success = false;
                    result.ErrorMessage = AppText.T("rename.error.previewConflicts");
                    result.Errors.Add(result.ErrorMessage);
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Esegue rollback di una singola rinomina temporanea
        /// </summary>
        /// <param name="tempEntry">Rinomina temporanea</param>
        private void RollbackSingle(RenameTempEntry tempEntry)
        {
            try
            {
                if (File.Exists(tempEntry.TempPath) && !File.Exists(tempEntry.Item.CurrentFullPath))
                    File.Move(tempEntry.TempPath, tempEntry.Item.CurrentFullPath);
            }
            catch (IOException)
            {
            }
        }

        #endregion

        #region Classi private

        /// <summary>
        /// Rinomina temporanea usata dal two-pass rename
        /// </summary>
        private class RenameTempEntry
        {
            /// <summary>
            /// Costruttore
            /// </summary>
            public RenameTempEntry()
            {
                this.Item = new RenamePreviewItem();
                this.TempPath = "";
            }

            /// <summary>
            /// Elemento preview associato
            /// </summary>
            public RenamePreviewItem Item { get; set; }

            /// <summary>
            /// Percorso temporaneo creato nella prima passata
            /// </summary>
            public string TempPath { get; set; }
        }

        #endregion
    }
}
