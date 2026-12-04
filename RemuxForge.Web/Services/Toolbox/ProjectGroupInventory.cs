using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using RemuxForge.Core.Toolbox.Projects;
using System.Collections.Generic;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Selezione per gruppi della tabella del risultato del Project: un gruppo sta nel risultato quando la sua riga è tenuta. La
    /// selezione mostra solo i gruppi esclusi, da cui si tengono; i gruppi tenuti stanno nella tabella del risultato, da cui si tolgono.
    /// Ogni scelta cambia la riga del gruppo e si salva subito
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
        public bool IsAvailable(RemuxTrackGroup group)
        {
            return this.IsExcluded(group);
        }

        /// <inheritdoc />
        public bool IsInResult(RemuxTrackGroup group)
        {
            return this.RowOf(group)?.Kept == true;
        }

        /// <inheritdoc />
        public bool IsExcluded(RemuxTrackGroup group)
        {
            return this.RowOf(group)?.Kept == false;
        }

        /// <inheritdoc />
        public string OriginOf(RemuxTrackGroup group)
        {
            ProjectLang lang = this._project.Langs.Find(item => item.Id == this.ItemOf(group)?.InputId);
            return lang != null ? this._project.LangLabel(lang) : group.Side.ToString();
        }

        /// <inheritdoc />
        public void CopyGroup(RemuxTrackGroup group)
        {
            ProjectTrackGroup item = this.ItemOf(group);
            if (item == null)
                return;
            this._orchestrator.Update(project =>
            {
                ProjectResultRow row = project.RowOf(item.InputId, group.Key);
                if (row != null)
                    row.Kept = true;
            });
        }

        /// <inheritdoc />
        /// <remarks>Nel Project tiene un gruppo escluso e toglie dal risultato un gruppo tenuto</remarks>
        public void ToggleGroup(RemuxTrackGroup group)
        {
            ProjectTrackGroup item = this.ItemOf(group);
            if (item == null)
                return;
            this._orchestrator.Update(project =>
            {
                ProjectResultRow row = project.RowOf(item.InputId, group.Key);
                if (row != null)
                    row.Kept = !row.Kept;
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

        /// <summary>
        /// Riga della tabella di un gruppo mostrato
        /// </summary>
        /// <param name="group">Gruppo mostrato</param>
        /// <returns>Riga, null se il gruppo non è di questo inventario o non ha riga</returns>
        private ProjectResultRow RowOf(RemuxTrackGroup group)
        {
            ProjectTrackGroup item = this.ItemOf(group);
            return item != null ? this._project.RowOf(item.InputId, group.Key) : null;
        }

        #endregion

        #region Proprietà

        /// <inheritdoc />
        public IReadOnlyList<RemuxTrackGroup> TrackGroups { get; }

        /// <inheritdoc />
        public bool ShowsResult
        {
            get { return false; }
        }

        /// <inheritdoc />
        public string AvailableTitle
        {
            get { return AppText.T("web.toolbox.project.excludedGroups"); }
        }

        /// <inheritdoc />
        public bool CanChooseGroups
        {
            get { return this._inventory.Complete && this._inventory.EpisodeCount > 0; }
        }

        #endregion
    }
}
