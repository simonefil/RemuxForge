using RemuxForge.Core.Models;
using System.Collections.Generic;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Pila della rinomina del Project, senza i valori del catalogo: il metodo Catalogo li prende dall'abbinamento unico del
    /// Project al momento dell'uso
    /// </summary>
    public class ProjectRenameConfiguration
    {
        #region Proprietà

        /// <summary>
        /// Metodi nell'ordine di applicazione
        /// </summary>
        public List<RenameMethod> Methods { get; set; } = new List<RenameMethod>();

        #endregion
    }
}
