using RemuxForge.Core.Models;
using System.Collections.Generic;

namespace RemuxForge.Web.Services
{
    /// <summary>
    /// Inventario dei gruppi di tracce su cui lavora la selezione per gruppi: un clic su un gruppo vale per tutti gli episodi che lo
    /// contengono. L'inventario decide quali gruppi si aggiungono al risultato e se la selezione mostra anche i gruppi nel risultato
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
        /// True se la selezione mostra la griglia dei gruppi nel risultato, da cui si escludono, si ripristinano e si tolgono
        /// </summary>
        bool ShowsResult { get; }

        /// <summary>
        /// Titolo della griglia dei gruppi da aggiungere al risultato
        /// </summary>
        string AvailableTitle { get; }

        /// <summary>
        /// True se il gruppo sta nella griglia dei gruppi da aggiungere al risultato
        /// </summary>
        /// <param name="group">Gruppo dell'inventario</param>
        /// <returns>True per un gruppo da aggiungere</returns>
        bool IsAvailable(RemuxTrackGroup group);

        /// <summary>
        /// True se il gruppo sta nel risultato, anche escluso
        /// </summary>
        /// <param name="group">Gruppo dell'inventario</param>
        /// <returns>True per un gruppo del risultato</returns>
        bool IsInResult(RemuxTrackGroup group);

        /// <summary>
        /// True se il gruppo è escluso dal risultato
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
        /// Aggiunge al risultato un gruppo della griglia dei gruppi da aggiungere
        /// </summary>
        /// <param name="group">Gruppo dell'inventario</param>
        void CopyGroup(RemuxTrackGroup group);

        /// <summary>
        /// Cambia il posto di un gruppo nel risultato: lo esclude, lo ripristina o lo toglie, secondo l'inventario
        /// </summary>
        /// <param name="group">Gruppo dell'inventario</param>
        void ToggleGroup(RemuxTrackGroup group);
    }
}
