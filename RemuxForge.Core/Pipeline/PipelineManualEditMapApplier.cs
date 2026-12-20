using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;

namespace RemuxForge.Core.Pipeline
{
    /// <summary>
    /// Applica a un record una EditMap corretta a mano: la valida sulle timeline indicizzate e la rende la mappa del record
    /// </summary>
    public class PipelineManualEditMapApplier
    {
        #region Metodi pubblici

        /// <summary>
        /// Valida la mappa con la proiezione sulle durate indicizzate e ne imposta sul record mappa, velocità e offset iniziale
        /// </summary>
        /// <param name="record">Record da aggiornare, lasciato invariato con un errore</param>
        /// <param name="editedMap">Mappa corretta a mano, che resta del chiamante</param>
        /// <param name="sourceDurationMs">Durata indicizzata Source</param>
        /// <param name="languageDurationMs">Durata indicizzata Language</param>
        /// <param name="sourceTailToleranceMs">Durata dell'ultimo frame Source per riconoscere lo scope Tail</param>
        /// <returns>Con errore il messaggio, altrimenti stringa vuota</returns>
        public string Apply(FileProcessingRecord record, EditMap editedMap, double sourceDurationMs, double languageDurationMs, double sourceTailToleranceMs)
        {
            if (editedMap == null || editedMap.Operations == null || editedMap.Operations.Count == 0)
                return AppText.T("web.editMap.mapRequired");
            if (!double.IsFinite(sourceDurationMs) || sourceDurationMs <= 0.0 || !double.IsFinite(languageDurationMs) || languageDurationMs <= 0.0)
                return AppText.T("web.editMap.indexesUnavailable");

            EditMapProjection projection = EditMapTimelineHelper.BuildProjection(EditMapTimelineHelper.Clone(editedMap), sourceDurationMs, languageDurationMs, sourceTailToleranceMs);
            if (!projection.Validation.IsValid)
                return AppText.F("web.editMap.structuralErrorCount", projection.Validation.Errors.Count);

            record.DeepAnalysisMap = EditMapTimelineHelper.Clone(projection.Map);
            record.DeepAnalysisApplied = true;
            record.DeepAnalysisMapManuallyEdited = true;
            record.ConstantDelayResolved = false;
            record.StretchFactor = projection.Map.StretchFactor;
            record.SpeedCorrectionApplied = !string.IsNullOrEmpty(projection.Map.StretchFactor);
            record.SyncOffsetMs = projection.Map.InitialDelayMs;
            return "";
        }

        #endregion
    }
}
