using RemuxForge.Core.Models;
using RemuxForge.Core.Toolbox.Projects;
using System.Collections.Generic;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Selezione per gruppi della tabella del risultato del Project: un gruppo sta nel risultato quando la sua riga è tenuta, e i gruppi
    /// del Source restano nel risultato anche esclusi. Ogni scelta cambia la riga del gruppo e si salva subito
    /// </summary>
    public sealed class ProjectGroupInventory : ITrackGroupInventory
    {
        #region Variabili di classe

        /// <summary>
        /// Orchestratore che salva le scelte
        /// </summary>
        private readonly ProjectOrchestrator _orchestrator;

        /// <summary>
        /// Project aperto
        /// </summary>
        private readonly Project _project;

        /// <summary>
        /// Inventario degli episodi inclusi
        /// </summary>
        private readonly ProjectInventory _inventory;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="orchestrator">Orchestratore che salva le scelte</param>
        /// <param name="project">Project aperto</param>
        /// <param name="inventory">Inventario degli episodi inclusi</param>
        public ProjectGroupInventory(ProjectOrchestrator orchestrator, Project project, ProjectInventory inventory)
        {
            this._orchestrator = orchestrator;
            this._project = project;
            this._inventory = inventory;
            this.TrackGroups = inventory.Groups.ConvertAll(item => item.Group);
        }

        #endregion

        #region Metodi pubblici

        /// <inheritdoc />
        public bool IsInResult(RemuxTrackGroup group)
        {
            ProjectTrackGroup item = this.ItemOf(group);
            ProjectResultRow row = item != null ? this._project.RowOf(item.InputId, group.Key) : null;
            return row != null && (row.Kept || item.InputId == Project.SOURCE_INPUT_ID);
        }

        /// <inheritdoc />
        public bool IsExcluded(RemuxTrackGroup group)
        {
            ProjectTrackGroup item = this.ItemOf(group);
            ProjectResultRow row = item != null ? this._project.RowOf(item.InputId, group.Key) : null;
            return row != null && !row.Kept && item.InputId == Project.SOURCE_INPUT_ID;
        }

        /// <inheritdoc />
        public string OriginOf(RemuxTrackGroup group)
        {
            ProjectLang lang = this._project.Langs.Find(item => item.Id == this.ItemOf(group)?.InputId);
            return lang != null ? ProjectOrchestrator.LangLabel(this._project, lang) : group.Side.ToString();
        }

        /// <inheritdoc />
        public void CopyGroup(RemuxTrackGroup group)
        {
            ProjectTrackGroup item = this.ItemOf(group);
            if (item == null || item.InputId == Project.SOURCE_INPUT_ID)
                return;
            this._orchestrator.Update(project =>
            {
                ProjectResultRow row = project.RowOf(item.InputId, group.Key);
                if (row != null)
                    row.Kept = true;
            });
        }

        /// <inheritdoc />
        public void ToggleGroup(RemuxTrackGroup group)
        {
            ProjectTrackGroup item = this.ItemOf(group);
            if (item == null)
                return;
            this._orchestrator.Update(project =>
            {
                ProjectResultRow row = project.RowOf(item.InputId, group.Key);
                if (row != null)
                    row.Kept = item.InputId == Project.SOURCE_INPUT_ID && !row.Kept;
            });
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Gruppo dell'inventario con il suo input: due Lang possono avere gruppi con la stessa chiave
        /// </summary>
        /// <param name="group">Gruppo mostrato</param>
        /// <returns>Gruppo con l'input, null se non è di questo inventario</returns>
        private ProjectTrackGroup ItemOf(RemuxTrackGroup group)
        {
            return this._inventory.Groups.Find(item => ReferenceEquals(item.Group, group));
        }

        #endregion

        #region Proprietà

        /// <inheritdoc />
        public IReadOnlyList<RemuxTrackGroup> TrackGroups { get; }

        /// <inheritdoc />
        public bool CanChooseGroups
        {
            get { return this._inventory.Complete && this._inventory.EpisodeCount > 0; }
        }

        #endregion
    }
}
