using RemuxForge.Core.Configuration;
using RemuxForge.Core.Metadata;
using RemuxForge.Core.Models;
using RemuxForge.Core.Rename;
using RemuxForge.Core.Toolbox.Panels;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Pannello di configurazione di una fase del Project
    /// </summary>
    public enum ProjectPanelKind
    {
        /// <summary>
        /// Preparazione di una Lang: tipo di sincronizzazione, sincronizzazione, riempimento e canvas
        /// </summary>
        Lang,

        /// <summary>
        /// Traduzione di una riga «traduci»
        /// </summary>
        Translation,

        /// <summary>
        /// Anteprima del catalogo con il modello del titolo
        /// </summary>
        Catalog,

        /// <summary>
        /// Preset Metadata
        /// </summary>
        Preset,

        /// <summary>
        /// Metodi e pila della rinomina
        /// </summary>
        Rename
    }

    /// <summary>
    /// Pannelli del Project aperto: quelli che la tabella del risultato e la Rifinitura rendono pertinenti, nell'ordine delle fasi. Un
    /// pannello resta lo stesso finché resta pertinente, così tiene quello che si sta impostando
    /// </summary>
    public sealed class ProjectPanelSet
    {
        #region Variabili di classe

        /// <summary>
        /// Project aperto
        /// </summary>
        private readonly Func<Project> _project;

        /// <summary>
        /// Inventario degli episodi inclusi
        /// </summary>
        private readonly Func<ProjectInventory> _inventory;

        /// <summary>
        /// Applica e salva una modifica del Project
        /// </summary>
        private readonly Action<Action<Project>> _apply;

        /// <summary>
        /// True mentre il Project non accetta modifiche
        /// </summary>
        private readonly Func<bool> _busy;

        /// <summary>
        /// Pannelli già dati, per tipo e identificativo
        /// </summary>
        private readonly Dictionary<string, ProjectPanelContext> _panels;

        /// <summary>
        /// Avvisa che la lettura dei file Source con MediaInfo è finita: l'anteprima della rinomina va ridisegnata
        /// </summary>
        private readonly Action _sourcesRead;

        /// <summary>
        /// Lettura dei file Source chiesta dall'anteprima della rinomina, null se non ce n'è
        /// </summary>
        private Task _reading;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="project">Project aperto</param>
        /// <param name="inventory">Inventario degli episodi inclusi</param>
        /// <param name="apply">Applica e salva una modifica del Project</param>
        /// <param name="busy">True mentre il Project non accetta modifiche</param>
        /// <param name="sourcesRead">Avvisa che la lettura dei file Source con MediaInfo è finita</param>
        public ProjectPanelSet(Func<Project> project, Func<ProjectInventory> inventory, Action<Action<Project>> apply, Func<bool> busy, Action sourcesRead)
        {
            this._project = project;
            this._inventory = inventory;
            this._apply = apply;
            this._busy = busy;
            this._sourcesRead = sourcesRead;
            this._panels = new Dictionary<string, ProjectPanelContext>(StringComparer.Ordinal);
            this._reading = null;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Pannelli pertinenti: uno per Lang e uno per riga «traduci» il cui gruppo d'origine è negli episodi inclusi, che chiedono un
        /// inventario completo, poi sempre Catalogo, Preset Metadata e Rinomina, attivi o no
        /// </summary>
        /// <returns>Pannelli nell'ordine delle fasi</returns>
        public List<ProjectPanelContext> Panels()
        {
            Project project = this._project();
            ProjectInventory inventory = this._inventory();
            List<(ProjectPanelKind Kind, string Id)> keys = new List<(ProjectPanelKind Kind, string Id)>();
            if (project != null && inventory != null && inventory.Complete && inventory.EpisodeCount > 0)
            {
                keys.AddRange(project.Langs.Where(lang => !lang.Tracks).Select(lang => (ProjectPanelKind.Lang, lang.Id)));
                keys.AddRange(project.Rows.Where(row => row.Kind == ProjectRowKind.Translation)
                    .Where(row => project.Rows.Find(origin => origin.Id == row.TranslatedRowId) is ProjectResultRow origin && inventory.GroupOf(origin) != null)
                    .Select(row => (ProjectPanelKind.Translation, row.Id)));
            }
            if (project != null)
            {
                keys.Add((ProjectPanelKind.Catalog, ""));
                keys.Add((ProjectPanelKind.Preset, ""));
                keys.Add((ProjectPanelKind.Rename, ""));
            }

            List<ProjectPanelContext> panels = new List<ProjectPanelContext>();
            foreach ((ProjectPanelKind kind, string id) in keys)
            {
                string key = project.Id + "|" + kind + "|" + id;
                if (!this._panels.TryGetValue(key, out ProjectPanelContext panel))
                {
                    panel = new ProjectPanelContext(this, key, kind, id);
                    this._panels[key] = panel;
                }
                panels.Add(panel);
            }
            foreach (string stale in this._panels.Keys.Except(keys.Select(item => project.Id + "|" + item.Kind + "|" + item.Id)).ToList())
                this._panels.Remove(stale);

            return panels;
        }

        /// <summary>
        /// Legge in background i file Source con MediaInfo e, finita la lettura, avvisa; con una lettura già in corso non fa nulla
        /// </summary>
        /// <param name="paths">File Source da leggere</param>
        internal void ReadSources(List<string> paths)
        {
            if (this._reading != null && !this._reading.IsCompleted)
                return;
            this._reading = ProjectSourceMediaInfo.Instance.ReadAsync(paths).ContinueWith(_ => this._sourcesRead(), TaskScheduler.Default);
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Project aperto
        /// </summary>
        internal Project Project
        {
            get { return this._project(); }
        }

        /// <summary>
        /// Inventario degli episodi inclusi
        /// </summary>
        internal ProjectInventory Inventory
        {
            get { return this._inventory(); }
        }

        /// <summary>
        /// Applica e salva una modifica del Project
        /// </summary>
        internal Action<Action<Project>> Apply
        {
            get { return this._apply; }
        }

        /// <summary>
        /// True mentre il Project non accetta modifiche
        /// </summary>
        internal bool Busy
        {
            get { return this._busy(); }
        }

        #endregion
    }

    /// <summary>
    /// Contesto di un pannello del Project: legge i valori salvati del suo input o della sua rifinitura e scrive ogni modifica nel
    /// Project. Le anteprime di catalogo, preset e rinomina lavorano sui file attesi dall'Assemblaggio
    /// </summary>
    public sealed class ProjectPanelContext : PanelContext
    {
        #region Variabili di classe

        /// <summary>
        /// Pannelli del Project
        /// </summary>
        private readonly ProjectPanelSet _set;

        /// <summary>
        /// Metodo della rinomina che si sta impostando
        /// </summary>
        private RenameMethod _pendingRenameMethod;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="set">Pannelli del Project</param>
        /// <param name="key">Chiave del pannello, unica fra i Project</param>
        /// <param name="kind">Pannello</param>
        /// <param name="id">Lang o riga del tradotto, vuoto per la Rifinitura</param>
        internal ProjectPanelContext(ProjectPanelSet set, string key, ProjectPanelKind kind, string id)
        {
            this._set = set;
            this.Key = key;
            this.Kind = kind;
            this.Id = id;
            this._pendingRenameMethod = null;
        }

        #endregion

        #region Metodi pubblici

        /// <inheritdoc />
        public override string FieldName(string field)
        {
            return field + "-" + this.Kind + this.Id;
        }

        /// <inheritdoc />
        public override void SetMuxKind(RemuxMuxKind kind)
        {
            this.EditLang(lang => lang.SetMuxKind(kind));
        }

        /// <inheritdoc />
        public override void EditSync(Action<IRemuxLangSettings> change)
        {
            this.EditLang(change);
        }

        /// <inheritdoc />
        public override void SetTranslationName(string name)
        {
            this.EditTranslation(translation => translation.Name = (name ?? "").Trim());
        }

        /// <inheritdoc />
        public override void SetReviewMode(TranslationReviewMode mode)
        {
            this.EditTranslation(translation => translation.ReviewMode = mode);
        }

        /// <inheritdoc />
        public override GlossaryImportResult ImportGlossary(string path)
        {
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException))
                    throw;
                return new GlossaryImportResult().Fail(GlossaryFile.FILE_INVALID, "", ex.Message);
            }

            GlossaryImportResult result = GlossaryFile.Import(bytes, this.TranslationSourceLanguage, this.TranslationTargetLanguage);
            if (result.Glossary == null)
                return result;

            ImportedGlossaryInfo info = new ImportedGlossaryInfo
            {
                FileName = Path.GetFileName(path),
                Sha256 = TranslationFilePreparer.ComputeSha256(bytes),
                ImportedAt = DateTimeOffset.Now,
                TermCount = result.Glossary.Terms.FindAll(term => term.Origin == GlossaryOrigin.Import).Count,
                CharacterCount = result.Glossary.Characters.FindAll(character => character.Origin == GlossaryOrigin.Import).Count,
                AddressingCount = result.Glossary.Addressing.FindAll(addressing => addressing.Origin == GlossaryOrigin.Import).Count
            };
            this.EditTranslation(translation =>
            {
                translation.Glossary = info;
                translation.GlossaryContent = bytes;
            });
            return result;
        }

        /// <inheritdoc />
        public override void RemoveImportedGlossary()
        {
            this.EditTranslation(translation =>
            {
                translation.Glossary = null;
                translation.GlossaryContent = null;
            });
        }

        /// <inheritdoc />
        public override void SetModels(TranslationPhaseModels models, TranslationPhaseModels efforts, int parallelFiles)
        {
            this.EditTranslation(translation =>
            {
                translation.Models = models;
                translation.ReasoningEfforts = efforts;
                translation.MaxParallelFiles = parallelFiles;
            });
        }

        /// <inheritdoc />
        public override void SetEncoding(string key, string encoding)
        {
            this.EditTranslation(translation =>
            {
                if (string.IsNullOrEmpty(encoding) || encoding == SubtitleTranslationDocument.DEFAULT_ENCODING)
                    translation.FileEncodings.Remove(key);
                else
                    translation.FileEncodings[key] = encoding;
            });
        }

        /// <inheritdoc />
        public override void SetTitleTemplate(string template)
        {
            this._set.Apply(project =>
            {
                if (project.Catalog != null)
                    project.Catalog.TitleTemplate = template ?? "";
            });
        }

        /// <inheritdoc />
        public override Task SetPresetAsync(string name)
        {
            this._set.Apply(project => project.PresetName = name ?? "");
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public override MkvMetadataRecord PreviewPreset(MkvMetadataRecord file)
        {
            MetadataPresetService service = new MetadataPresetService(AppSettingsService.Instance.ConfigFolder);
            string path = service.ListPresetFiles().Find(item => Path.GetFileNameWithoutExtension(item) == this.PresetName);
            if (path == null)
                return null;
            return new MetadataPipelineEvaluator().Preview(file, service.Load(path), MkvMetadataOutputPolicy.Overwrite);
        }

        /// <inheritdoc />
        public override void AddRenameMethod(RenameMethod method)
        {
            this._set.Apply(project => project.Rename.Methods.Add(ProjectRenameConfiguration.Stored(method)));
        }

        /// <inheritdoc />
        public override void RemoveRenameMethod(int index)
        {
            this._set.Apply(project =>
            {
                if (index >= 0 && index < project.Rename.Methods.Count)
                    project.Rename.Methods.RemoveAt(index);
            });
        }

        /// <inheritdoc />
        public override void DuplicateRenameMethod(int index)
        {
            this._set.Apply(project =>
            {
                if (index >= 0 && index < project.Rename.Methods.Count)
                    project.Rename.Methods.Insert(index + 1, project.Rename.Methods[index].Clone());
            });
        }

        /// <inheritdoc />
        public override void MoveRenameMethod(int index, int offset)
        {
            this._set.Apply(project =>
            {
                List<RenameMethod> methods = project.Rename.Methods;
                int other = index + offset;
                if (index < 0 || index >= methods.Count || other < 0 || other >= methods.Count)
                    return;

                (methods[index], methods[other]) = (methods[other], methods[index]);
            });
        }

        /// <inheritdoc />
        public override void SetPendingRenameMethod(RenameMethod method)
        {
            this._pendingRenameMethod = method;
        }

        /// <summary>
        /// Anteprima della rinomina sui file attesi: la pila salvata e, in coda, il metodo che si sta impostando, entrambi con i valori
        /// correnti dell'abbinamento al catalogo del Project. I segnaposto tecnici vengono dalla tabella del risultato: tracce tenute
        /// dell'episodio con la loro conversione, video del Source o del profilo di ricodifica. Il formato HDR del video copiato viene dal
        /// Source letto con MediaInfo, in background; finché la lettura non finisce, e sempre con la ricodifica, vale
        /// RenameMediaPlaceholders.PENDING e lo calcola la rinomina sul file finito
        /// </summary>
        /// <returns>Una riga per file atteso, nell'ordine degli episodi</returns>
        public List<RenamePreviewItem> RenamePreview()
        {
            Project project = this._set.Project;
            List<ProjectExpectedFile> files = ProjectExpectedFile.Build(project, this._set.Inventory);
            MediaCatalogRenameMatch catalog = this.RenameCatalog;
            List<RenameMethod> methods = project.Rename.ToMethods(catalog?.Title ?? "", catalog?.Values ?? new Dictionary<string, Dictionary<string, string>>());
            if (this._pendingRenameMethod != null)
            {
                RenameMethod pending = this._pendingRenameMethod.Clone();
                if (pending.MethodType == RenameMethodType.Catalog)
                {
                    pending.CatalogTitle = catalog?.Title ?? "";
                    pending.CatalogValues = catalog?.Values ?? new Dictionary<string, Dictionary<string, string>>();
                }
                methods.Add(pending);
            }
            EncodingProfile profile = project.Reencode ? AppSettingsService.Instance.GetProfile(project.EncodingProfileName) : null;
            bool hdr = !project.Reencode && RenameMediaPlaceholders.Uses(methods, RenameMediaPlaceholders.HDR);
            List<string> unread = new List<string>();
            List<RenameFileEntry> entries = new List<RenameFileEntry>();
            foreach (ProjectExpectedFile file in files)
            {
                MkvMetadataFileInfo source = null;
                string error = "";
                if (hdr && !ProjectSourceMediaInfo.Instance.TryGet(file.Element.SourcePath, out source, out error))
                    unread.Add(file.Element.SourcePath);
                // Un Source che MediaInfo non legge lascia l'episodio com'è, come un file risultato non letto nella rinomina vera
                entries.Add(new RenameFileEntry
                {
                    FullPath = file.Path,
                    Name = Path.GetFileName(file.Path),
                    MediaInfo = file.ToMediaInfo(profile, source),
                    MediaInfoError = error
                });
            }
            if (unread.Count > 0)
                this._set.ReadSources(unread);
            return RenameEngine.GeneratePreview(entries, methods);
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Applica una modifica alla Lang del pannello
        /// </summary>
        /// <param name="change">Modifica</param>
        private void EditLang(Action<ProjectLang> change)
        {
            this._set.Apply(project =>
            {
                ProjectLang lang = project.Langs.Find(item => item.Id == this.Id);
                if (lang != null)
                    change(lang);
            });
        }

        /// <summary>
        /// Applica una modifica alla traduzione del pannello
        /// </summary>
        /// <param name="change">Modifica</param>
        private void EditTranslation(Action<ProjectTranslation> change)
        {
            this._set.Apply(project =>
            {
                ProjectResultRow row = project.Rows.Find(item => item.Id == this.Id && item.Kind == ProjectRowKind.Translation);
                if (row != null)
                    change(row.Translation);
            });
        }


        /// <summary>
        /// True se la Lang del pannello porta nel risultato tracce di un tipo: righe tenute dei suoi gruppi o suoi tradotti
        /// </summary>
        /// <param name="type">audio o subtitles</param>
        /// <returns>True con almeno una riga</returns>
        private bool HasKept(string type)
        {
            Project project = this._set.Project;
            ProjectInventory inventory = this._set.Inventory;
            return project.Rows.Exists(row => row.Kept && row.InputId == this.Id && (row.Kind == ProjectRowKind.Group
                ? inventory.GroupOf(row)?.Group.Type == type
                : row.Kind == ProjectRowKind.Translation && type == "subtitles"));
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Chiave del pannello, unica fra i Project
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// Pannello
        /// </summary>
        public ProjectPanelKind Kind { get; }

        /// <summary>
        /// Lang o riga del tradotto, vuoto per la Rifinitura
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// Lang del pannello di Preparazione, null per gli altri
        /// </summary>
        public ProjectLang Lang
        {
            get { return this.Kind == ProjectPanelKind.Lang ? this._set.Project.Langs.Find(item => item.Id == this.Id) : null; }
        }

        /// <summary>
        /// Riga del tradotto del pannello Traduzione, null per gli altri
        /// </summary>
        public ProjectResultRow TranslationRow
        {
            get { return this.Kind == ProjectPanelKind.Translation ? this._set.Project.Rows.Find(item => item.Id == this.Id) : null; }
        }

        /// <summary>
        /// Gruppo d'origine del pannello Traduzione, null per gli altri
        /// </summary>
        public ProjectTrackGroup TranslationOrigin
        {
            get
            {
                ProjectResultRow row = this.TranslationRow;
                ProjectResultRow origin = row != null ? this._set.Project.Rows.Find(item => item.Id == row.TranslatedRowId) : null;
                return origin != null ? this._set.Inventory?.GroupOf(origin) : null;
            }
        }

        /// <summary>
        /// File attesi dall'Assemblaggio, come record della card Metadata
        /// </summary>
        public List<MkvMetadataRecord> ExpectedRecords
        {
            get { return ProjectExpectedFile.Build(this._set.Project, this._set.Inventory).Select(file => file.ToMetadataRecord()).ToList(); }
        }

        /// <summary>
        /// True mentre il Project non accetta modifiche, e nel Catalogo senza un titolo abbinato: il modello del titolo si salva con l'abbinamento
        /// </summary>
        public override bool Disabled
        {
            get { return this._set.Busy || (this.Kind == ProjectPanelKind.Catalog && this._set.Project.Catalog == null); }
        }

        /// <inheritdoc />
        public override bool ReadOnly
        {
            get { return this._set.Busy; }
        }

        /// <inheritdoc />
        public override IRemuxLangSettings Sync
        {
            get { return this.Lang; }
        }

        /// <inheritdoc />
        public override RemuxMuxKind MuxKind
        {
            get { return this.Lang?.MuxKind ?? RemuxMuxKind.Simple; }
        }

        /// <inheritdoc />
        public override PanelFieldState SourceFillState
        {
            get { return this.HasKept("audio") ? PanelFieldState.Editable : PanelFieldState.Absent; }
        }

        /// <inheritdoc />
        public override PanelFieldState CanvasState
        {
            get { return this.MuxKind != RemuxMuxKind.Simple && this.HasKept("subtitles") ? PanelFieldState.Editable : PanelFieldState.Absent; }
        }

        /// <inheritdoc />
        public override List<string> SourceFillLanguages
        {
            get
            {
                return this._set.Inventory.Groups.Where(group => group.InputId == Project.SOURCE_INPUT_ID && group.Group.Type == "audio" && !string.IsNullOrEmpty(group.Group.Language))
                    .Select(group => group.Group.Language).Distinct(StringComparer.Ordinal).ToList();
            }
        }

        /// <inheritdoc />
        public override string TranslationName
        {
            get { return this.TranslationRow?.Translation.Name ?? ""; }
        }

        /// <inheritdoc />
        public override string TranslationSourceLanguage
        {
            get { return this.TranslationOrigin?.Group.Language ?? ""; }
        }

        /// <inheritdoc />
        public override string TranslationTargetLanguage
        {
            get { return this.TranslationRow?.Language ?? ""; }
        }

        /// <inheritdoc />
        public override TranslationReviewMode ReviewMode
        {
            get { return this.TranslationRow?.Translation.ReviewMode ?? TranslationReviewMode.Full; }
        }

        /// <inheritdoc />
        public override ImportedGlossaryInfo ImportedGlossary
        {
            get { return this.TranslationRow?.Translation.Glossary; }
        }

        /// <inheritdoc />
        public override bool CanImportGlossary
        {
            get { return true; }
        }

        /// <inheritdoc />
        public override PanelFieldState TranslationCommandsState
        {
            get { return PanelFieldState.Editable; }
        }

        /// <inheritdoc />
        public override TranslationPhaseModels Models
        {
            get { return this.TranslationRow?.Translation.Models; }
        }

        /// <inheritdoc />
        public override TranslationPhaseModels ReasoningEfforts
        {
            get { return this.TranslationRow?.Translation.ReasoningEfforts; }
        }

        /// <inheritdoc />
        public override int MaxParallelFiles
        {
            get { return this.TranslationRow?.Translation.MaxParallelFiles ?? TranslationTaskOptions.DEFAULT_PARALLEL_FILES; }
        }

        /// <inheritdoc />
        public override List<PanelEncodingFile> EncodingFiles
        {
            get
            {
                Project project = this._set.Project;
                ProjectTranslation translation = this.TranslationRow?.Translation;
                ProjectTrackGroup origin = this.TranslationOrigin;
                List<PanelEncodingFile> files = new List<PanelEncodingFile>();
                if (translation == null || origin == null)
                    return files;

                foreach (ProjectElement element in project.Elements.Where(item => item.Included && origin.Group.Members.Any(member => member.PairKey == item.Id)))
                {
                    string label = project.EpisodeLabel(element);
                    files.Add(new PanelEncodingFile(element.Id, label.Length > 0 ? label : Path.GetFileName(element.SourcePath),
                        translation.FileEncodings.GetValueOrDefault(element.Id, SubtitleTranslationDocument.DEFAULT_ENCODING)));
                }

                return files;
            }
        }

        /// <inheritdoc />
        public override MediaCatalogMatch CatalogMatch
        {
            get
            {
                // Senza un titolo abbinato l'anteprima non ha file su cui il catalogo scrive
                Dictionary<string, string> paths = ProjectExpectedFile.Build(this._set.Project, this._set.Inventory).ToDictionary(file => file.Element.Id, file => file.Path, StringComparer.Ordinal);
                return this._set.Project.Catalog?.ToMatch(id => paths.GetValueOrDefault(id, "")) ?? new MediaCatalogMatch(MediaCatalogProvider.Tvdb, (MediaCatalogSeries)null, new List<MediaCatalogMatchRow>());
            }
        }

        /// <inheritdoc />
        public override List<MkvMetadataRecord> CatalogRecords
        {
            get { return this.ExpectedRecords; }
        }

        /// <inheritdoc />
        public override string TitleTemplate
        {
            get { return this._set.Project.Catalog?.TitleTemplate ?? ""; }
        }

        /// <inheritdoc />
        public override List<string> PresetNames
        {
            get
            {
                return new MetadataPresetService(AppSettingsService.Instance.ConfigFolder).ListPresetFiles().Select(Path.GetFileNameWithoutExtension).ToList();
            }
        }

        /// <inheritdoc />
        public override string PresetName
        {
            get { return this._set.Project.PresetName; }
        }

        /// <inheritdoc />
        public override List<MkvMetadataRecord> PresetPreviewFiles
        {
            get { return this.ExpectedRecords; }
        }

        /// <inheritdoc />
        public override List<RenameMethod> RenameMethods
        {
            get { return new List<RenameMethod>(this._set.Project.Rename.Methods); }
        }

        /// <inheritdoc />
        public override RenameMethod PendingRenameMethod
        {
            get { return this._pendingRenameMethod; }
        }

        /// <inheritdoc />
        public override MediaCatalogRenameMatch RenameCatalog
        {
            get
            {
                Project project = this._set.Project;
                ProjectCatalogMatch catalog = project.Catalog;
                if (catalog == null)
                    return null;

                MediaCatalogRenameMatch match = new MediaCatalogRenameMatch(catalog.Movie != null ? MediaCatalogKind.Movie : MediaCatalogKind.Series, catalog.Title);
                foreach (ProjectExpectedFile file in ProjectExpectedFile.Build(project, this._set.Inventory))
                {
                    Dictionary<string, string> values = catalog.RenameValues(file.Element.Id);
                    if (values != null)
                        match.Values[file.Path] = values;
                }

                return match;
            }
        }

        /// <inheritdoc />
        public override PanelFieldState RenameCatalogState
        {
            get { return PanelFieldState.ReadOnly; }
        }

        /// <inheritdoc />
        public override RenameMethodType InitialRenameMethodType
        {
            get { return RenameMethodType.Catalog; }
        }

        #endregion
    }
}
