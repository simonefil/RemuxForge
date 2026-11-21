namespace RemuxForge.Web.Services
{
    /// <summary>
    /// Tipo di un'operazione della card Remux
    /// </summary>
    public enum RemuxOperationKind
    {
        /// <summary>Analisi di uno o più episodi</summary>
        Analysis,
        /// <summary>Merge di uno o più episodi</summary>
        Merge
    }

    /// <summary>
    /// Esito di un'operazione della card Remux: gli esiti dei singoli episodi stanno nei loro record
    /// </summary>
    /// <param name="Kind">Tipo dell'operazione</param>
    /// <param name="Succeeded">False se l'operazione si è interrotta per un errore</param>
    /// <param name="Stopped">True se l'operazione è stata fermata</param>
    public sealed record RemuxOperationOutcome(RemuxOperationKind Kind, bool Succeeded, bool Stopped);
}
