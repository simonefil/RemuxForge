namespace RemuxForge.Core.Models
{
    /// <summary>
    /// Sottotitolo esterno pronto per il comando mkvmerge
    /// </summary>
    /// <param name="FilePath">File da muxare: quello dell'utente o il temporaneo riscritto</param>
    /// <param name="Track">Lingua, nome e flag della traccia</param>
    /// <param name="FollowsLang">Vero se riceve ritardo e stretch dei sottotitoli Lang</param>
    /// <param name="Charset">Codifica per --sub-charset, vuota se mkvmerge legge il file da sé</param>
    public sealed record MergeExternalSubtitle(string FilePath, TrackInfo Track, bool FollowsLang, string Charset);
}
