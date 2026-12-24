using RemuxForge.Core.Models;
using RemuxForge.Core.Toolbox.Panels;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using RemuxForge.Web.Services.Toolbox;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace RemuxForge.Web.Services
{
    /// <summary>
    /// Contesto dei pannelli di una card autonoma: valori e scritture sono quelli dello stato della card, tutti i campi sono pertinenti
    /// </summary>
    public sealed class CardPanelContext : PanelContext
    {
        #region Variabili di classe

        /// <summary>
        /// Bozza della configurazione della card Remux
        /// </summary>
        private RemuxConfigurationDraft _draft;

        /// <summary>
        /// Card Traduzione
        /// </summary>
        private SubtitleTranslationOrchestrator _translation;

        /// <summary>
        /// Card Rinomina
        /// </summary>
        private RenameOrchestrator _rename;

        /// <summary>
        /// Abbinamento al catalogo del dialogo
        /// </summary>
        private Func<MediaCatalogMatch> _catalogMatch;

        /// <summary>
        /// File della card su cui scrive il catalogo
        /// </summary>
        private Func<List<MkvMetadataRecord>> _catalogRecords;

        /// <summary>
        /// Modello del titolo del dialogo
        /// </summary>
        private Func<string> _titleTemplate;

        /// <summary>
        /// Cambia il modello del titolo del dialogo
        /// </summary>
        private Action<string> _setTitleTemplate;

        /// <summary>
        /// Preset Metadata della libreria, per percorso
        /// </summary>
        private Func<List<string>> _presetFiles;

        /// <summary>
        /// Percorso del preset Metadata scelto
        /// </summary>
        private Func<string> _presetPath;

        /// <summary>
        /// Sceglie un preset Metadata per percorso
        /// </summary>
        private Func<string, Task> _setPresetPath;

        /// <summary>
        /// Apre l'abbinamento al catalogo della rinomina
        /// </summary>
        private Func<Task<MediaCatalogRenameMatch>> _matchRenameCatalog;

        /// <summary>
        /// True se i controlli si mostrano disabilitati
        /// </summary>
        private Func<bool> _disabled;

        /// <summary>
        /// True se le modifiche non si applicano
        /// </summary>
        private Func<bool> _readOnly;

        /// <summary>
        /// Metodo della rinomina che si sta impostando
        /// </summary>
        private RenameMethod _pendingRenameMethod;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="disabled">True se i controlli si mostrano disabilitati</param>
        /// <param name="readOnly">True se le modifiche non si applicano</param>
        private CardPanelContext(Func<bool> disabled, Func<bool> readOnly)
        {
            this._disabled = disabled;
            this._readOnly = readOnly;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Contesto dei pannelli di sincronizzazione del wizard Remux
        /// </summary>
        /// <param name="draft">Bozza della configurazione</param>
        /// <param name="disabled">True se il wizard è bloccato</param>
        /// <param name="readOnly">True se il wizard non accetta modifiche</param>
        /// <returns>Contesto</returns>
        public static CardPanelContext ForRemux(RemuxConfigurationDraft draft, Func<bool> disabled, Func<bool> readOnly)
        {
            return new CardPanelContext(disabled, readOnly) { _draft = draft };
        }

        /// <summary>
        /// Contesto del pannello della card Traduzione
        /// </summary>
        /// <param name="translation">Card Traduzione</param>
        /// <returns>Contesto</returns>
        public static CardPanelContext ForTranslation(SubtitleTranslationOrchestrator translation)
        {
            return new CardPanelContext(() => translation.IsBusy, () => false) { _translation = translation };
        }

        /// <summary>
        /// Contesto dell'anteprima del dialogo Abbina a TVDB / TMDB
        /// </summary>
        /// <param name="match">Abbinamento del dialogo</param>
        /// <param name="records">File della card</param>
        /// <param name="titleTemplate">Modello del titolo</param>
        /// <param name="setTitleTemplate">Cambia il modello del titolo</param>
        /// <returns>Contesto</returns>
        public static CardPanelContext ForCatalog(Func<MediaCatalogMatch> match, Func<List<MkvMetadataRecord>> records, Func<string> titleTemplate, Action<string> setTitleTemplate)
        {
            return new CardPanelContext(() => false, () => false)
            {
                _catalogMatch = match,
                _catalogRecords = records,
                _titleTemplate = titleTemplate,
                _setTitleTemplate = setTitleTemplate
            };
        }

        /// <summary>
        /// Contesto della scelta del preset della card Metadata
        /// </summary>
        /// <param name="presetFiles">Preset della libreria, per percorso</param>
        /// <param name="presetPath">Percorso del preset scelto</param>
        /// <param name="setPresetPath">Sceglie un preset per percorso</param>
        /// <returns>Contesto</returns>
        public static CardPanelContext ForMetadata(Func<List<string>> presetFiles, Func<string> presetPath, Func<string, Task> setPresetPath)
        {
            return new CardPanelContext(() => false, () => false)
            {
                _presetFiles = presetFiles,
                _presetPath = presetPath,
                _setPresetPath = setPresetPath
            };
        }

        /// <summary>
        /// Contesto dei metodi della card Rinomina
        /// </summary>
        /// <param name="rename">Card Rinomina</param>
        /// <param name="matchCatalog">Apre l'abbinamento al catalogo</param>
        /// <returns>Contesto</returns>
        public static CardPanelContext ForRename(RenameOrchestrator rename, Func<Task<MediaCatalogRenameMatch>> matchCatalog)
        {
            return new CardPanelContext(() => rename.IsBusy, () => false) { _rename = rename, _matchRenameCatalog = matchCatalog };
        }

        /// <inheritdoc />
        public override void SetMuxKind(RemuxMuxKind kind)
        {
            this._draft.ChooseMuxKind(kind);
        }

        /// <inheritdoc />
        public override void EditSync(Action<IRemuxLangSettings> change)
        {
            change(this._draft.Options);
        }

        /// <inheritdoc />
        public override void SetTranslationName(string name)
        {
            TranslationTask task = this._translation.CurrentTask;
            this._translation.SetTaskData(name, task.SourceLanguage, task.TargetLanguage, task.Context);
        }

        /// <inheritdoc />
        public override void SetReviewMode(TranslationReviewMode mode)
        {
            this._translation.SetReviewMode(mode);
        }

        /// <inheritdoc />
        public override GlossaryImportResult ImportGlossary(string path)
        {
            return this._translation.ImportGlossary(path);
        }

        /// <inheritdoc />
        public override void RemoveImportedGlossary()
        {
            this._translation.RemoveImportedGlossary();
        }

        /// <inheritdoc />
        public override void SetModels(TranslationPhaseModels models, TranslationPhaseModels efforts, int parallelFiles)
        {
            this._translation.SetModels(models, efforts, parallelFiles);
        }

        /// <inheritdoc />
        public override void SetTitleTemplate(string template)
        {
            this._setTitleTemplate(template);
        }

        /// <inheritdoc />
        public override Task SetPresetAsync(string name)
        {
            string path = this._presetFiles().Find(file => Path.GetFileNameWithoutExtension(file) == name);
            return this._setPresetPath(path ?? "");
        }

        /// <inheritdoc />
        public override void AddRenameMethod(RenameMethod method)
        {
            this._rename.AddMethod(method);
        }

        /// <inheritdoc />
        public override void RemoveRenameMethod(int index)
        {
            this._rename.RemoveMethod(index);
        }

        /// <inheritdoc />
        public override void DuplicateRenameMethod(int index)
        {
            this._rename.DuplicateMethod(index);
        }

        /// <inheritdoc />
        public override void MoveRenameMethod(int index, int offset)
        {
            this._rename.MoveMethod(index, offset);
        }

        /// <inheritdoc />
        public override void SetPendingRenameMethod(RenameMethod method)
        {
            this._pendingRenameMethod = method;
            this._rename.ReadMediaInfo(method);
        }

        /// <inheritdoc />
        public override Task<MediaCatalogRenameMatch> MatchRenameCatalogAsync()
        {
            return this._matchRenameCatalog();
        }

        #endregion

        #region Proprietà

        /// <inheritdoc />
        public override bool Disabled
        {
            get { return this._disabled(); }
        }

        /// <inheritdoc />
        public override bool ReadOnly
        {
            get { return this._readOnly(); }
        }

        /// <inheritdoc />
        public override IRemuxLangSettings Sync
        {
            get { return this._draft.Options; }
        }

        /// <inheritdoc />
        public override RemuxMuxKind MuxKind
        {
            get { return this._draft.MuxKind; }
        }

        /// <inheritdoc />
        public override PanelFieldState SourceFillState
        {
            get { return PanelFieldState.Editable; }
        }

        /// <inheritdoc />
        public override List<string> SourceAudioLanguages
        {
            get { return this._draft.SourceAudioLanguages(); }
        }

        /// <inheritdoc />
        public override PanelFieldState CanvasState
        {
            get { return this._draft.Options.DeepAnalysis ? PanelFieldState.Editable : PanelFieldState.ReadOnly; }
        }

        /// <inheritdoc />
        public override string TranslationName
        {
            get { return this._translation.CurrentTask.Name; }
        }

        /// <inheritdoc />
        public override string TranslationSourceLanguage
        {
            get { return this._translation.CurrentTask.SourceLanguage; }
        }

        /// <inheritdoc />
        public override string TranslationTargetLanguage
        {
            get { return this._translation.CurrentTask.TargetLanguage; }
        }

        /// <inheritdoc />
        public override TranslationReviewMode ReviewMode
        {
            get { return this._translation.CurrentTask.Options.ReviewMode; }
        }

        /// <inheritdoc />
        public override bool ReviewModeLocked
        {
            get { return this._translation.Job != null; }
        }

        /// <inheritdoc />
        public override ImportedGlossaryInfo ImportedGlossary
        {
            get { return this._translation.CurrentTask.ImportedGlossary; }
        }

        /// <inheritdoc />
        public override bool CanImportGlossary
        {
            get { return this._translation.CanImportGlossary; }
        }

        /// <inheritdoc />
        public override TranslationPhaseModels Models
        {
            get { return this._translation.CurrentTask.Models; }
        }

        /// <inheritdoc />
        public override TranslationPhaseModels ReasoningEfforts
        {
            get { return this._translation.CurrentTask.ReasoningEfforts; }
        }

        /// <inheritdoc />
        public override TranslationPhaseModels JobModels
        {
            get { return this._translation.Job?.Models; }
        }

        /// <inheritdoc />
        public override TranslationPhaseModels JobReasoningEfforts
        {
            get { return this._translation.Job?.ReasoningEfforts; }
        }

        /// <inheritdoc />
        public override int MaxParallelFiles
        {
            get { return this._translation.CurrentTask.Options.MaxParallelFiles; }
        }

        /// <inheritdoc />
        public override MediaCatalogMatch CatalogMatch
        {
            get { return this._catalogMatch(); }
        }

        /// <inheritdoc />
        public override List<MkvMetadataRecord> CatalogRecords
        {
            get { return this._catalogRecords(); }
        }

        /// <inheritdoc />
        public override string TitleTemplate
        {
            get { return this._titleTemplate(); }
        }

        /// <inheritdoc />
        public override List<string> PresetNames
        {
            get { return this._presetFiles().ConvertAll(file => Path.GetFileNameWithoutExtension(file)); }
        }

        /// <inheritdoc />
        public override string PresetName
        {
            get { return string.IsNullOrEmpty(this._presetPath()) ? "" : Path.GetFileNameWithoutExtension(this._presetPath()); }
        }

        /// <inheritdoc />
        public override List<RenameMethod> RenameMethods
        {
            get { return this._rename.GetMethods(); }
        }

        /// <inheritdoc />
        public override RenameMethod PendingRenameMethod
        {
            get { return this._pendingRenameMethod; }
        }

        #endregion
    }
}
