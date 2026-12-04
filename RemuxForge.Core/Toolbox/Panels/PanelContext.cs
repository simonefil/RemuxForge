using RemuxForge.Core.Models;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace RemuxForge.Core.Toolbox.Panels
{
    /// <summary>
    /// Stato di un campo di un pannello
    /// </summary>
    public enum PanelFieldState
    {
        /// <summary>
        /// Non pertinente: il campo non compare
        /// </summary>
        Absent,

        /// <summary>
        /// Visibile e non modificabile
        /// </summary>
        ReadOnly,

        /// <summary>
        /// Modificabile
        /// </summary>
        Editable
    }

    /// <summary>
    /// Sottotitolo di cui il pannello Traduzione sceglie la codifica
    /// </summary>
    /// <param name="Key">Chiave con cui si salva la codifica</param>
    /// <param name="Name">Nome mostrato</param>
    /// <param name="Encoding">Codifica scelta</param>
    public sealed record PanelEncodingFile(string Key, string Name, string Encoding);

    /// <summary>
    /// Contesto unico di un pannello di configurazione: valori correnti dei campi, campi pertinenti, scelte ammesse e scrittura delle
    /// modifiche. La card autonoma lo dà sul suo stato, il Progetto sui valori salvati del suo input o della sua rifinitura
    /// </summary>
    public abstract class PanelContext
    {
        #region Metodi pubblici

        /// <summary>
        /// Nome del controllo di un campo, unico nella pagina
        /// </summary>
        /// <param name="field">Campo</param>
        /// <returns>Nome del controllo</returns>
        public virtual string FieldName(string field)
        {
            return field;
        }

        /// <summary>
        /// Tipo di sincronizzazione scelto: le impostazioni che il tipo non usa tornano vuote
        /// </summary>
        /// <param name="kind">Tipo di sincronizzazione</param>
        public virtual void SetMuxKind(RemuxMuxKind kind)
        {
        }

        /// <summary>
        /// Modifica le impostazioni di sincronizzazione della Lang
        /// </summary>
        /// <param name="change">Modifica</param>
        public virtual void EditSync(Action<IRemuxLangSettings> change)
        {
        }

        /// <summary>
        /// Nome del lavoro di traduzione
        /// </summary>
        /// <param name="name">Nome</param>
        public virtual void SetTranslationName(string name)
        {
        }

        /// <summary>
        /// Modalità della revisione AI
        /// </summary>
        /// <param name="mode">Modalità</param>
        public virtual void SetReviewMode(TranslationReviewMode mode)
        {
        }

        /// <summary>
        /// Carica un glossario .xlsx per lingua d'origine e d'arrivo della traduzione
        /// </summary>
        /// <param name="path">Percorso del file</param>
        /// <returns>Esito della lettura</returns>
        public virtual GlossaryImportResult ImportGlossary(string path)
        {
            return new GlossaryImportResult();
        }

        /// <summary>
        /// Toglie il glossario caricato
        /// </summary>
        public virtual void RemoveImportedGlossary()
        {
        }

        /// <summary>
        /// Modelli, livelli di ragionamento e file in parallelo della traduzione
        /// </summary>
        /// <param name="models">Modello di ogni fase</param>
        /// <param name="efforts">Livello di ragionamento di ogni fase</param>
        /// <param name="parallelFiles">File tradotti in parallelo</param>
        public virtual void SetModels(TranslationPhaseModels models, TranslationPhaseModels efforts, int parallelFiles)
        {
        }

        /// <summary>
        /// Codifica di un sottotitolo da tradurre
        /// </summary>
        /// <param name="key">Chiave del sottotitolo</param>
        /// <param name="encoding">Codifica</param>
        public virtual void SetEncoding(string key, string encoding)
        {
        }

        /// <summary>
        /// Modello del titolo del segmento scritto dal catalogo
        /// </summary>
        /// <param name="template">Modello</param>
        public virtual void SetTitleTemplate(string template)
        {
        }

        /// <summary>
        /// Preset Metadata scelto dalla libreria
        /// </summary>
        /// <param name="name">Nome del preset, vuoto per nessuno</param>
        /// <returns>Task della scelta</returns>
        public virtual Task SetPresetAsync(string name)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Anteprima del preset scelto su un file
        /// </summary>
        /// <param name="file">File con le informazioni originali</param>
        /// <returns>Copia del file con le modifiche del preset</returns>
        public virtual MkvMetadataRecord PreviewPreset(MkvMetadataRecord file)
        {
            return file;
        }

        /// <summary>
        /// Accoda un metodo alla pila della rinomina
        /// </summary>
        /// <param name="method">Metodo</param>
        public virtual void AddRenameMethod(RenameMethod method)
        {
        }

        /// <summary>
        /// Toglie un metodo dalla pila della rinomina
        /// </summary>
        /// <param name="index">Posizione</param>
        public virtual void RemoveRenameMethod(int index)
        {
        }

        /// <summary>
        /// Duplica un metodo della pila subito dopo di sé
        /// </summary>
        /// <param name="index">Posizione</param>
        public virtual void DuplicateRenameMethod(int index)
        {
        }

        /// <summary>
        /// Scambia un metodo della pila con il vicino sopra o sotto
        /// </summary>
        /// <param name="index">Posizione</param>
        /// <param name="offset">-1 per salire, 1 per scendere</param>
        public virtual void MoveRenameMethod(int index, int offset)
        {
        }

        /// <summary>
        /// Metodo che si sta impostando, in coda alla pila nell'anteprima; i dati tecnici che chiede si leggono dai file che li hanno
        /// </summary>
        /// <param name="method">Metodo, null senza input applicabile</param>
        public virtual void SetPendingRenameMethod(RenameMethod method)
        {
        }

        /// <summary>
        /// Abbina i file a un titolo del catalogo per il metodo Catalogo
        /// </summary>
        /// <returns>Abbinamento, null se annullato</returns>
        public virtual Task<MediaCatalogRenameMatch> MatchRenameCatalogAsync()
        {
            return Task.FromResult<MediaCatalogRenameMatch>(null);
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// True se i controlli si mostrano disabilitati
        /// </summary>
        public virtual bool Disabled
        {
            get { return false; }
        }

        /// <summary>
        /// True se le modifiche non si applicano
        /// </summary>
        public virtual bool ReadOnly
        {
            get { return false; }
        }

        /// <summary>
        /// Impostazioni di sincronizzazione della Lang
        /// </summary>
        public virtual IRemuxLangSettings Sync
        {
            get { return null; }
        }

        /// <summary>
        /// Tipo di sincronizzazione della Lang
        /// </summary>
        public virtual RemuxMuxKind MuxKind
        {
            get { return RemuxMuxKind.Simple; }
        }

        /// <summary>
        /// Riempimento dei vuoti con l'audio Source
        /// </summary>
        public virtual PanelFieldState SourceFillState
        {
            get { return PanelFieldState.Absent; }
        }

        /// <summary>
        /// Adattamento del canvas dei sottotitoli
        /// </summary>
        public virtual PanelFieldState CanvasState
        {
            get { return PanelFieldState.Absent; }
        }

        /// <summary>
        /// Lingue fra cui si sceglie la lingua di riempimento, null per tutte
        /// </summary>
        public virtual List<string> SourceFillLanguages
        {
            get { return null; }
        }

        /// <summary>
        /// Nome del lavoro di traduzione
        /// </summary>
        public virtual string TranslationName
        {
            get { return ""; }
        }

        /// <summary>
        /// Lingua d'origine della traduzione
        /// </summary>
        public virtual string TranslationSourceLanguage
        {
            get { return ""; }
        }

        /// <summary>
        /// Lingua d'arrivo della traduzione
        /// </summary>
        public virtual string TranslationTargetLanguage
        {
            get { return ""; }
        }

        /// <summary>
        /// Modalità della revisione AI
        /// </summary>
        public virtual TranslationReviewMode ReviewMode
        {
            get { return TranslationReviewMode.Full; }
        }

        /// <summary>
        /// True se la revisione AI non si cambia più: il lavoro ha già il suo giro
        /// </summary>
        public virtual bool ReviewModeLocked
        {
            get { return false; }
        }

        /// <summary>
        /// Glossario caricato, null senza
        /// </summary>
        public virtual ImportedGlossaryInfo ImportedGlossary
        {
            get { return null; }
        }

        /// <summary>
        /// True se il glossario si può caricare o togliere
        /// </summary>
        public virtual bool CanImportGlossary
        {
            get { return false; }
        }

        /// <summary>
        /// Comandi del glossario e dei modelli nel pannello: assenti quando li ha la barra della card
        /// </summary>
        public virtual PanelFieldState TranslationCommandsState
        {
            get { return PanelFieldState.Absent; }
        }

        /// <summary>
        /// Modello di ogni fase
        /// </summary>
        public virtual TranslationPhaseModels Models
        {
            get { return null; }
        }

        /// <summary>
        /// Livello di ragionamento di ogni fase
        /// </summary>
        public virtual TranslationPhaseModels ReasoningEfforts
        {
            get { return null; }
        }

        /// <summary>
        /// Modelli fissati dal giro di traduzione già creato, null prima
        /// </summary>
        public virtual TranslationPhaseModels JobModels
        {
            get { return null; }
        }

        /// <summary>
        /// Livelli di ragionamento fissati dal giro di traduzione già creato, null prima
        /// </summary>
        public virtual TranslationPhaseModels JobReasoningEfforts
        {
            get { return null; }
        }

        /// <summary>
        /// File tradotti in parallelo
        /// </summary>
        public virtual int MaxParallelFiles
        {
            get { return 0; }
        }

        /// <summary>
        /// Sottotitoli di cui il pannello sceglie la codifica, null se la sceglie l'elenco file della card
        /// </summary>
        public virtual List<PanelEncodingFile> EncodingFiles
        {
            get { return null; }
        }

        /// <summary>
        /// Abbinamento al catalogo con i percorsi dei file
        /// </summary>
        public virtual MediaCatalogMatch CatalogMatch
        {
            get { return null; }
        }

        /// <summary>
        /// File con tag e allegati su cui il catalogo scrive
        /// </summary>
        public virtual List<MkvMetadataRecord> CatalogRecords
        {
            get { return null; }
        }

        /// <summary>
        /// Modello del titolo del segmento
        /// </summary>
        public virtual string TitleTemplate
        {
            get { return ""; }
        }

        /// <summary>
        /// Preset Metadata della libreria, per nome
        /// </summary>
        public virtual List<string> PresetNames
        {
            get { return null; }
        }

        /// <summary>
        /// Preset Metadata scelto, vuoto per nessuno
        /// </summary>
        public virtual string PresetName
        {
            get { return ""; }
        }

        /// <summary>
        /// File su cui si vede l'anteprima del preset, null senza anteprima
        /// </summary>
        public virtual List<MkvMetadataRecord> PresetPreviewFiles
        {
            get { return null; }
        }

        /// <summary>
        /// Pila dei metodi della rinomina
        /// </summary>
        public virtual List<RenameMethod> RenameMethods
        {
            get { return null; }
        }

        /// <summary>
        /// Metodo che si sta impostando, null senza input applicabile
        /// </summary>
        public virtual RenameMethod PendingRenameMethod
        {
            get { return null; }
        }

        /// <summary>
        /// Abbinamento al catalogo del metodo Catalogo, null senza abbinamento
        /// </summary>
        public virtual MediaCatalogRenameMatch RenameCatalog
        {
            get { return null; }
        }

        /// <summary>
        /// Abbinamento al catalogo del metodo Catalogo: modificabile con «Abbina…», in sola lettura se deciso altrove
        /// </summary>
        public virtual PanelFieldState RenameCatalogState
        {
            get { return PanelFieldState.Editable; }
        }

        /// <summary>
        /// Metodo con cui il pannello parte
        /// </summary>
        public virtual RenameMethodType InitialRenameMethodType
        {
            get { return RenameMethodType.Replace; }
        }

        #endregion
    }
}
