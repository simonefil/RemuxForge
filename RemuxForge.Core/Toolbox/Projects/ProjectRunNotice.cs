using System.Collections.Generic;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Avviso di una fermata o della fine del giro: stato a cui il giro è arrivato, titolo e voci del dettaglio, una per episodio
    /// fermo o una sola
    /// </summary>
    public sealed class ProjectRunNotice
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="state">Stato del giro</param>
        /// <param name="title">Titolo</param>
        /// <param name="items">Voci del dettaglio</param>
        /// <param name="separator">Separatore delle voci nel dettaglio</param>
        public ProjectRunNotice(ProjectRunState state, string title, List<string> items, string separator)
        {
            this.State = state;
            this.Title = title;
            this.Items = items;
            this.Separator = separator;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Stato del giro
        /// </summary>
        public ProjectRunState State { get; }

        /// <summary>
        /// Titolo
        /// </summary>
        public string Title { get; }

        /// <summary>
        /// Voci del dettaglio
        /// </summary>
        public List<string> Items { get; }

        /// <summary>
        /// Separatore delle voci nel dettaglio
        /// </summary>
        public string Separator { get; }

        /// <summary>
        /// Dettaglio con tutte le voci
        /// </summary>
        public string Detail { get { return string.Join(this.Separator, this.Items); } }

        #endregion
    }
}
