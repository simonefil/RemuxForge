using RemuxForge.Core.Metadata;
using RemuxForge.Core.Models;
using System.Linq;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Preset dei metadati scelto per il Project: il giro usa la copia salvata nella cartella del Project
    /// </summary>
    public class ProjectPresetConfiguration
    {
        #region Costanti

        /// <summary>
        /// Nome della copia del preset nella cartella del Project
        /// </summary>
        public const string COPY_FILE = "metadata-preset.json";

        #endregion

        #region Proprietà

        /// <summary>
        /// Nome del preset
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Percorso del preset scelto, da cui è stata presa la copia
        /// </summary>
        public string SourcePath { get; set; } = "";

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// True se il preset rimuove o riordina tracce: su quegli episodi la scrittura rifà il file con mkvmerge
        /// </summary>
        /// <param name="preset">Preset</param>
        /// <returns>True se il preset rimuxa</returns>
        public static bool RemuxesTracks(MkvMetadataPreset preset)
        {
            return preset.Rules.Where(rule => rule != null && rule.Enabled).SelectMany(rule => rule.Operations).Any(operation =>
                operation.Type == MkvMetadataOperationType.RemoveTrack ||
                (operation.Type == MkvMetadataOperationType.SetField && MetadataTrackPositionHelper.IsPositionField(operation.FieldKey)));
        }

        #endregion
    }
}
