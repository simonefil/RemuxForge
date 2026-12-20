using RemuxForge.Core.Models;
using System;
using System.Threading;

namespace RemuxForge.Web.Services
{
    /// <summary>
    /// Ospite dell'editor EditMap: possiede i record su cui l'editor si apre, le sessioni dei Matroska che legge e la firma della sua
    /// anteprima, e serve le rotte media dell'editor sotto la propria chiave
    /// </summary>
    public interface IEditMapEditorHost
    {
        /// <summary>
        /// Chiave dell'ospite nel percorso delle rotte media dell'editor
        /// </summary>
        string EditorHostKey { get; }

        /// <summary>
        /// Avvisa che i record dell'ospite sono cambiati
        /// </summary>
        event Action OnRecordsChanged;

        /// <summary>
        /// Restituisce un record per indice
        /// </summary>
        /// <param name="index">Indice del record</param>
        /// <returns>Record o null se l'indice non è valido</returns>
        FileProcessingRecord GetRecord(int index);

        /// <summary>
        /// Firma dell'anteprima dell'editor su un record, con le impostazioni correnti dell'ospite: cambia quando cambia ciò che
        /// l'editor mostra del record
        /// </summary>
        /// <param name="record">Record dell'editor</param>
        /// <returns>Firma di valore</returns>
        string GetEditorPreviewSignature(FileProcessingRecord record);

        /// <summary>
        /// Apre la sessione dei Matroska letti dall'editor sui file di un record
        /// </summary>
        /// <param name="recordIndex">Indice del record</param>
        /// <param name="cancellation">Annullamento dell'apertura</param>
        /// <param name="sessionId">Identificativo della sessione aperta, Guid.Empty senza sessione</param>
        /// <returns>Con errore il messaggio, altrimenti stringa vuota</returns>
        string OpenEditorMedia(int recordIndex, CancellationToken cancellation, out Guid sessionId);

        /// <summary>
        /// Chiude una sessione dell'editor: l'ultimo lease di un file cancella il suo temporaneo
        /// </summary>
        /// <param name="sessionId">Identificativo della sessione</param>
        void CloseEditorMedia(Guid sessionId);

        /// <summary>
        /// Risolutore dei file letti dall'editor per una richiesta di anteprima o audio
        /// </summary>
        /// <param name="sessionId">Identificativo della sessione, Guid.Empty senza sessione</param>
        /// <param name="recordIndex">Indice del record della richiesta</param>
        /// <returns>Risolutore della sessione, o dei soli Matroska originali senza sessione valida; null se il record non esiste</returns>
        IMediaSourceResolver ResolveEditorMedia(Guid sessionId, int recordIndex);
    }
}
