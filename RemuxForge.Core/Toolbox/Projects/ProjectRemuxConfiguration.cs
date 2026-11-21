using RemuxForge.Core.Models;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Configurazione del remux di una corsia come la salva il wizard: opzioni, tipo di mux, preset scelto e stato delle tracce
    /// </summary>
    public class ProjectRemuxConfiguration
    {
        #region Proprietà

        /// <summary>
        /// Opzioni costruite dal wizard, selezione esplicita delle tracce compresa
        /// </summary>
        public Options Options { get; set; }

        /// <summary>
        /// Tipo di mux scelto nel wizard
        /// </summary>
        public RemuxMuxKind MuxKind { get; set; }

        /// <summary>
        /// Preset caricato nel wizard, vuoto senza preset
        /// </summary>
        public string PresetName { get; set; } = "";

        /// <summary>
        /// Stato delle tracce mostrato dal wizard, null senza selezione avanzata
        /// </summary>
        public RemuxTrackUiState TrackUiState { get; set; }

        #endregion
    }
}
