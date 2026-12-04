using RemuxForge.Core.Models;
using System.Collections.Generic;

namespace RemuxForge.Web.Services
{
    /// <summary>
    /// Inventario dei gruppi di tracce su cui lavora la selezione per gruppi: un clic su un gruppo vale per tutti gli episodi che lo
    /// contengono. I gruppi del Source stanno nel risultato e si escludono o si ripristinano; quelli delle Lang si copiano nel
    /// risultato e si tolgono
    /// </summary>
    public interface ITrackGroupInventory
    {
        /// <summary>
        /// Gruppi di audio e sottotitoli letti, vuoto senza inventario
        /// </summary>
        IReadOnlyList<RemuxTrackGroup> TrackGroups { get; }

        /// <summary>
        /// True se l'inventario è aggiornato e completo e i gruppi si possono scegliere
        /// </summary>
        bool CanChooseGroups { get; }

        /// <summary>
        /// True se il gruppo sta nel risultato, anche escluso
        /// </summary>
        /// <param name="group">Gruppo dell'inventario</param>
        /// <returns>True per un gruppo del risultato</returns>
        bool IsInResult(RemuxTrackGroup group);

        /// <summary>
        /// True se il gruppo del Source è escluso dal risultato
        /// </summary>
        /// <param name="group">Gruppo dell'inventario</param>
        /// <returns>True per un gruppo escluso</returns>
        bool IsExcluded(RemuxTrackGroup group);

        /// <summary>
        /// Nome dell'input che fornisce il gruppo
        /// </summary>
        /// <param name="group">Gruppo dell'inventario</param>
        /// <returns>Nome dell'origine</returns>
        string OriginOf(RemuxTrackGroup group);

        /// <summary>
        /// Copia nel risultato un gruppo di una Lang
        /// </summary>
        /// <param name="group">Gruppo dell'inventario</param>
        void CopyGroup(RemuxTrackGroup group);

        /// <summary>
        /// Esclude o ripristina un gruppo del Source, toglie dal risultato un gruppo di una Lang
        /// </summary>
        /// <param name="group">Gruppo dell'inventario</param>
        void ToggleGroup(RemuxTrackGroup group);
    }
}
