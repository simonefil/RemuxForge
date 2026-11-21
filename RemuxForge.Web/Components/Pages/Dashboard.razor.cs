using RemuxForge.Core.Configuration;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Media;
using RemuxForge.Core.Metadata;
using RemuxForge.Core.Models;
using RemuxForge.Core.Toolbox.Projects;
using RemuxForge.Core.Tools;
using RemuxForge.Web.Components.Metadata;
using RemuxForge.Web.Components.Shared;
using RemuxForge.Web.Components.Remux;
using RemuxForge.Web.Components.Split;
using RemuxForge.Web.Components.Toolbox;
using RemuxForge.Web.Components.Toolbox.Projects;
using RemuxForge.Web.Services;
using RemuxForge.Web.Services.Toolbox;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Radzen;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RemuxForge.Web.Components.Pages
{
    /// <summary>
    /// Pagina principale Dashboard - dashboard operativa
    /// </summary>
    public partial class Dashboard : IAsyncDisposable
    {
        #region Servizi iniettati

        /// <summary>
        /// Runtime JS per interop
        /// </summary>
        [Inject]
        private IJSRuntime JsRuntime { get; set; }

        /// <summary>
        /// Servizio dialog Radzen
        /// </summary>
        [Inject]
        private DialogService DialogService { get; set; }

        /// <summary>
        /// Servizio notifiche Radzen
        /// </summary>
        [Inject]
        private NotificationService NotificationService { get; set; }

        /// <summary>
        /// Servizio menu contestuale Radzen
        /// </summary>
        [Inject]
        private ContextMenuService ContextMenuService { get; set; }

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Lista record episodi correnti (letta dall'orchestratore)
        /// </summary>
        private List<FileProcessingRecord> _records;

        /// <summary>
        /// Lista record split correnti
        /// </summary>
        private List<MkvSplitRecord> _splitRecords;

        /// <summary>
        /// True quando l'editor visuale dei segmenti Split è aperto
        /// </summary>
        private bool _showSplitEditor;

        /// <summary>
        /// Record Split aperto nell'editor visuale
        /// </summary>
        private MkvSplitRecord _splitEditorRecord;

        /// <summary>
        /// Indice del record Split aperto nell'editor visuale
        /// </summary>
        private int _splitEditorIndex = -1;

        /// <summary>Impedisce reset duplicati durante preparazione e applicazione della regola del file.</summary>
        private bool _splitResetInProgress;

        /// <summary>
        /// Lista record metadata correnti
        /// </summary>
        private List<MkvMetadataRecord> _metadataRecords;

        /// <summary>
        /// True mentre è aperta la conferma che precede un'operazione Metadata o Split: un secondo click non ne apre un'altra
        /// </summary>
        private bool _operationConfirming;

        /// <summary>
        /// Lista preset metadata disponibili
        /// </summary>
        private List<string> _metadataPresetFiles;

        /// <summary>
        /// Record selezionato per il pannello dettaglio
        /// </summary>
        private FileProcessingRecord _selectedRecord;

        /// <summary>
        /// Record split selezionato
        /// </summary>
        private MkvSplitRecord _selectedSplitRecord;

        /// <summary>
        /// Record metadata selezionato
        /// </summary>
        private MkvMetadataRecord _selectedMetadataRecord;

        /// <summary>
        /// Indici episodi selezionati in modalità multi-select
        /// </summary>
        private RowSelectionState _selection;

        /// <summary>
        /// Selezione multipla della griglia Split
        /// </summary>
        private RowSelectionState _splitSelection;

        /// <summary>
        /// Tema corrente
        /// </summary>
        private string _currentTheme;

        /// <summary>
        /// Lingua corrente
        /// </summary>
        private string _currentLanguage;

        /// <summary>
        /// Identificativo della card aperta; null quando è aperta la home
        /// </summary>
        private string _currentCardId;

        /// <summary>
        /// Card appena chiusa con «Home», che riprende il fuoco quando la home è disegnata
        /// </summary>
        private string _homeFocusCardId;

        /// <summary>
        /// Contenitore della pagina della card tool aperta; la sua istanza fornisce i comandi del tool
        /// </summary>
        private DynamicComponent _toolPageHost;

        /// <summary>
        /// Flag: mostra dialog configurazione
        /// </summary>
        private bool _showConfig;
        private RemuxTrackUiState _remuxTrackUiState;
        private RemuxMuxKind _remuxMuxKind;
        private RemuxPreviewRequest _remuxPreviewRequest;
        private RemuxPreviewSnapshot _remuxPreviewSnapshot;
        private string _remuxPresetName = "";

        /// <summary>
        /// Flag: mostra dialog preset metadata
        /// </summary>
        private bool _showMetadataPreset;

        /// <summary>
        /// Flag: mostra browser path metadata
        /// </summary>
        private bool _showMetadataPathBrowse;

        /// <summary>
        /// Flag: mostra dettaglio metadata mappato
        /// </summary>
        private bool _showMetadataMappedInfo;

        /// <summary>
        /// Flag: mostra editor manuale metadata
        /// </summary>
        private bool _showMetadataManualEdit;

        /// <summary>
        /// Flag: mostra dialog percorsi tool
        /// </summary>
        private bool _showToolPaths;

        /// <summary>
        /// Flag: mostra dialog impostazioni AI
        /// </summary>
        private bool _showAiSettings;

        /// <summary>
        /// Flag: mostra dialog impostazioni dei cataloghi media
        /// </summary>
        private bool _showMediaCatalogSettings;

        /// <summary>
        /// Flag: mostra dialog di abbinamento al catalogo media
        /// </summary>
        private bool _showMediaCatalogMatch;

        /// <summary>
        /// Flag: mostra wizard preset Metadata con AI
        /// </summary>
        private bool _showMetadataAiWizard;

        /// <summary>
        /// True se l'AI è configurata con un account collegato o una API key
        /// </summary>
        private bool _aiConfigured;

        /// <summary>
        /// Flag: mostra dialog impostazioni audio
        /// </summary>
        private bool _showAudioSettings;

        /// <summary>
        /// Flag: mostra dialog impostazioni avanzate
        /// </summary>
        private bool _showAdvancedSettings;

        /// <summary>
        /// Flag: mostra dialog delay
        /// </summary>
        private bool _showDelay;

        /// <summary>
        /// Flag: mostra dialog unione parti Split
        /// </summary>
        private bool _showSplitJoin;

        /// <summary>
        /// Flag: mostra editor visuale EditMap
        /// </summary>
        private bool _showEditMapEditor;

        /// <summary>
        /// Snapshot del record aperto nell'editor EditMap
        /// </summary>
        private FileProcessingRecord _editMapRecord;

        /// <summary>
        /// Indice originale del record aperto nell'editor EditMap
        /// </summary>
        private int _editMapRecordIndex;

        /// <summary>
        /// Flag: mostra dialog profili encoding
        /// </summary>
        private bool _showEncodingProfiles;

        /// <summary>
        /// Flag: mostra dialog info
        /// </summary>
        private bool _showInfo;

        /// <summary>
        /// Flag: mostra dialog licenze
        /// </summary>
        private bool _showLicenses;

        /// <summary>
        /// Flag: mostra context menu episodio
        /// </summary>
        private bool _showContextMenu;

        /// <summary>
        /// Comandi del context menu corrente
        /// </summary>
        private List<UiCommandDefinition> _contextMenuCommands;

        /// <summary>
        /// Flag: mostra dialog mediainfo
        /// </summary>
        private bool _showMediaInfo;

        /// <summary>
        /// Modulo JS interop importato
        /// </summary>
        private IJSObjectReference _jsModule;

        /// <summary>
        /// Riferimento .NET per callback da JS
        /// </summary>
        private DotNetObjectReference<Dashboard> _dotNetRef;

        #endregion

        #region Ciclo di vita

        /// <summary>
        /// Inizializzazione componente
        /// </summary>
        protected override void OnInitialized()
        {
            this._currentTheme = AppSettingsService.Instance.Settings.Ui.Theme;
            this._currentLanguage = AppText.NormalizeLanguage(AppSettingsService.Instance.Settings.Ui.Language);
            if (string.IsNullOrEmpty(this._currentLanguage))
                this._currentLanguage = AppText.LANG_EN;

            // All'avvio si apre sempre la home: l'ultima card usata è soltanto evidenziata
            this._currentCardId = null;

            this._showConfig = false;
            this._showMetadataPreset = false;
            this._showMetadataPathBrowse = false;
            this._showMetadataMappedInfo = false;
            this._showMetadataManualEdit = false;
            this._showToolPaths = false;
            this._showAiSettings = false;
            this._showMediaCatalogSettings = false;
            this._showMediaCatalogMatch = false;
            this._showMetadataAiWizard = false;
            this._showAudioSettings = false;
            this._showAdvancedSettings = false;
            this._showDelay = false;
            this._showEditMapEditor = false;
            this._editMapRecord = null;
            this._editMapRecordIndex = -1;
            this._showEncodingProfiles = false;
            this._showInfo = false;
            this._showLicenses = false;
            this._showContextMenu = false;
            this._contextMenuCommands = new List<UiCommandDefinition>();
            this._showMediaInfo = false;
            this._selection = new RowSelectionState();
            this._splitSelection = new RowSelectionState();

            // Il contesto del Project vive col circuito: una card Metadata, Rinomina, Estrazione o Traduzione rimasta sui file di un
            // Project di un circuito chiuso torna com'era
            this.MetadataOrchestrator.LeavePlannedFiles();
            this.RenameOrchestrator.LeaveProjectFiles();
            this.TrackExtractionOrchestrator.LeaveProjectFiles();
            this.SubtitleTranslationOrchestrator.LeaveProjectSettings();

            // Carica stato corrente dall'orchestratore
            this._records = this.Orchestrator.GetRecords();
            this._remuxMuxKind = RemuxPresetUiHelper.MuxKindOf(this.Orchestrator.CurrentOptions);
            this._splitRecords = this.SplitOrchestrator.GetRecords();
            this._metadataRecords = this.MetadataOrchestrator.GetRecords();
            this._metadataPresetFiles = this.MetadataOrchestrator.GetPresetFiles();
            this.RefreshAiConfigured();
            this.SyncSelectedFromOrchestrator();
            this.SyncSelectedFromSplitOrchestrator();
            this.SyncSelectedFromMetadataOrchestrator();

            // Sottoscrivi eventi orchestratore: log e avanzamento sono comuni a tutte le card
            foreach (ToolboxCard card in this.ToolboxCatalog.Cards)
            {
                MediaOrchestratorBase orchestrator = this.ToolboxCatalog.GetOrchestrator(card);
                orchestrator.OnLog += this.HandleLog;
                orchestrator.OnProgressChanged += this.HandleProgressChanged;
            }
            this.Orchestrator.OnRecordsChanged += this.HandleRecordsChanged;
            this.SplitOrchestrator.OnRecordsChanged += this.HandleSplitRecordsChanged;
            this.SplitOrchestrator.OnAnalysisCompleted += this.HandleSplitAnalysisCompleted;
            this.SplitOrchestrator.OnSplitCompleted += this.HandleSplitCompleted;
            this.SplitOrchestrator.OnOperationFailed += this.HandleSplitOperationFailed;
            this.SplitOrchestrator.OnJoinCompleted += this.HandleSplitJoinCompleted;
            this.MetadataOrchestrator.OnRecordsChanged += this.HandleMetadataRecordsChanged;
            this.MetadataOrchestrator.OnAnalysisCompleted += this.HandleMetadataAnalysisCompleted;
            this.MetadataOrchestrator.OnApplyCompleted += this.HandleMetadataApplyCompleted;
            this.MetadataOrchestrator.OnOperationFailed += this.HandleMetadataOperationFailed;
            this.AiAuthService.OnStateChanged += this.HandleAiStateChanged;
            this.ContextMenuService.OnClose += this.HandleContextMenuClosed;
            this.ProjectCardContext.OpenRequested += this.HandleProjectOpenRequested;
        }

        /// <summary>
        /// Importa modulo JS e inizializza tastiera e tema dopo il primo render
        /// </summary>
        /// <param name="firstRender">True se primo render</param>
        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (this._splitReturnFocus && !this._showSplitEditor && this._currentCardId == Options.MODE_SPLIT)
            {
                this._splitReturnFocus = false;
                await this._splitWorkspaceRoot.FocusAsync(true);
            }
            if (this._homeFocusCardId != null && this._currentCardId == null && this._jsModule != null)
            {
                string cardId = this._homeFocusCardId;
                this._homeFocusCardId = null;
                await this._jsModule.InvokeVoidAsync("focusToolboxCard", cardId);
            }
            if (firstRender)
            {
                // Importa modulo JS interop
                this._jsModule = await this.JsRuntime.InvokeAsync<IJSObjectReference>("import", "./js/interop.js");

                // Cattura tastiera via JS
                this._dotNetRef = DotNetObjectReference.Create(this);
                if (!(this._showConfig && (this._currentCardId == Options.MODE_REMUX || this._currentCardId == Options.MODE_SPLIT)))
                    await this._jsModule.InvokeVoidAsync("captureKeyboard", this._dotNetRef);
                await this._jsModule.InvokeVoidAsync("interceptExternalLinks");

                // Carica tema da AppSettings e applica tramite Radzen
                this._currentTheme = AppSettingsService.Instance.Settings.Ui.Theme;
                this.ThemeService.SetTheme(this._currentTheme);
                await this._jsModule.InvokeVoidAsync("setLanguage", this._currentLanguage);
                this.StateHasChanged();
            }
        }

        /// <summary>
        /// Cleanup sottoscrizioni e risorse JS
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            // Rimuovi sottoscrizioni eventi
            if (this.Orchestrator != null)
            {
                foreach (ToolboxCard card in this.ToolboxCatalog.Cards)
                {
                    MediaOrchestratorBase orchestrator = this.ToolboxCatalog.GetOrchestrator(card);
                    orchestrator.OnLog -= this.HandleLog;
                    orchestrator.OnProgressChanged -= this.HandleProgressChanged;
                }
                this.Orchestrator.OnRecordsChanged -= this.HandleRecordsChanged;
                this.SplitOrchestrator.OnRecordsChanged -= this.HandleSplitRecordsChanged;
                this.SplitOrchestrator.OnAnalysisCompleted -= this.HandleSplitAnalysisCompleted;
                this.SplitOrchestrator.OnSplitCompleted -= this.HandleSplitCompleted;
                this.SplitOrchestrator.OnOperationFailed -= this.HandleSplitOperationFailed;
                this.SplitOrchestrator.OnJoinCompleted -= this.HandleSplitJoinCompleted;
                this.MetadataOrchestrator.OnRecordsChanged -= this.HandleMetadataRecordsChanged;
                this.MetadataOrchestrator.OnAnalysisCompleted -= this.HandleMetadataAnalysisCompleted;
                this.MetadataOrchestrator.OnApplyCompleted -= this.HandleMetadataApplyCompleted;
                this.MetadataOrchestrator.OnOperationFailed -= this.HandleMetadataOperationFailed;
                this.AiAuthService.OnStateChanged -= this.HandleAiStateChanged;
            }

            if (this.ContextMenuService != null)
                this.ContextMenuService.OnClose -= this.HandleContextMenuClosed;
            this.ProjectCardContext.OpenRequested -= this.HandleProjectOpenRequested;

            // Dispose riferimento .NET per JS interop
            if (this._dotNetRef != null)
                this._dotNetRef.Dispose();

            // Rilascia handler tastiera e dispose modulo JS
            if (this._jsModule != null)
            {
                try
                {
                    await this._jsModule.InvokeVoidAsync("releaseKeyboard");
                }
                catch
                {
                    // Ignora errori durante dispose (circuito chiuso)
                }

                try
                {
                    await this._jsModule.DisposeAsync();
                }
                catch
                {
                    // Ignora errori durante dispose (circuito chiuso)
                }
            }
        }

        #endregion

        #region Gestori eventi

        /// <summary>
        /// Gestisce messaggio log dall'orchestratore
        /// </summary>
        /// <param name="message">Messaggio log</param>
        private void HandleLog(string message)
        {
            // Il log è già accumulato nell'orchestratore, forza solo il re-render
            this.InvokeAsync(() => this.StateHasChanged());
        }

        /// <summary>
        /// Riassume in un toast l'esito dell'analisi Split e gli avvisi dei piani
        /// </summary>
        /// <param name="summary">Riassunto dell'analisi conclusa</param>
        private void HandleSplitAnalysisCompleted(SplitOrchestrator.OperationSummary summary)
        {
            this.InvokeAsync(() =>
            {
                if (summary == null)
                    return;

                // La revisione resta aperta solo se un piano è da correggere o ha avvisi, altrimenti si va alla griglia
                if (this._splitReviewStage == "analyze")
                    this._splitReviewStage = SplitReviewGate.RequiresReview(this.SplitOrchestrator.GetRecords()) ? "ready" : null;
                NotificationSeverity severity = summary.Failed > 0 || summary.Stopped ? NotificationSeverity.Warning : NotificationSeverity.Success;
                string title = summary.Stopped ? AppText.T("web.split.analyzeStopped") : AppText.T("web.split.notify.analyzeTitle");
                this.NotificationService.Notify(severity, title, AppText.Count("web.split.notify.analyzeBody", summary.Succeeded, summary.Failed), 6000);
                this.NotifySplitWarnings();
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Riassume in un toast l'esito dello split
        /// </summary>
        /// <param name="summary">Riassunto dello split concluso</param>
        private void HandleSplitCompleted(SplitOrchestrator.OperationSummary summary)
        {
            this.InvokeAsync(() =>
            {
                if (summary == null)
                    return;

                NotificationSeverity severity = summary.Failed > 0 ? NotificationSeverity.Error : (summary.Stopped ? NotificationSeverity.Warning : NotificationSeverity.Success);
                string body = summary.Stopped
                    ? AppText.Count("web.split.notify.splitStopped", summary.Failed, summary.Succeeded)
                    : AppText.Count("web.split.notify.splitBody", summary.Failed, summary.Succeeded, summary.Skipped);
                this.NotificationService.Notify(severity, AppText.T("web.split.notify.splitTitle"), body, 8000);
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Notifica l'esito dell'unione parti
        /// </summary>
        /// <param name="result">Esito</param>
        private void HandleSplitJoinCompleted(SplitJoinResult result)
        {
            this.InvokeAsync(() =>
            {
                if (result == null)
                    return;

                NotificationSeverity severity = result.Success ? NotificationSeverity.Success : (result.Stopped ? NotificationSeverity.Warning : NotificationSeverity.Error);
                string body = result.Success ? AppText.F("web.splitJoin.notifySuccess", System.IO.Path.GetFileName(result.OutputPath)) : result.Message;
                this.NotificationService.Notify(severity, AppText.T("web.splitJoin.notifyTitle"), body, result.Success ? 8000 : 12000);
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Notifica un'operazione Split che non può partire
        /// </summary>
        /// <param name="message">Motivo del rifiuto</param>
        private void HandleSplitOperationFailed(string message)
        {
            this.InvokeAsync(() =>
            {
                if (this._splitReviewStage == "analyze") this._splitReviewStage = "failed";
                this.NotificationService.Notify(NotificationSeverity.Warning, AppText.T("web.split.notify.failedTitle"), message, 6000);
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Riassume gli avvisi dei piani in un solo toast, per categoria
        /// </summary>
        private void NotifySplitWarnings()
        {
            List<MkvSplitRecord> records = this.SplitOrchestrator.GetRecords();
            List<string> categories = new List<string>();
            int files = 0;
            int outputs = 0;
            int collisions = 0;
            int reencodes = 0;

            foreach (MkvSplitRecord record in records)
            {
                if (record.Plan == null || record.Plan.Warnings.Count == 0)
                    continue;
                files++;
                foreach (MkvSplitWarning warning in record.Plan.Warnings)
                {
                    if (warning.Kind == MkvSplitWarningKind.OutputExists) { outputs++; }
                    else if (warning.Kind == MkvSplitWarningKind.NameCollision) { collisions++; }
                    else if (warning.Kind == MkvSplitWarningKind.Reencode) { reencodes++; }
                }
            }

            if (files == 0)
                return;

            if (outputs > 0) { categories.Add(AppText.Count("web.split.notify.catOutputs", outputs)); }
            if (collisions > 0) { categories.Add(AppText.Count("web.split.notify.catCollisions", collisions)); }
            if (reencodes > 0) { categories.Add(AppText.Count("web.split.notify.catReencode", reencodes)); }
            if (categories.Count == 0) { categories.Add(AppText.T("web.split.notify.catOther")); }

            this.NotificationService.Notify(NotificationSeverity.Info, AppText.T("web.split.notify.warningsTitle"), AppText.Count("web.split.notify.warningsBody", files, string.Join(", ", categories)), 8000);
        }

        /// <summary>
        /// Gestisce aggiornamento record dall'orchestratore
        /// </summary>
        private void HandleRecordsChanged()
        {
            this.InvokeAsync(() =>
            {
                this._records = this.Orchestrator.GetRecords();
                this.InvalidateRemuxTrackUiStateIfInputsChanged();
                this.NormalizeSelection();
                this.SyncSelectedFromOrchestrator();
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Apre la card chiesta da un Project; la card Remux aperta su un episodio lo seleziona per identità
        /// </summary>
        /// <param name="session">Card aperta dal Project</param>
        private void HandleProjectOpenRequested(ProjectCardSession session)
        {
            this.InvokeAsync(() =>
            {
                this.OpenCard(session.CardId);
                if (session.CardId == Options.MODE_REMUX && session.Mode == ProjectCardMode.Episode)
                {
                    // La card mostra il lavoro della corsia della cella, con le sue analisi
                    this.ProjectOrchestrator.ShowRemuxLane(session.LaneId);
                    int index = this.ProjectOrchestrator.FindRemuxRecordIndex(session.ElementId);
                    this._records = this.Orchestrator.GetRecords();
                    this._selection = new RowSelectionState();
                    if (index >= 0)
                    {
                        this.ApplyRowSelection(index, false, false);
                        this.Orchestrator.Log(AppText.F("web.toolbox.project.remuxOpened", session.ProjectName, session.ElementLabel));
                    }
                }
                else if (session.CardId == Options.MODE_METADATA)
                {
                    // La card mostra i file che il Project creerà, con il preset del Project
                    List<MkvMetadataRecord> planned = this.ProjectOrchestrator.PlannedMetadataRecords();
                    Project project = this.ProjectOrchestrator.CurrentProject;
                    this.MetadataOrchestrator.LoadPlannedFiles(planned, project?.DestinationFolder ?? "", project?.Preset?.SourcePath ?? "",
                        AppText.F("web.toolbox.project.metadataOpened", session.ProjectName, planned.Count));
                    this._metadataPresetFiles = this.MetadataOrchestrator.GetPresetFiles();
                    this._metadataRecords = this.MetadataOrchestrator.GetRecords();
                    this.SyncSelectedFromMetadataOrchestrator();
                }
                else if (session.CardId == ToolboxCatalog.RENAME_CARD_ID)
                {
                    // La card mostra i nomi che il remux dà ai file del Project, con la pila salvata
                    this.ProjectOrchestrator.LoadRenameCard(session.Mode == ProjectCardMode.Episode ? session.ElementId : "");
                }
                else if (session.CardId == ToolboxCatalog.TRACK_EXTRACTION_CARD_ID)
                {
                    // La card mostra i video della corsia, con la scelta salvata
                    this.ProjectOrchestrator.LoadExtractionCard(session.LaneId, session.StepId);
                }
                else if (session.CardId == ToolboxCatalog.SUBTITLE_TRANSLATION_CARD_ID)
                {
                    // Configura mostra l'impostazione della corsia, l'episodio il lavoro di traduzione del Project
                    if (session.Mode == ProjectCardMode.Episode)
                        this.ProjectOrchestrator.LoadTranslationTask(session.LaneId, session.StepId);
                    else
                        this.ProjectOrchestrator.LoadTranslationCard(session.LaneId, session.StepId);
                }
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Gestisce aggiornamento record split
        /// </summary>
        private void HandleSplitRecordsChanged()
        {
            this.InvokeAsync(() =>
            {
                if (this._splitReviewStage == "scan") this._splitReviewScanObserved = true;
                this._splitRecords = this.SplitOrchestrator.GetRecords();
                this.SyncSelectedFromSplitOrchestrator();
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Notifica l'esito dell'analisi metadata
        /// </summary>
        /// <param name="analyzed">File analizzati</param>
        /// <param name="failed">File falliti</param>
        private void HandleMetadataAnalysisCompleted(int analyzed, int failed)
        {
            this.InvokeAsync(() =>
            {
                NotificationSeverity severity = failed > 0 ? NotificationSeverity.Warning : NotificationSeverity.Success;
                this.NotificationService.Notify(severity, AppText.T("web.metadata.notify.analyzeTitle"), AppText.Count("web.metadata.notify.analyzeBody", analyzed, failed), 6000);
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Notifica l'esito dell'applicazione metadata
        /// </summary>
        /// <param name="applied">File scritti</param>
        /// <param name="failed">File falliti</param>
        private void HandleMetadataApplyCompleted(int applied, int failed)
        {
            this.InvokeAsync(() =>
            {
                NotificationSeverity severity = failed > 0 ? NotificationSeverity.Error : NotificationSeverity.Success;
                this.NotificationService.Notify(severity, AppText.T("web.metadata.notify.applyTitle"), AppText.Count("web.metadata.notify.applyBody", applied, failed), 6000);
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Notifica un errore che ha impedito all'operazione metadata di partire o di concludersi
        /// </summary>
        /// <param name="errorMessage">Messaggio di errore</param>
        private void HandleMetadataOperationFailed(string errorMessage)
        {
            this.InvokeAsync(() =>
            {
                this.NotificationService.Notify(NotificationSeverity.Error, AppText.T("web.metadata.notify.failedTitle"), errorMessage, 10000);
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Aggiorna lo stato della configurazione AI quando cambia login o API key
        /// </summary>
        private void HandleAiStateChanged()
        {
            this.InvokeAsync(() =>
            {
                this.RefreshAiConfigured();
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Rilegge se l'AI è configurata; un file di configurazione illeggibile vale come non configurata
        /// </summary>
        private void RefreshAiConfigured()
        {
            try
            {
                this._aiConfigured = RemuxForge.Core.Ai.AiCredentialService.IsConfigured(this.AiCredentialService.Load());
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException || ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                this._aiConfigured = false;
            }
        }

        /// <summary>
        /// Gestisce aggiornamento record metadata
        /// </summary>
        private void HandleMetadataRecordsChanged()
        {
            this.InvokeAsync(() =>
            {
                this._metadataRecords = this.MetadataOrchestrator.GetRecords();
                this.SyncSelectedFromMetadataOrchestrator();
                this.StateHasChanged();
            });
        }

        /// <summary>
        /// Gestisce aggiornamento avanzamento dall'orchestratore
        /// </summary>
        private void HandleProgressChanged()
        {
            this.InvokeAsync(() => { this.AdvanceSplitReview(); this.StateHasChanged(); });
        }

        /// <summary>
        /// Gestisce scorciatoie da tastiera (invocato da JS interop)
        /// </summary>
        /// <param name="key">Tasto premuto</param>
        /// <param name="ctrl">Flag Ctrl</param>
        /// <param name="shift">Flag Shift</param>
        [JSInvokable("OnKeyDown")]
        public async Task HandleKeyDownAsync(string key, bool ctrl, bool shift)
        {
            if (this._showSplitEditor) return; // Editor/its Radzen confirmation owns Escape.
            if (this.IsBlockingOverlayOpen())
            {
                if (key == "Escape")
                {
                    if (this._showConfig && (this._currentCardId == Options.MODE_REMUX || this._currentCardId == Options.MODE_SPLIT)) return; // Radzen possiede Escape/focus.
                    this.CloseAllDialogs();
                    this.StateHasChanged();
                }

                return;
            }

            if (this._showContextMenu && this.HandleContextMenuKey(key))
            {
                this.StateHasChanged();
                return;
            }

            // La scorciatoia di un comando disabilitato non fa nulla, come il click sul pulsante disabilitato
            IReadOnlyList<UiCommandDefinition> commands = this.BuildUiCommands();
            if (UiCommandDefinition.IsShortcutDisabled(commands, key, ctrl))
                return;

            if (this.ToolboxCatalog.IsAnyBusy() && ((key.StartsWith("F", StringComparison.Ordinal) && key.Length <= 3) || ctrl))
            {
                if (key == "F12")
                    this.DoStop();

                return;
            }

            // La home non ha scorciatoie proprie: le card si aprono con clic, Invio o Spazio sulla card
            if (this._currentCardId == null)
                return;

            // Una card tool non ha rami propri: il tasto esegue il suo comando con la stessa scorciatoia, Stop compreso
            if (this.ToolboxCatalog.Find(this._currentCardId).PageType != null)
            {
                UiCommandDefinition command = null;
                foreach (UiCommandDefinition candidate in commands)
                {
                    if (!candidate.Disabled && candidate.Matches(key, ctrl))
                    {
                        command = candidate;
                        break;
                    }
                }

                if (command != null)
                    await command.ExecuteAsync();
            }
            else if (this._currentCardId == Options.MODE_SPLIT)
            {
                if (key == "F2")
                    this.ShowConfig();
                else if (key == "F4")
                    this.OpenSplitEditor();
                else if (key == "F5")
                    await this.DoScanAsync();
                else if (key == "F6")
                    this.DoAnalyzeSplitSelected();
                else if (key == "F7")
                    this.DoAnalyzeSplitAll();
                else if (key == "F8")
                    this.ToggleSplitSkip();
                else if (key == "F9")
                    this.DoSplitSelected(false);
                else if (key == "F10")
                    this.DoMergeAll();
                else if (key == "F12")
                    this.DoStop();
                else if (key == "Enter")
                    this.ShowSplitContextMenuForSelected();
                else if (key == "Escape")
                    this.CloseAllDialogs();
                else if (ctrl && string.Equals(key, "a", StringComparison.OrdinalIgnoreCase))
                    this.SelectAllSplitRows();
                else if (key == "ArrowUp")
                    this.MoveSplitSelection(-1, shift, ctrl);
                else if (key == "ArrowDown")
                    this.MoveSplitSelection(1, shift, ctrl);
                else if (key == "Home")
                    this.SelectSplitRowWithModifiers((0, ctrl, shift));
                else if (key == "End")
                    this.SelectSplitRowWithModifiers((this._splitRecords.Count - 1, ctrl, shift));
            }
            else if (this._currentCardId == Options.MODE_METADATA)
            {
                // Con i file di un Project restano il preset, il salvataggio nel Project e lo stop
                bool project = this.MetadataInProject;
                if (key == "F3")
                    await this.ShowMetadataPresetAsync();
                else if (key == "F4" && !project)
                    await this.ShowMetadataManualEditAsync();
                else if (key == "F5" && !project)
                    await this.DoScanAsync();
                else if (key == "F6" && !project)
                    this.DoAnalyzeAll();
                else if (key == "F9" && !project)
                    this.DoMergeSelected();
                else if (key == "F10" && project)
                    await this.SavePresetToProjectAsync();
                else if (key == "F10")
                    this.DoMergeAll();
                else if (key == "F12")
                    this.DoStop();
                else if (ctrl && string.Equals(key, "l", StringComparison.OrdinalIgnoreCase) && !project)
                    await this.DoClearAsync();
                else if (key == "Escape")
                    this.CloseAllDialogs();
                else if (key == "ArrowUp")
                    this.MoveMetadataSelection(-1);
                else if (key == "ArrowDown")
                    this.MoveMetadataSelection(1);
                else if (key == "Home")
                    this.SelectMetadataRow(0);
                else if (key == "End")
                    this.SelectMetadataRow(this._metadataRecords.Count - 1);
            }
            else
            {
                if (key == "F2")
                    this.ShowConfig();
                else if (key == "F5")
                    await this.DoScanAsync();
                else if (key == "F6")
                    this.DoAnalyzeSelected();
                else if (key == "F7")
                    this.DoAnalyzeAll();
                else if (key == "F8")
                    this.DoToggleSkip();
                else if (key == "F9")
                    this.DoMergeSelected();
                else if (key == "F10" && this.RemuxOpenOnEpisode)
                    await this.SaveEpisodeToProjectAsync();
                else if (key == "F10")
                    this.DoMergeAll();
                else if (key == "F12")
                    this.DoStop();
                else if (key == "Enter")
                    this.ShowContextMenuForSelected();
                else if (key == "Escape")
                    this.CloseAllDialogs();
                else if (ctrl && string.Equals(key, "a", StringComparison.OrdinalIgnoreCase))
                    this.SelectAllRows();
                else if (key == "ArrowUp")
                    this.MoveSelection(-1, shift, ctrl);
                else if (key == "ArrowDown")
                    this.MoveSelection(1, shift, ctrl);
                else if (key == "Home")
                    this.SelectIndexFromKeyboard(0, shift, ctrl);
                else if (key == "End")
                    this.SelectIndexFromKeyboard(this._records.Count - 1, shift, ctrl);
                else if (key == "PageUp")
                    this.MoveSelection(-10, shift, ctrl);
                else if (key == "PageDown")
                    this.MoveSelection(10, shift, ctrl);
                else if (key == " ")
                    this.ToggleFocusedSelection();
            }

            this.StateHasChanged();
        }

        /// <summary>
        /// Seleziona riga nella tabella episodi
        /// </summary>
        /// <param name="args">Indice riga e modifier tastiera</param>
        private void SelectRow((int Index, bool Ctrl, bool Shift) args)
        {
            this.ApplyRowSelection(args.Index, args.Ctrl, args.Shift);
        }

        /// <summary>
        /// Seleziona riga split
        /// </summary>
        /// <param name="index">Indice riga</param>
        private void SelectSplitRow(int index)
        {
            this.SplitOrchestrator.SelectedIndex = index;
            if (index >= 0 && index < this._splitRecords.Count)
            {
                this._selectedSplitRecord = this._splitRecords[index];
                _ = this.ScrollSplitRowIntoViewAsync(index);
            }
            else
            {
                this._selectedSplitRecord = null;
            }
        }

        /// <summary>
        /// Seleziona una riga Split applicando i modifier
        /// </summary>
        /// <param name="args">Indice riga e modifier</param>
        private void SelectSplitRowWithModifiers((int Index, bool Ctrl, bool Shift) args)
        {
            this._splitSelection.Apply(args.Index, args.Ctrl, args.Shift, this._splitRecords.Count, this.SplitOrchestrator.SelectedIndex);
            this.SelectSplitRow(args.Index);
        }


        /// <summary>
        /// Indici Split su cui applicare un'azione
        /// </summary>
        /// <returns>Indici selezionati oppure il solo indice a fuoco</returns>
        private List<int> GetSplitActionIndices()
        {
            return this._splitSelection.GetActionIndices(this._splitRecords.Count, this.SplitOrchestrator.SelectedIndex);
        }

        /// <summary>
        /// Mostra il menu contestuale della griglia Split
        /// </summary>
        /// <param name="args">Indice riga e posizione del puntatore</param>
        private void ShowSplitContextMenu((int Index, double X, double Y) args)
        {
            if (!this._splitSelection.IsSelected(args.Index))
            {
                this._splitSelection.Apply(args.Index, false, false, this._splitRecords.Count, this.SplitOrchestrator.SelectedIndex);
            }

            this.SelectSplitRow(args.Index);
            if (this._selectedSplitRecord == null)
                return;

            this.BuildSplitContextMenu(this._selectedSplitRecord);
            this.OpenContextMenu(args.X, args.Y);
        }

        /// <summary>
        /// Costruisce le voci del menu contestuale Split
        /// </summary>
        /// <param name="record">Record della riga</param>
        private void BuildSplitContextMenu(MkvSplitRecord record)
        {
            bool busy = this.SplitOrchestrator.IsBusy || this._splitResetInProgress;

            this._contextMenuCommands = new List<UiCommandDefinition>();

            this._contextMenuCommands.Add(new UiCommandDefinition(
                AppText.T("web.menu.split.analyzeSelected"), "F6", "", UiCommandPlacement.ContextMenu, UiCommandMenuSection.None, busy,
                () => { this._showContextMenu = false; this.DoSplitSelected(true); }));

            this._contextMenuCommands.Add(new UiCommandDefinition(
                AppText.T("web.menu.split.splitSelected"), "F9", "", UiCommandPlacement.ContextMenu, UiCommandMenuSection.None, busy,
                () => { this._showContextMenu = false; this.DoSplitSelected(false); }));

            this._contextMenuCommands.Add(new UiCommandDefinition(
                record.Skipped ? AppText.T("web.context.split.include") : AppText.T("web.context.split.skip"), "", "", UiCommandPlacement.ContextMenu, UiCommandMenuSection.None, busy,
                () => { this._showContextMenu = false; this.ToggleSplitSkip(); }));

            this._contextMenuCommands.Add(new UiCommandDefinition(
                AppText.T("web.split.openEditor"), "", "", UiCommandPlacement.ContextMenu, UiCommandMenuSection.None, busy,
                () => { this._showContextMenu = false; this.OpenSplitEditor(); }));

            this._contextMenuCommands.Add(new UiCommandDefinition(
                AppText.T("web.split.clearOverride"), "", "", UiCommandPlacement.ContextMenu, UiCommandMenuSection.None, busy || !record.IsOverride,
                null)
            {
                AsyncCallback = async () => { this._showContextMenu = false; await this.ClearSplitOverrideAsync(); }
            });
        }

        /// <summary>
        /// Inverte l'esclusione dei record Split selezionati
        /// </summary>
        private void ToggleSplitSkip()
        {
            List<int> targets = this.GetSplitActionIndices();
            bool skip = this._selectedSplitRecord != null && !this._selectedSplitRecord.Skipped;

            this.SplitOrchestrator.SetSkipped(targets, skip);
        }

        /// <summary>
        /// Analizza o taglia i record Split selezionati
        /// </summary>
        /// <param name="analyzeOnly">True per costruire solo il piano</param>
        private void DoSplitSelected(bool analyzeOnly)
        {
            List<int> targets;

            if (!analyzeOnly && !this.CanLeaveSplitReview())
                return;
            if (this.SplitOrchestrator.IsBusy) return;

            targets = this.GetSplitActionIndices();
            if (analyzeOnly)
            {
                this.SplitOrchestrator.Analyze(targets);
            }
            else
            {
                this.SplitOrchestrator.Split(targets);
            }
        }

        /// <summary>
        /// Seleziona riga metadata
        /// </summary>
        /// <param name="index">Indice riga</param>
        private void SelectMetadataRow(int index)
        {
            this.MetadataOrchestrator.SelectedIndex = index;
            if (index >= 0 && index < this._metadataRecords.Count)
            {
                this._selectedMetadataRecord = this._metadataRecords[index];
                _ = this.ScrollMetadataRowIntoViewAsync(index);
            }
            else
            {
                this._selectedMetadataRecord = null;
            }
        }

        /// <summary>
        /// Applica selezione mouse stile file explorer
        /// </summary>
        /// <param name="index">Indice riga</param>
        /// <param name="ctrl">True se selezione additiva/toggle</param>
        /// <param name="shift">True se selezione range</param>
        private void ApplyRowSelection(int index, bool ctrl, bool shift)
        {
            this._selection.Apply(index, ctrl, shift, this._records.Count, this.Orchestrator.SelectedIndex);
            this.SetFocusedRow(index);
        }

        /// <summary>
        /// Aggiorna focus riga mantenendo invariata la selezione multi
        /// </summary>
        /// <param name="index">Indice riga</param>
        private void SetFocusedRow(int index)
        {
            this.Orchestrator.SelectedIndex = index;

            if (index >= 0 && index < this._records.Count)
            {
                this._selectedRecord = this._records[index];
                _ = this.ScrollEpisodeRowIntoViewAsync(index);
            }
            else
            {
                this._selectedRecord = null;
            }
        }

        /// <summary>
        /// Muove la selezione da tastiera
        /// </summary>
        /// <param name="delta">Spostamento relativo</param>
        /// <param name="shift">True se estende range</param>
        /// <param name="ctrl">True se muove solo focus</param>
        private void MoveSelection(int delta, bool shift, bool ctrl)
        {
            int currentIndex = this.Orchestrator.SelectedIndex;
            int targetIndex;

            if (this._records.Count == 0)
                return;

            if (currentIndex < 0)
            {
                currentIndex = 0;
            }

            targetIndex = currentIndex + delta;
            this.SelectIndexFromKeyboard(targetIndex, shift, ctrl);
        }

        /// <summary>
        /// Seleziona un indice da tastiera applicando modifier
        /// </summary>
        /// <param name="index">Indice richiesto</param>
        /// <param name="shift">True se estende range</param>
        /// <param name="ctrl">True se muove solo focus</param>
        private void SelectIndexFromKeyboard(int index, bool shift, bool ctrl)
        {
            int targetIndex = index;

            if (this._records.Count == 0)
                return;

            if (targetIndex < 0)
                targetIndex = 0;

            if (targetIndex >= this._records.Count)
                targetIndex = this._records.Count - 1;

            if (ctrl && !shift)
            {
                this.SetFocusedRow(targetIndex);
                return;
            }

            this.ApplyRowSelection(targetIndex, ctrl, shift);
        }

        /// <summary>
        /// Muove selezione split con frecce
        /// </summary>
        /// <param name="delta">Spostamento relativo</param>
        private void MoveSplitSelection(int delta, bool shift, bool ctrl)
        {
            int currentIndex = this.SplitOrchestrator.SelectedIndex;
            int targetIndex;

            if (this._splitRecords.Count == 0)
                return;

            if (currentIndex < 0)
            {
                currentIndex = 0;
            }

            targetIndex = currentIndex + delta;
            if (targetIndex < 0)
                targetIndex = 0;

            if (targetIndex >= this._splitRecords.Count)
                targetIndex = this._splitRecords.Count - 1;

            // Ctrl senza Shift muove il solo fuoco, come nella griglia Remux
            if (ctrl && !shift)
            {
                this.SelectSplitRow(targetIndex);
                return;
            }

            this.SelectSplitRowWithModifiers((targetIndex, ctrl, shift));
        }

        /// <summary>
        /// Seleziona tutte le righe Split
        /// </summary>
        private void SelectAllSplitRows()
        {
            this._splitSelection.SelectAll(this._splitRecords.Count);

            if (this._splitRecords.Count > 0 && this.SplitOrchestrator.SelectedIndex < 0)
            {
                this.SelectSplitRow(0);
                this._splitSelection.SetAnchor(0);
            }
        }

        /// <summary>
        /// Mostra il menu contestuale Split sulla riga a fuoco
        /// </summary>
        private void ShowSplitContextMenuForSelected()
        {
            if (this._selectedSplitRecord == null)
                return;

            this.BuildSplitContextMenu(this._selectedSplitRecord);
            this.OpenContextMenu(400, 300);
        }

        /// <summary>
        /// Muove selezione metadata con frecce
        /// </summary>
        /// <param name="delta">Spostamento relativo</param>
        private void MoveMetadataSelection(int delta)
        {
            int currentIndex = this.MetadataOrchestrator.SelectedIndex;
            int targetIndex;

            if (this._metadataRecords.Count == 0)
                return;

            if (currentIndex < 0)
            {
                currentIndex = 0;
            }

            targetIndex = currentIndex + delta;
            if (targetIndex < 0)
                targetIndex = 0;

            if (targetIndex >= this._metadataRecords.Count)
                targetIndex = this._metadataRecords.Count - 1;

            this.SelectMetadataRow(targetIndex);
        }

        /// <summary>
        /// Seleziona tutti gli episodi
        /// </summary>
        private void SelectAllRows()
        {
            this._selection.SelectAll(this._records.Count);

            if (this._records.Count > 0 && this.Orchestrator.SelectedIndex < 0)
            {
                this.SetFocusedRow(0);
                this._selection.SetAnchor(0);
            }
        }

        /// <summary>
        /// Toggle selezione della riga con focus
        /// </summary>
        private void ToggleFocusedSelection()
        {
            int index = this.Orchestrator.SelectedIndex;
            if (index < 0 || index >= this._records.Count)
                return;

            this._selection.Toggle(index);
        }

        /// <summary>
        /// True se una riga è nella selezione multi
        /// </summary>
        /// <param name="index">Indice riga</param>
        /// <returns>True se la riga è selezionata</returns>
        private bool IsRowSelected(int index)
        {
            return this._selection.IsSelected(index);
        }

        /// <summary>
        /// Restituisce gli indici su cui applicare un'azione selezionata
        /// </summary>
        /// <returns>Indici validi in ordine crescente</returns>
        private List<int> GetActionSelectionIndices()
        {
            return this._selection.GetActionIndices(this._records.Count, this.Orchestrator.SelectedIndex);
        }

        /// <summary>
        /// Rimuove selezioni non più valide dopo refresh record
        /// </summary>
        private void NormalizeSelection()
        {
            this._selection.Normalize(this._records.Count);
            this._splitSelection.Normalize(this._splitRecords != null ? this._splitRecords.Count : 0);
        }

        /// <summary>
        /// True se c'è un overlay o workspace esclusivo che deve bloccare scorciatoie tabella
        /// </summary>
        private bool IsBlockingOverlayOpen()
        {
            return this._showConfig || this._showSplitEditor || this._showMetadataPathBrowse || this._showMetadataPreset || this._showMetadataMappedInfo || this._showMetadataManualEdit || this._showToolPaths || this._showAiSettings || this._showMediaCatalogSettings || this._showMediaCatalogMatch || this._showMetadataAiWizard || this._showAudioSettings || this._showAdvancedSettings || this._showDelay || this._showEditMapEditor || this._showEncodingProfiles || this._showInfo || this._showLicenses || this._showMediaInfo || this._showSplitJoin;
        }

        /// <summary>
        /// Gestisce tastiera context menu: la navigazione appartiene al RadzenMenu a fuoco, la griglia non la riceve
        /// </summary>
        /// <param name="key">Tasto</param>
        /// <returns>True se gestito</returns>
        private bool HandleContextMenuKey(string key)
        {
            bool result = false;

            if (key == "Escape")
            {
                this.CloseContextMenu();
                result = true;
            }
            else if (key == "ArrowDown" || key == "ArrowUp" || key == "Home" || key == "End" || key == "Enter" || key == " ")
            {
                result = true;
            }

            return result;
        }

        /// <summary>
        /// Scorre la riga episodio selezionata dentro la viewport tabella
        /// </summary>
        /// <param name="index">Indice riga</param>
        private async Task ScrollEpisodeRowIntoViewAsync(int index)
        {
            if (this._jsModule == null)
                return;

            try
            {
                await this._jsModule.InvokeVoidAsync("scrollEpisodeRowIntoView", index);
            }
            catch
            {
                // Ignora errori JS se il circuito si sta chiudendo
            }
        }

        /// <summary>
        /// Scorre la riga split selezionata dentro la viewport tabella
        /// </summary>
        /// <param name="index">Indice riga</param>
        private async Task ScrollSplitRowIntoViewAsync(int index)
        {
            if (this._jsModule == null)
                return;

            try
            {
                await this._jsModule.InvokeVoidAsync("scrollSplitRowIntoView", index);
            }
            catch
            {
                // Ignora errori JS se il circuito si sta chiudendo
            }
        }

        /// <summary>
        /// Scorre la riga metadata selezionata dentro la viewport tabella
        /// </summary>
        /// <param name="index">Indice riga</param>
        private async Task ScrollMetadataRowIntoViewAsync(int index)
        {
            if (this._jsModule == null)
                return;

            try
            {
                await this._jsModule.InvokeVoidAsync("scrollMetadataRowIntoView", index);
            }
            catch
            {
                // Ignora errori JS se il circuito si sta chiudendo
            }
        }

        /// <summary>
        /// Mostra context menu per l'episodio all'indice specificato
        /// </summary>
        /// <param name="args">Tupla (indice riga, clientX, clientY)</param>
        private void ShowContextMenu((int Index, double X, double Y) args)
        {
            if (!this.IsRowSelected(args.Index))
            {
                this.ApplyRowSelection(args.Index, false, false);
            }
            else
            {
                this.SetFocusedRow(args.Index);
            }

            if (this._selectedRecord == null)
                return;

            this.BuildContextMenu(this._selectedRecord);
            this.OpenContextMenu(args.X, args.Y);
        }

        /// <summary>
        /// Mostra context menu per l'episodio selezionato (da Enter)
        /// </summary>
        private void ShowContextMenuForSelected()
        {
            if (this._selectedRecord == null)
                return;

            // Da tastiera: posiziona al centro dello schermo
            this.BuildContextMenu(this._selectedRecord);
            this.OpenContextMenu(400, 300);
        }

        /// <summary>
        /// Costruisce le voci del context menu in base al record
        /// </summary>
        /// <param name="record">Record episodio</param>
        private void BuildContextMenu(FileProcessingRecord record)
        {
            string mediaInfoPath = AppSettingsService.Instance.Settings.Tools.MediaInfoPath;
            bool mediaInfoAvailable;

            // Verifica disponibilità mediainfo
            mediaInfoAvailable = !string.IsNullOrEmpty(mediaInfoPath) &&
                System.IO.File.Exists(mediaInfoPath) &&
                MediaInfoProvider.IsCliExecutablePath(mediaInfoPath);

            this._contextMenuCommands = new List<UiCommandDefinition>();

            // Delay: sempre visibile
            this._contextMenuCommands.Add(new UiCommandDefinition(
                AppText.T("web.context.delay"),
                "",
                "",
                UiCommandPlacement.ContextMenu,
                UiCommandMenuSection.None,
                false,
                null)
            {
                AsyncCallback = async () =>
                {
                    this._showContextMenu = false;
                    await this.ShowDelayAsync();
                }
            });

            // MediaInfo sorgente
            if (mediaInfoAvailable && !string.IsNullOrEmpty(record.SourceFilePath) && System.IO.File.Exists(record.SourceFilePath))
            {
                this._contextMenuCommands.Add(new UiCommandDefinition(
                    AppText.T("web.context.mediaInfoSource"),
                    "",
                    "",
                    UiCommandPlacement.ContextMenu,
                    UiCommandMenuSection.None,
                    false,
                    null)
                {
                    AsyncCallback = () => this.OpenMediaInfoAsync(record.SourceFilePath, AppText.F("web.mediaInfo.sourceTitle", record.SourceFileName))
                });
            }

            // MediaInfo lingua
            if (mediaInfoAvailable && !string.IsNullOrEmpty(record.LangFilePath) && System.IO.File.Exists(record.LangFilePath))
            {
                this._contextMenuCommands.Add(new UiCommandDefinition(
                    AppText.T("web.context.mediaInfoLanguage"),
                    "",
                    "",
                    UiCommandPlacement.ContextMenu,
                    UiCommandMenuSection.None,
                    false,
                    null)
                {
                    AsyncCallback = () => this.OpenMediaInfoAsync(record.LangFilePath, AppText.F("web.mediaInfo.languageTitle", record.LangFileName))
                });
            }

            // MediaInfo risultato
            if (mediaInfoAvailable && !string.IsNullOrEmpty(record.ResultFilePath) && System.IO.File.Exists(record.ResultFilePath))
            {
                this._contextMenuCommands.Add(new UiCommandDefinition(
                    AppText.T("web.context.mediaInfoResult"),
                    "",
                    "",
                    UiCommandPlacement.ContextMenu,
                    UiCommandMenuSection.None,
                    false,
                    null)
                {
                    AsyncCallback = () => this.OpenMediaInfoAsync(record.ResultFilePath, AppText.F("web.mediaInfo.resultTitle", record.ResultFileName))
                });
            }
        }

        /// <summary>
        /// Gestisce selezione voce dal context menu
        /// </summary>
        /// <param name="index">Indice voce selezionata</param>
        private async Task HandleContextMenuSelect(int index)
        {
            this._showContextMenu = false;

            if (index >= 0 && index < this._contextMenuCommands.Count)
            {
                await this._contextMenuCommands[index].ExecuteAsync();
            }
        }

        /// <summary>
        /// Apre il menu contestuale Radzen con i comandi correnti alla posizione indicata
        /// </summary>
        /// <param name="x">Coordinata X (pixel dal bordo sinistro viewport)</param>
        /// <param name="y">Coordinata Y (pixel dal bordo superiore viewport)</param>
        private void OpenContextMenu(double x, double y)
        {
            List<ContextMenuItem> items = new List<ContextMenuItem>();

            for (int i = 0; i < this._contextMenuCommands.Count; i++)
            {
                items.Add(new ContextMenuItem
                {
                    Text = this._contextMenuCommands[i].Label,
                    Value = i,
                    Icon = this._contextMenuCommands[i].Icon,
                    Disabled = this._contextMenuCommands[i].Disabled
                });
            }

            this._showContextMenu = true;
            this.ContextMenuService.Open(new MouseEventArgs { ClientX = x, ClientY = y }, items, args =>
            {
                if (args.Value is int index)
                {
                    _ = this.InvokeAsync(() => this.HandleContextMenuClickAsync(index));
                }
            });
        }

        /// <summary>
        /// Chiude il menu contestuale ed esegue la voce cliccata
        /// </summary>
        /// <param name="index">Indice voce selezionata</param>
        private async Task HandleContextMenuClickAsync(int index)
        {
            try
            {
                this.CloseContextMenu();
                await this.HandleContextMenuSelect(index);
                this.StateHasChanged();
            }
            catch (Exception ex)
            {
                await this.DispatchExceptionAsync(ex);
            }
        }

        /// <summary>
        /// Aggiorna lo stato quando Radzen chiude il menu contestuale (click esterno, Escape, voce eseguita)
        /// </summary>
        private void HandleContextMenuClosed()
        {
            this._showContextMenu = false;
        }

        /// <summary>
        /// Chiude context menu
        /// </summary>
        private void CloseContextMenu()
        {
            if (this._showContextMenu)
            {
                this._showContextMenu = false;
                this.ContextMenuService.Close();
            }
        }

        /// <summary>
        /// Genera report mediainfo e mostra dialog
        /// </summary>
        /// <param name="filePath">Percorso file da analizzare</param>
        /// <param name="title">Titolo del dialog</param>
        private async Task OpenMediaInfoAsync(string filePath, string title)
        {
            this._showContextMenu = false;

            MediaInfoService miService = new MediaInfoService(AppSettingsService.Instance.Settings.Tools.MediaInfoPath);
            string report = miService.GetReport(filePath);
            this._showMediaInfo = true;
            try
            {
                await AppDialogs.OpenMediaInfoAsync(this.DialogService, this._jsModule, title, report);
            }
            finally
            {
                this._showMediaInfo = false;
                await this.InvokeAsync(this.StateHasChanged);
            }
        }

        /// <summary>
        /// Sincronizza il record selezionato leggendo l'indice dall'orchestratore
        /// </summary>
        private void SyncSelectedFromOrchestrator()
        {
            int index = this.Orchestrator.SelectedIndex;

            if (index >= 0 && index < this._records.Count)
            {
                this._selectedRecord = this._records[index];
            }
            else
            {
                this._selectedRecord = null;
            }
        }

        /// <summary>
        /// Sincronizza record split selezionato
        /// </summary>
        private void SyncSelectedFromSplitOrchestrator()
        {
            int index = this.SplitOrchestrator.SelectedIndex;

            if (index >= 0 && index < this._splitRecords.Count)
            {
                this._selectedSplitRecord = this._splitRecords[index];
            }
            else
            {
                this._selectedSplitRecord = null;
            }
        }

        /// <summary>
        /// Sincronizza record metadata selezionato
        /// </summary>
        private void SyncSelectedFromMetadataOrchestrator()
        {
            int index = this.MetadataOrchestrator.SelectedIndex;

            if (index >= 0 && index < this._metadataRecords.Count)
            {
                this._selectedMetadataRecord = this._metadataRecords[index];
            }
            else
            {
                this._selectedMetadataRecord = null;
            }
        }

        /// <summary>
        /// Costruisce riepilogo tracce metadata
        /// </summary>
        /// <param name="record">Record metadata</param>
        /// <returns>Riepilogo tracce</returns>
        private string BuildMetadataTrackSummary(MkvMetadataRecord record)
        {
            int video = 0;
            int audio = 0;
            int subtitles = 0;

            if (record == null || record.FileInfo == null || record.FileInfo.Tracks == null)
                return "";

            for (int i = 0; i < record.FileInfo.Tracks.Count; i++)
            {
                if (record.FileInfo.Tracks[i].TrackKind == "video")
                    video++;
                else if (record.FileInfo.Tracks[i].TrackKind == "audio")
                    audio++;
                else if (record.FileInfo.Tracks[i].TrackKind == "subtitles")
                    subtitles++;
            }

            return video + "V " + audio + "A " + subtitles + "S";
        }

        /// <summary>
        /// Costruisce riepilogo video metadata
        /// </summary>
        /// <param name="record">Record metadata</param>
        /// <param name="simulated">True per stato simulato</param>
        /// <returns>Riepilogo video</returns>
        private string BuildMetadataVideoSummary(MkvMetadataRecord record, bool simulated)
        {
            MkvMetadataFileInfo info = GetMetadataInfo(record, simulated);
            MkvMetadataTrackInfo video = null;

            if (info == null || info.Tracks == null)
                return "-";

            for (int i = 0; i < info.Tracks.Count; i++)
            {
                if (info.Tracks[i].TrackKind == "video")
                {
                    video = info.Tracks[i];
                    break;
                }
            }

            if (video == null)
                return "-";

            return BuildMetadataTrackVideoSummary(video);
        }

        /// <summary>
        /// Restituisce info metadata attuali o simulate
        /// </summary>
        /// <param name="record">Record metadata</param>
        /// <param name="simulated">True per stato simulato</param>
        /// <returns>Info metadata</returns>
        private static MkvMetadataFileInfo GetMetadataInfo(MkvMetadataRecord record, bool simulated)
        {
            if (record == null)
                return null;

            if (simulated)
                return record.FileInfo;

            return record.OriginalFileInfo != null && record.OriginalFileInfo.Tracks != null && record.OriginalFileInfo.Tracks.Count > 0
                ? record.OriginalFileInfo
                : record.FileInfo;
        }

        /// <summary>
        /// Costruisce riepilogo compatto della traccia video
        /// </summary>
        /// <param name="track">Traccia video</param>
        /// <returns>Riepilogo</returns>
        private static string BuildMetadataTrackVideoSummary(MkvMetadataTrackInfo track)
        {
            string result = GetMetadataFieldValue(track, "video_format");
            string width = GetMetadataFieldValue(track, "video_width");
            string height = GetMetadataFieldValue(track, "video_height");
            string fps = GetMetadataFieldValue(track, "video_fps");
            string bitDepth = GetMetadataFieldValue(track, "video_bitdepth");
            string hdr = GetMetadataFieldValue(track, "video_hdr_format");

            if (string.IsNullOrEmpty(result))
                result = track.Format;

            if (!string.IsNullOrEmpty(width) && !string.IsNullOrEmpty(height))
                AddMetadataSummaryPart(ref result, width + "x" + height);

            if (!string.IsNullOrEmpty(fps))
                AddMetadataSummaryPart(ref result, fps + "fps");

            if (!string.IsNullOrEmpty(bitDepth))
                AddMetadataSummaryPart(ref result, bitDepth + "bit");

            if (!string.IsNullOrEmpty(hdr))
                AddMetadataSummaryPart(ref result, hdr);

            return !string.IsNullOrEmpty(result) ? result : "-";
        }

        /// <summary>
        /// Restituisce campo metadata da traccia
        /// </summary>
        /// <param name="track">Traccia metadata</param>
        /// <param name="key">Chiave campo</param>
        /// <returns>Valore campo, vuoto se assente</returns>
        private static string GetMetadataFieldValue(MkvMetadataTrackInfo track, string key)
        {
            string result;
            if (track != null && track.Fields != null && track.Fields.TryGetValue(key, out result))
                return result != null ? result : "";

            return "";
        }

        /// <summary>
        /// Aggiunge parte al riepilogo metadata
        /// </summary>
        /// <param name="value">Riepilogo corrente</param>
        /// <param name="part">Parte da aggiungere</param>
        private static void AddMetadataSummaryPart(ref string value, string part)
        {
            if (string.IsNullOrEmpty(part))
                return;

            if (!string.IsNullOrEmpty(value))
            {
                value += " ";
            }

            value += part;
        }

        #endregion

        #region Azioni

        /// <summary>
        /// Apre una card dalla home e la ricorda come ultima usata
        /// </summary>
        /// <param name="cardId">Identificativo della card</param>
        private void OpenCard(string cardId)
        {
            ToolboxCard card = this.ToolboxCatalog.Find(cardId);
            if (card == null)
                return;

            // Un'operazione per volta: mentre una card lavora le altre restano chiuse
            if (this.ToolboxCatalog.IsAnyBusy() && !this.ToolboxCatalog.GetOrchestrator(card).IsBusy)
                return;

            // La pagina della card lasciata non dà più il titolo alle briciole
            this._toolPageHost = null;
            this._currentCardId = card.Id;
            AppSettingsService.Instance.Settings.Ui.LastMode = card.Id;
            AppSettingsService.Instance.Save();
        }

        /// <summary>
        /// Dalle briciole di una card aperta da un Project torna al Project, senza salvare nulla della card
        /// </summary>
        private void ReturnToProject()
        {
            this.LeaveProjectCard();
            this.OpenCard(ToolboxCatalog.PROJECT_CARD_ID);
        }

        /// <summary>
        /// Chiude il contesto del Project; la card Metadata, Rinomina, Estrazione o Traduzione che mostrava i file del Project torna com'era
        /// </summary>
        private void LeaveProjectCard()
        {
            if (this.MetadataInProject)
                this.MetadataOrchestrator.LeavePlannedFiles();
            if (this.ProjectCardContext.For(ToolboxCatalog.RENAME_CARD_ID) != null)
                this.RenameOrchestrator.LeaveProjectFiles();
            if (this.ProjectCardContext.For(ToolboxCatalog.TRACK_EXTRACTION_CARD_ID) != null)
                this.TrackExtractionOrchestrator.LeaveProjectFiles();
            if (this.ProjectCardContext.For(ToolboxCatalog.SUBTITLE_TRANSLATION_CARD_ID) != null)
                this.SubtitleTranslationOrchestrator.LeaveProjectSettings();
            this.ProjectCardContext.Close();
        }

        /// <summary>
        /// Dalle briciole di una pagina aperta su un suo elemento torna all'elenco della card
        /// </summary>
        private void CloseToolPageDetail()
        {
            (this._toolPageHost?.Instance as ToolboxPageBase)?.CloseDetail();
        }

        /// <summary>
        /// Torna alla home e ridà il fuoco alla card appena chiusa
        /// </summary>
        private void GoHome()
        {
            this.LeaveProjectCard();
            this._homeFocusCardId = this._currentCardId;
            this._currentCardId = null;
            this._toolPageHost = null;
        }

        /// <summary>
        /// Applica configurazione split rapida
        /// </summary>
        private bool ApplySplitConfig()
        {
            string errorMessage;
            Options opts = this.SplitOrchestrator.CurrentOptions;
            opts.Mode = Options.MODE_SPLIT;
            opts.Split.SourcePath = opts.SourceFolder;
            if (!this.SplitOrchestrator.ApplyOptions(opts, out errorMessage) && !string.IsNullOrEmpty(errorMessage))
            {
                this.SplitOrchestrator.Log(errorMessage);
                this.NotificationService.Notify(NotificationSeverity.Warning, AppText.T("web.split.notify.configTitle"), errorMessage, 8000);
                this.StateHasChanged();
                return false;
            }

            return true;
        }

        private string _splitReviewStage;
        private bool _splitReviewScanObserved;
        private ElementReference _splitWorkspaceRoot;
        private bool _splitReturnFocus;

        private void AdvanceSplitReview()
        {
            if (this._splitReviewStage != "scan" || this.SplitOrchestrator.IsBusy) return;
            if (!this._splitReviewScanObserved) { this._splitReviewStage = "failed"; return; }
            this._splitRecords = this.SplitOrchestrator.GetRecords();
            if (this._splitRecords.Count == 0) { this._splitReviewStage = "empty"; return; }
            this._splitReviewStage = "analyze";
            this.SplitOrchestrator.Analyze(null);
        }

        private void OpenSplitReviewEditor(int index)
        {
            this.SplitOrchestrator.SelectedIndex = index;
            this.SyncSelectedFromSplitOrchestrator();
            this.OpenSplitEditor();
        }

        private void AcknowledgeSplitReview() { if (!this.SplitOrchestrator.IsBusy && this._splitReviewStage == "ready") this._splitReviewStage = null; }

        /// <summary>
        /// Chiude la revisione quando la scansione non ha trovato file o non è riuscita
        /// </summary>
        private void CloseSplitReview()
        {
            if (!this.SplitOrchestrator.IsBusy && (this._splitReviewStage == "empty" || this._splitReviewStage == "failed"))
                this._splitReviewStage = null;
        }

        private bool CanLeaveSplitReview()
        {
            if (this._splitReviewStage == null) return true;
            this.NotificationService.Notify(NotificationSeverity.Info, AppText.T("web.splitMontage.review"), AppText.T("web.splitMontage.reviewBeforeExport"), 6000);
            return false;
        }

        /// <summary>
        /// Costruisce il piano del record split selezionato
        /// </summary>
        private void DoAnalyzeSplitSelected()
        {
            this.DoSplitSelected(true);
        }

        /// <summary>
        /// Apre il dialog unione parti, precompilato con le righe selezionate nell'ordine della griglia (C19)
        /// </summary>
        private async Task DoOpenSplitJoinAsync()
        {
            Dictionary<string, object> parameters;
            List<string> initialPaths;

            // Nessun ApplySplitConfig: l'unione non dipende dalla modalità di taglio, usa solo cartella output e Sovrascrivi già applicate
            List<int> indices = this.GetSplitActionIndices();
            indices.Sort();
            initialPaths = new List<string>();
            foreach (int index in indices)
            {
                if (index >= 0 && index < this._splitRecords.Count)
                    initialPaths.Add(this._splitRecords[index].InputFile);
            }

            parameters = new Dictionary<string, object>();
            parameters.Add(nameof(SplitJoinDialogComponent.InitialPaths), initialPaths);
            parameters.Add(nameof(SplitJoinDialogComponent.SourceFolder), this.SplitOrchestrator.CurrentOptions?.SourceFolder);
            await this.OpenAppDialogAsync<SplitJoinDialogComponent>(open => this._showSplitJoin = open, AppText.T("web.splitJoin.title"), parameters,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_MEDIUM, null, this._jsModule));
        }

        /// <summary>
        /// Costruisce il piano di tutti i record split
        /// </summary>
        private void DoAnalyzeSplitAll()
        {
            if (!this.ApplySplitConfig())
                return;

            this.SplitOrchestrator.Analyze(null);
        }

        /// <summary>
        /// Esegue scan cartelle
        /// </summary>
        private async Task DoScanAsync()
        {
            if (this._currentCardId == Options.MODE_METADATA)
            {
                if (string.IsNullOrEmpty(this.MetadataOrchestrator.CurrentOptions.Metadata.SourcePath))
                {
                    await this.ShowMetadataInputPickerAsync();
                    return;
                }

                if (!this.MetadataOrchestrator.IsBusy)
                {
                    this.MetadataOrchestrator.Scan();
                }
                return;
            }

            if (this._currentCardId == Options.MODE_SPLIT)
            {
                if (!this.ApplySplitConfig())
                    return;

                // Un nuovo scan scarta i montaggi dei file modificati o spariti: non deve succedere in silenzio
                if (this.SplitOrchestrator.CountOverrides() > 0)
                {
                    _ = this.ConfirmSplitScanAsync();
                    return;
                }

                if (!this.SplitOrchestrator.IsBusy)
                {
                    this.SplitOrchestrator.Scan();
                }
                return;
            }

            if (this.ProjectOrchestrator.OwnsRemux)
                return;

            if (!this.Orchestrator.IsBusy)
            {
                this.Orchestrator.Scan();
            }
            else
            {
                this.Orchestrator.Log(AppText.T("web.log.scanBusy"));
            }
        }

        /// <summary>
        /// Analizza episodio selezionato
        /// </summary>
        private void DoAnalyzeSelected()
        {
            List<int> selectedIndices;
            if (this._currentCardId == Options.MODE_METADATA)
            {
                this.DoAnalyzeAll();
                return;
            }

            if (this._currentCardId == Options.MODE_SPLIT)
                return;

            selectedIndices = this.GetActionSelectionIndices();
            if (!this.Orchestrator.IsBusy && selectedIndices.Count > 1)
            {
                this.Orchestrator.AnalyzeFiles(selectedIndices);
            }
            else if (!this.Orchestrator.IsBusy && selectedIndices.Count == 1)
            {
                this.Orchestrator.AnalyzeFile(selectedIndices[0]);
            }
            else if (this.Orchestrator.IsBusy)
            {
                this.Orchestrator.Log(AppText.T("web.log.analyzeBusy"));
            }
            else
            {
                this.Orchestrator.Log(AppText.T("web.log.selectEpisodeAnalyze"));
            }
        }

        /// <summary>
        /// Analizza tutti gli episodi pendenti
        /// </summary>
        private void DoAnalyzeAll()
        {
            if (this._currentCardId == Options.MODE_METADATA)
            {
                if (!this.MetadataOrchestrator.IsBusy)
                {
                    this.MetadataOrchestrator.AnalyzeAll();
                }
                return;
            }

            if (this._currentCardId == Options.MODE_SPLIT || this.RemuxOpenOnEpisode)
                return;

            if (!this.Orchestrator.IsBusy)
            {
                this.Orchestrator.AnalyzeAll();
            }
            else
            {
                this.Orchestrator.Log(AppText.T("web.log.analyzeBatchBusy"));
            }
        }

        /// <summary>
        /// Alterna stato skip episodio selezionato
        /// </summary>
        private void DoToggleSkip()
        {
            List<int> selectedIndices;
            if (this._currentCardId == Options.MODE_METADATA)
                return;

            if (this._currentCardId == Options.MODE_SPLIT || this.RemuxOpenOnEpisode)
                return;

            selectedIndices = this.GetActionSelectionIndices();
            if (selectedIndices.Count > 1)
            {
                this.Orchestrator.ToggleSkip(selectedIndices);
            }
            else if (selectedIndices.Count == 1)
            {
                this.Orchestrator.ToggleSkip(selectedIndices[0]);
            }
            else
            {
                this.Orchestrator.Log(AppText.T("web.log.selectEpisodeSkip"));
            }
        }

        /// <summary>
        /// Esegue merge episodio selezionato
        /// </summary>
        private void DoMergeSelected()
        {
            List<int> selectedIndices;
            if (this._currentCardId == Options.MODE_METADATA)
            {
                if (!this.MetadataOrchestrator.IsBusy)
                {
                    _ = this.ApplyMetadataAsync(this.MetadataOrchestrator.SelectedIndex);
                }
                return;
            }

            if (this._currentCardId == Options.MODE_SPLIT)
            {
                this.DoMergeAll();
                return;
            }

            if (this.RemuxOpenOnEpisode)
                return;

            selectedIndices = this.GetActionSelectionIndices();
            if (!this.Orchestrator.IsBusy && selectedIndices.Count > 0)
            {
                _ = this.MergeRemuxSelectionAsync(selectedIndices);
            }
            else if (this.Orchestrator.IsBusy)
            {
                this.Orchestrator.Log(AppText.T("web.log.mergeBusy"));
            }
            else
            {
                this.Orchestrator.Log(AppText.T("web.log.selectEpisodeProcess"));
            }
        }

        /// <summary>
        /// Esegue il merge della selezione Remux; gli episodi completati si rielaborano dopo la conferma che il loro risultato
        /// viene riscritto, e solo con la cartella di destinazione
        /// </summary>
        /// <param name="selectedIndices">Indici selezionati</param>
        private async Task MergeRemuxSelectionAsync(List<int> selectedIndices)
        {
            bool rewriteDone = false;

            // Durante la conferma l'orchestrator non è ancora occupato: senza il controllo qui un doppio click aprirebbe due dialog
            if (this._operationConfirming)
                return;

            if (!this.Orchestrator.CurrentOptions.Overwrite && selectedIndices.Exists(index => this._records[index].Status == FileStatus.Done))
            {
                if (!await this.ConfirmOperationAsync(AppText.T("web.remux.rewriteDoneConfirm"), AppText.T("web.menu.processSelected")))
                    return;
                rewriteDone = true;
            }

            if (selectedIndices.Count > 1)
                this.Orchestrator.MergeFiles(selectedIndices, rewriteDone);
            else
                this.Orchestrator.MergeFile(selectedIndices[0], rewriteDone);
        }

        /// <summary>
        /// True se la selezione Remux ha solo episodi completati e la configurazione sovrascrive il sorgente: non c'è nulla da rielaborare
        /// </summary>
        private bool IsRemuxSelectionOnlyOverwrittenDone()
        {
            List<int> selectedIndices = this.GetActionSelectionIndices();
            return this.Orchestrator.CurrentOptions.Overwrite && selectedIndices.Count > 0 &&
                selectedIndices.TrueForAll(index => this._records[index].Status == FileStatus.Done);
        }

        /// <summary>
        /// Esegue merge di tutti gli episodi analizzati
        /// </summary>
        private void DoMergeAll()
        {
            if (this._currentCardId == Options.MODE_METADATA)
            {
                if (!this.MetadataOrchestrator.IsBusy)
                {
                    _ = this.ApplyMetadataAsync(-1);
                }
                return;
            }

            if (this._currentCardId == Options.MODE_SPLIT)
            {
                if (!this.CanLeaveSplitReview() || this.SplitOrchestrator.IsBusy)
                    return;

                this.SplitOrchestrator.SplitAll();
                return;
            }

            if (this.RemuxOpenOnEpisode)
                return;

            if (!this.Orchestrator.IsBusy)
            {
                this.Orchestrator.MergeAll();
            }
            else
            {
                this.Orchestrator.Log(AppText.T("web.log.mergeBatchBusy"));
            }
        }

        /// <summary>
        /// Richiede stop cooperativo dell'operazione corrente
        /// </summary>
        private void DoStop()
        {
            // Il Project ferma il giro e con lui la card che sta lavorando per lui
            if (this.ProjectOrchestrator.IsBusy)
            {
                this.ProjectOrchestrator.Stop();
                return;
            }

            foreach (ToolboxCard card in this.ToolboxCatalog.Cards)
            {
                MediaOrchestratorBase orchestrator = this.ToolboxCatalog.GetOrchestrator(card);
                if (orchestrator.IsBusy)
                {
                    orchestrator.Stop();
                    return;
                }
            }

            this.Orchestrator.Log(AppText.T("web.log.noOperationToStop"));
        }

        /// <summary>
        /// Costruisce la definizione condivisa dei comandi della card corrente o della home
        /// </summary>
        /// <returns>Comandi per menu, toolbar e tastiera</returns>
        private IReadOnlyList<UiCommandDefinition> BuildUiCommands()
        {
            bool busy = this.ToolboxCatalog.IsAnyBusy();
            List<UiCommandDefinition> result = new List<UiCommandDefinition>();

            // La home non aggiunge comandi propri: restano Stop, impostazioni e aiuto
            if (this._currentCardId == Options.MODE_METADATA)
            {
                this.AddMetadataUiCommands(result, busy);
            }
            else if (this._currentCardId == Options.MODE_SPLIT)
            {
                this.AddSplitUiCommands(result, busy);
            }
            else if (this._currentCardId == Options.MODE_REMUX)
            {
                this.AddRemuxUiCommands(result, busy);
            }
            else if (this._toolPageHost?.Instance is ToolboxPageBase toolPage)
            {
                result.AddRange(toolPage.BuildUiCommands(busy));
            }

            result.Add(new UiCommandDefinition(
                AppText.T("web.menu.stop"),
                "F12",
                "stop_circle",
                UiCommandPlacement.Menu | UiCommandPlacement.Toolbar,
                UiCommandMenuSection.Actions,
                !busy,
                this.DoStop)
            {
                ToolbarLabel = AppText.T("web.status.stop"),
                SecondaryToolbar = true,
                DangerToolbar = true,
                ToolbarOrder = 20
            });
            if (this._currentCardId != Options.MODE_REMUX)
            {
                result.Add(new UiCommandDefinition(
                    AppText.T("web.menu.toolPaths"),
                    "",
                    "",
                    UiCommandPlacement.Menu,
                    UiCommandMenuSection.Settings,
                    busy,
                    null) { AsyncCallback = this.ShowToolPathsAsync });
                result.Add(new UiCommandDefinition(
                    AppText.T("web.menu.ai"),
                    "",
                    "",
                    UiCommandPlacement.Menu,
                    UiCommandMenuSection.Settings,
                    busy,
                    null) { AsyncCallback = this.ShowAiSettingsAsync });
                result.Add(new UiCommandDefinition(
                    AppText.T("web.menu.mediaCatalog"),
                    "",
                    "",
                    UiCommandPlacement.Menu,
                    UiCommandMenuSection.Settings,
                    busy,
                    null) { AsyncCallback = this.ShowMediaCatalogSettingsAsync });
            }

            result.Add(new UiCommandDefinition(
                AppText.T("web.menu.info"),
                "",
                "",
                UiCommandPlacement.Menu,
                UiCommandMenuSection.Help,
                busy,
                null) { AsyncCallback = this.ShowInfoAsync });

            result.Add(new UiCommandDefinition(
                AppText.T("web.menu.licenses"),
                "",
                "",
                UiCommandPlacement.Menu,
                UiCommandMenuSection.Help,
                busy,
                null) { AsyncCallback = this.ShowLicensesAsync });

            return result;
        }

        /// <summary>
        /// Esegue un comando condiviso nel coordinator Dashboard
        /// </summary>
        /// <param name="command">Comando richiesto</param>
        private async Task ExecuteUiCommandAsync(UiCommandDefinition command)
        {
            if (command != null)
            {
                await command.ExecuteAsync();
            }
        }

        /// <summary>
        /// Aggiunge i comandi Metadata
        /// </summary>
        /// <param name="commands">Lista destinazione</param>
        /// <param name="busy">Stato operativo globale</param>
        private void AddMetadataUiCommands(List<UiCommandDefinition> commands, bool busy)
        {
            UiCommandPlacement allSurfaces = UiCommandPlacement.Menu | UiCommandPlacement.Toolbar;
            // Con i file di un Project la card sceglie solo il preset e l'abbinamento al catalogo e li salva nel Project
            bool project = this.MetadataInProject;

            commands.Add(new UiCommandDefinition(AppText.T("web.menu.metadata.clear"), "Ctrl+L", "", UiCommandPlacement.Menu, UiCommandMenuSection.File, busy || project, null)
            {
                AsyncCallback = this.DoClearAsync
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.metadata.loadPreset"), "F3", "rule", allSurfaces, UiCommandMenuSection.File, busy, null)
            {
                AsyncCallback = this.ShowMetadataPresetAsync,
                ToolbarLabel = AppText.T("web.status.metadata.preset"),
                ToolbarOrder = 20
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.metadata.ai.toolbar"), "", "auto_awesome", UiCommandPlacement.Toolbar, UiCommandMenuSection.Actions, busy || project || this._metadataRecords == null || this._metadataRecords.Count == 0 || !this._aiConfigured, null)
            {
                AsyncCallback = this.ShowMetadataAiWizardAsync,
                ToolbarOrder = 25
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.metadata.catalog.toolbar"), "", "travel_explore", UiCommandPlacement.Toolbar, UiCommandMenuSection.Actions, busy || this._metadataRecords == null || this._metadataRecords.Count == 0, null)
            {
                AsyncCallback = this.ShowMediaCatalogMatchAsync,
                ToolbarOrder = 26
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.metadata.manualEdit"), "F4", "edit_note", allSurfaces, UiCommandMenuSection.Actions, busy || project, null)
            {
                AsyncCallback = this.ShowMetadataManualEditAsync,
                ToolbarLabel = AppText.T("web.status.metadata.manualEdit"),
                ToolbarOrder = 40
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.metadata.scanInput"), "F5", "folder_open", allSurfaces, UiCommandMenuSection.Actions, busy || project, null)
            {
                AsyncCallback = this.DoScanAsync,
                ToolbarLabel = AppText.T("web.status.scan"),
                ToolbarOrder = 10
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.metadata.analyze"), "F6", "manage_search", allSurfaces, UiCommandMenuSection.Actions, busy || project, this.DoAnalyzeAll)
            {
                ToolbarLabel = AppText.T("web.status.metadata.analyze"),
                ToolbarOrder = 30
            });
            if (project)
            {
                UiCommandDefinition save = ProjectCardContext.CreateSaveCommand(busy, this.SavePresetToProjectAsync);
                save.ToolbarOrder = 60;
                commands.Add(save);
                return;
            }
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.metadata.applySelected"), "F9", "publish", allSurfaces, UiCommandMenuSection.Actions, busy, this.DoMergeSelected)
            {
                ToolbarOrder = 60
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.metadata.applyAll"), "F10", "done_all", allSurfaces, UiCommandMenuSection.Actions, busy, this.DoMergeAll)
            {
                ToolbarOrder = 70
            });
        }

        /// <summary>
        /// Aggiunge i comandi Split
        /// </summary>
        /// <param name="commands">Lista destinazione</param>
        /// <param name="busy">Stato operativo globale</param>
        private void AddSplitUiCommands(List<UiCommandDefinition> commands, bool busy)
        {
            UiCommandPlacement allSurfaces = UiCommandPlacement.Menu | UiCommandPlacement.Toolbar;
            // Scansione, analisi e taglio partono da una sorgente configurata
            bool unconfigured = !this.SplitOrchestrator.HasSource;

            commands.Add(new UiCommandDefinition(AppText.T("web.remux.clear"), "", "clear_all", allSurfaces, UiCommandMenuSection.File, this.SplitOrchestrator.IsBusy || this._splitResetInProgress, null)
            {
                AsyncCallback = this.DoClearAsync,
                ToolbarLabel = AppText.T("web.remux.clear"),
                SecondaryToolbar = true, ToolbarOrder = 15
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.configSplit"), "F2", "settings", allSurfaces, UiCommandMenuSection.File, busy, this.ShowConfig)
            {
                ToolbarLabel = AppText.T("web.status.config"),
                SecondaryToolbar = true,
                ToolbarOrder = 10
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.scanInput"), "F5", "folder_open", allSurfaces, UiCommandMenuSection.Actions, busy || unconfigured, null)
            {
                AsyncCallback = this.DoScanAsync,
                ToolbarLabel = AppText.T("web.status.scan"),
                ToolbarOrder = 10
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.split.analyzeSelected"), "F6", "manage_search", allSurfaces, UiCommandMenuSection.Actions, busy || unconfigured, this.DoAnalyzeSplitSelected)
            {
                ToolbarLabel = AppText.T("web.status.split.analyzeSelected"),
                ToolbarOrder = 15
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.split.analyzeAll"), "F7", "checklist", allSurfaces, UiCommandMenuSection.Actions, busy || unconfigured, this.DoAnalyzeSplitAll)
            {
                ToolbarLabel = AppText.T("web.status.split.analyzeAll"),
                ToolbarOrder = 17
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.context.split.skip"), "F8", "block", UiCommandPlacement.Menu, UiCommandMenuSection.Actions, busy || unconfigured, this.ToggleSplitSkip));
            // Editor di taglio sul file selezionato
            commands.Add(new UiCommandDefinition(AppText.T("web.split.openEditor"), "F4", "edit", allSurfaces, UiCommandMenuSection.Actions, busy || unconfigured || this._splitResetInProgress || this._selectedSplitRecord == null, () => this.OpenSplitEditor())
            {
                ToolbarLabel = AppText.T("web.status.split.openEditor"),
                ToolbarOrder = 18
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.split.splitSelected"), "F9", "content_cut", allSurfaces, UiCommandMenuSection.Actions, busy || unconfigured || this._splitReviewStage != null, () => this.DoSplitSelected(false))
            {
                ToolbarLabel = AppText.T("web.status.split.splitSelected"),
                ToolbarOrder = 19
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.splitAll"), "F10", "call_split", allSurfaces, UiCommandMenuSection.Actions, busy || unconfigured || this._splitReviewStage != null, this.DoMergeAll)
            {
                ToolbarLabel = AppText.T("web.status.splitAll"),
                ToolbarOrder = 20
            });
            // Comando distinto dalle modalità di taglio (C10, C11)
            commands.Add(new UiCommandDefinition(AppText.T("web.splitJoin.menu"), "", "merge", UiCommandPlacement.Menu | UiCommandPlacement.Toolbar, UiCommandMenuSection.Actions, busy || this._splitReviewStage != null, null)
            {
                AsyncCallback = this.DoOpenSplitJoinAsync,
                ToolbarLabel = AppText.T("web.splitJoin.toolbar"),
                SecondaryToolbar = true,
                ToolbarOrder = 30
            });
        }

        /// <summary>
        /// Aggiunge i comandi Remux
        /// </summary>
        /// <param name="commands">Lista destinazione</param>
        /// <param name="busy">Stato operativo globale</param>
        private void AddRemuxUiCommands(List<UiCommandDefinition> commands, bool busy)
        {
            UiCommandPlacement allSurfaces = UiCommandPlacement.Menu | UiCommandPlacement.Toolbar;
            // La card con il lavoro di un Project non cambia i suoi file; aperta su un episodio lavora solo su quello
            bool owned = this.ProjectOrchestrator.OwnsRemux;
            bool episode = this.RemuxOpenOnEpisode;

            commands.Add(new UiCommandDefinition(AppText.T("web.remux.clear"), "", "clear_all", allSurfaces, UiCommandMenuSection.File, this.Orchestrator.IsBusy || owned, null)
            {
                AsyncCallback = this.DoClearAsync,
                ToolbarLabel = AppText.T("web.remux.clear"),
                SecondaryToolbar = true, ToolbarOrder = 15
            });

            commands.Add(new UiCommandDefinition(AppText.T("web.remux.configure"), "F2", "settings", allSurfaces, UiCommandMenuSection.File, busy, this.ShowConfig)
            {
                ToolbarLabel = AppText.T("web.remux.configure"),
                SecondaryToolbar = true,
                ToolbarOrder = 10
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.scanFile"), "F5", "folder_open", allSurfaces, UiCommandMenuSection.Actions, busy || owned, null)
            {
                AsyncCallback = this.DoScanAsync,
                ToolbarLabel = AppText.T("web.status.scan"),
                ToolbarOrder = 10
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.analyzeSelected"), "F6", "manage_search", allSurfaces, UiCommandMenuSection.Actions, busy, this.DoAnalyzeSelected)
            {
                ToolbarLabel = AppText.T("web.status.analyze"),
                ToolbarOrder = 20
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.analyzeAll"), "F7", "travel_explore", allSurfaces, UiCommandMenuSection.Actions, busy || episode, this.DoAnalyzeAll)
            {
                ToolbarOrder = 30
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.skipUnskip"), "F8", "skip_next", allSurfaces, UiCommandMenuSection.Actions, busy || episode, this.DoToggleSkip)
            {
                ToolbarLabel = AppText.T("web.status.skip"),
                ToolbarOrder = 40
            });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.processSelected"), "F9", "merge_type", allSurfaces, UiCommandMenuSection.Actions, busy || episode || this.IsRemuxSelectionOnlyOverwrittenDone(), this.DoMergeSelected)
            {
                ToolbarLabel = AppText.T("web.status.process"),
                ToolbarOrder = 50
            });
            // Sull'episodio F10 è di «Salva nel Project», che prende il posto del comando che avvia
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.processAll"), episode ? "" : "F10", "done_all", allSurfaces, UiCommandMenuSection.Actions, busy || episode, this.DoMergeAll)
            {
                ToolbarOrder = 60
            });
            if (episode)
            {
                UiCommandDefinition save = ProjectCardContext.CreateSaveCommand(busy, this.SaveEpisodeToProjectAsync);
                save.ToolbarOrder = 70;
                commands.Add(save);
            }
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.toolPaths"), "", "", UiCommandPlacement.Menu, UiCommandMenuSection.Settings, busy, null) { AsyncCallback = this.ShowToolPathsAsync });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.ai"), "", "", UiCommandPlacement.Menu, UiCommandMenuSection.Settings, busy, null) { AsyncCallback = this.ShowAiSettingsAsync });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.mediaCatalog"), "", "", UiCommandPlacement.Menu, UiCommandMenuSection.Settings, busy, null) { AsyncCallback = this.ShowMediaCatalogSettingsAsync });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.audio"), "", "", UiCommandPlacement.Menu, UiCommandMenuSection.Settings, busy, null) { AsyncCallback = this.ShowAudioSettingsAsync });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.advancedSettings"), "", "", UiCommandPlacement.Menu, UiCommandMenuSection.Settings, busy, null) { AsyncCallback = this.ShowAdvancedSettingsAsync });
            commands.Add(new UiCommandDefinition(AppText.T("web.menu.encodingProfiles"), "", "", UiCommandPlacement.Menu, UiCommandMenuSection.Settings, busy, null) { AsyncCallback = this.ShowEncodingProfilesAsync });
        }

        /// <summary>
        /// Scrive nel Project il lavoro a mano dell'episodio su cui il Project ha aperto la card Remux
        /// </summary>
        private Task SaveEpisodeToProjectAsync()
        {
            ProjectCardSession session = this.ProjectCardContext.For(Options.MODE_REMUX);
            string label = session != null ? this.ProjectOrchestrator.SaveEpisodeWork(session.ElementId) : "";
            if (label.Length > 0)
                this.NotificationService.Notify(NotificationSeverity.Success, AppText.T("web.toolbox.project.saveToProject"), AppText.F("web.toolbox.project.workSaved", label), 6000);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Mostra dialog configurazione
        /// </summary>
        private void ShowConfig()
        {
            if (this.ToolboxCatalog.IsAnyBusy() || this._showConfig) return;
            this._showConfig = true;
            if (this._currentCardId == Options.MODE_REMUX) _ = this.ShowRemuxConfigAsync();
            else if (this._currentCardId == Options.MODE_SPLIT) _ = this.ShowSplitConfigAsync();
        }

        /// <summary>
        /// Apre il wizard di configurazione Split nel dialog Radzen
        /// </summary>
        private async Task ShowSplitConfigAsync()
        {
            try
            {
                // Il focus trap legacy della pagina non deve concorrere con quello nativo Radzen.
                if (this._jsModule != null)
                {
                    await this._jsModule.InvokeVoidAsync("releaseKeyboard");
                }
                DialogOptions host = new DialogOptions
                {
                    Width = "min(96rem, 96vw)", Height = "min(58rem, 94vh)", CloseDialogOnOverlayClick = false,
                    ContentCssClass = "rf-remux-dialog-content",
                    CloseDialogOnEsc = true, AutoFocusFirstElement = true, CloseAriaLabel = AppText.T("web.common.cancel")
                };
                await this.DialogService.OpenAsync<SplitConfigWizardComponent>(AppText.T("web.splitWizard.title"),
                    new Dictionary<string, object>
                    {
                        { "Options", this.SplitOrchestrator.CurrentOptions }, { "JsModule", this._jsModule }, { "HostOptions", host },
                        { "ApplyConfiguration", new Func<Options, string>(this.ApplySplitConfiguration) }
                    }, host);
            }
            finally
            {
                this._showConfig = false;
                if (this._jsModule != null && this._dotNetRef != null)
                    await this._jsModule.InvokeVoidAsync("captureKeyboard", this._dotNetRef);
                await this.InvokeAsync(this.StateHasChanged);
            }
        }

        /// <summary>
        /// Applica la configurazione Split confermata dal wizard e avvia la scansione
        /// </summary>
        /// <param name="opts">Opzioni costruite dal wizard</param>
        /// <returns>Stringa vuota se applicata, altrimenti il messaggio di errore</returns>
        private string ApplySplitConfiguration(Options opts)
        {
            string errorMessage;

            if (!this.SplitOrchestrator.ApplyOptions(opts, out errorMessage))
            {
                if (!string.IsNullOrEmpty(errorMessage))
                    this.SplitOrchestrator.Log(errorMessage);
                return string.IsNullOrEmpty(errorMessage) ? AppText.T("validation.invalidConfig") : errorMessage;
            }

            this._splitReviewStage = "scan";
            this._splitReviewScanObserved = false;
            this._splitReturnFocus = true;
            this.SplitOrchestrator.Scan();
            return "";
        }

        private async Task ShowRemuxConfigAsync()
        {
            try
            {
                // Con il lavoro di un Project il wizard configura la sua corsia: salva nel Project e ricalcola il lavoro
                string laneId = this.ProjectOrchestrator.RemuxLaneId;
                if (laneId.Length > 0)
                {
                    if (this._jsModule != null)
                        await this._jsModule.InvokeVoidAsync("releaseKeyboard");
                    (string title, string warning, bool saved) = await ProjectPage.ConfigureRemuxAsync(this.DialogService, this._jsModule, this.ProjectOrchestrator, laneId);
                    if (warning.Length > 0)
                        this.NotificationService.Notify(NotificationSeverity.Warning, title, warning, 8000);
                    else if (saved)
                        this.NotificationService.Notify(NotificationSeverity.Success, title, AppText.T("web.toolbox.project.remuxSavedNotify"), 6000);
                    return;
                }
                this.InvalidateRemuxTrackUiStateIfInputsChanged();
                // Il focus trap legacy della pagina non deve concorrere con quello nativo Radzen.
                if (this._jsModule != null)
                {
                    await this._jsModule.InvokeVoidAsync("releaseKeyboard");
                }
                DialogOptions host = new DialogOptions
                {
                    Width = "min(96rem, 96vw)", Height = "min(58rem, 94vh)", CloseDialogOnOverlayClick = false,
                    ContentCssClass = "rf-remux-dialog-content",
                    CloseDialogOnEsc = true, AutoFocusFirstElement = true, CloseAriaLabel = AppText.T("web.common.cancel")
                };
                await this.DialogService.OpenAsync<RemuxConfigWizardComponent>(AppText.T("web.remux.configure"),
                    new Dictionary<string, object>
                    {
                        { "Options", this.Orchestrator.CurrentOptions }, { "MuxKind", this._remuxMuxKind },
                        { "PresetName", this._remuxPresetName }, { "JsModule", this._jsModule }, { "HostOptions", host },
                        { "TrackUiState", this._remuxTrackUiState?.Clone() },
                        { "PreviewRequest", this._remuxPreviewRequest }, { "PreviewSnapshot", this._remuxPreviewSnapshot },
                        { "ApplyConfiguration", new Func<RemuxConfigurationDraft, Task<RemuxApplyResult>>(this.Orchestrator.ApplyConfigurationAsync) },
                        { "OnApplied", EventCallback.Factory.Create<RemuxConfigurationDraft>(this, this.RemuxConfigurationApplied) }
                    }, host);
            }
            finally
            {
                this._showConfig = false;
                if (this._jsModule != null && this._dotNetRef != null)
                    await this._jsModule.InvokeVoidAsync("captureKeyboard", this._dotNetRef);
                await this.InvokeAsync(this.StateHasChanged);
            }
        }

        private void RemuxConfigurationApplied(RemuxConfigurationDraft draft)
        {
            this._remuxMuxKind = draft.MuxKind;
            this._remuxPresetName = draft.PresetName;
            this._remuxTrackUiState = draft.CaptureTrackUiState();
            // L'anteprima resta riusabile alla prossima apertura finché gli input non cambiano
            this._remuxPreviewRequest = draft.HasCurrentSnapshot ? draft.SnapshotRequest : null;
            this._remuxPreviewSnapshot = draft.HasCurrentSnapshot ? draft.Snapshot : null;
            this._records = this.Orchestrator.GetRecords();
            this.NormalizeSelection();
            this.SyncSelectedFromOrchestrator();
        }

        private void InvalidateRemuxTrackUiStateIfInputsChanged()
        {
            if (this._remuxTrackUiState == null) return;
            Options options = this.Orchestrator.CurrentOptions;
            if (options.ExplicitTrackSelection == null || !this._remuxTrackUiState.Matches(RemuxPreviewRequest.FromOptions(options))) this._remuxTrackUiState = null;
        }

        /// <summary>
        /// Apre un dialog applicativo: il flag resta attivo finché il dialog è aperto e blocca le scorciatoie globali
        /// </summary>
        /// <typeparam name="T">Contenuto del dialog</typeparam>
        /// <param name="setOpen">Imposta il flag del dialog</param>
        /// <param name="title">Titolo del dialog</param>
        /// <param name="parameters">Parametri del contenuto</param>
        /// <param name="options">Opzioni del dialog</param>
        /// <returns>Esito restituito dal contenuto</returns>
        private async Task<object> OpenAppDialogAsync<T>(Action<bool> setOpen, string title, Dictionary<string, object> parameters, DialogOptions options) where T : AppDialogContentBase
        {
            object result;

            setOpen(true);
            try
            {
                result = await AppDialogs.OpenAsync<T>(this.DialogService, title, parameters, options, this._jsModule);
            }
            finally
            {
                setOpen(false);
                await this.InvokeAsync(this.StateHasChanged);
            }

            return result;
        }

        /// <summary>
        /// Apre il picker input metadata
        /// </summary>
        private async Task ShowMetadataInputPickerAsync()
        {
            await this.BrowseMetadataPathAsync(0, true, true);
        }

        /// <summary>
        /// Mostra dialog preset metadata
        /// </summary>
        private async Task ShowMetadataPresetAsync()
        {
            Dictionary<string, object> parameters = new Dictionary<string, object>();

            this._metadataPresetFiles = this.MetadataOrchestrator.GetPresetFiles();
            parameters.Add(nameof(MetadataPresetDialogComponent.Options), this.MetadataOrchestrator.CurrentOptions);
            parameters.Add(nameof(MetadataPresetDialogComponent.Records), this._metadataRecords);
            await this.OpenAppDialogAsync<MetadataPresetDialogComponent>(open => this._showMetadataPreset = open, AppText.T("web.metadata.presetDialog.title"), parameters,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_FULL, AppDialogs.HEIGHT_FULL, this._jsModule));
            this._metadataPresetFiles = this.MetadataOrchestrator.GetPresetFiles();
        }

        /// <summary>
        /// Mostra dettaglio metadata mappato
        /// </summary>
        /// <param name="simulated">True per dettaglio simulato</param>
        private async Task ShowMetadataMappedInfoAsync(bool simulated)
        {
            Dictionary<string, object> parameters = new Dictionary<string, object>();

            parameters.Add(nameof(MetadataMappedInfoDialogComponent.Record), this._selectedMetadataRecord);
            parameters.Add(nameof(MetadataMappedInfoDialogComponent.Simulated), simulated);
            await this.OpenAppDialogAsync<MetadataMappedInfoDialogComponent>(open => this._showMetadataMappedInfo = open,
                MetadataMappedInfoDialogComponent.BuildTitle(this._selectedMetadataRecord, false, simulated), parameters,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_FULL, AppDialogs.HEIGHT_FULL, this._jsModule));
        }

        /// <summary>
        /// Mostra editor manuale metadata per il file selezionato
        /// </summary>
        private async Task ShowMetadataManualEditAsync()
        {
            Dictionary<string, object> parameters;
            object result;

            if (this._currentCardId != Options.MODE_METADATA)
                return;

            if (this._selectedMetadataRecord == null)
            {
                this.MetadataOrchestrator.Log(AppText.T("web.dashboard.noFileSelected"));
                return;
            }

            this.MetadataOrchestrator.PopulateSelectedTags(this.MetadataOrchestrator.SelectedIndex);
            this._metadataRecords = this.MetadataOrchestrator.GetRecords();
            this.SyncSelectedFromMetadataOrchestrator();

            parameters = new Dictionary<string, object>();
            parameters.Add(nameof(MetadataMappedInfoDialogComponent.Record), this._selectedMetadataRecord);
            parameters.Add(nameof(MetadataMappedInfoDialogComponent.Editable), true);
            result = await this.OpenAppDialogAsync<MetadataMappedInfoDialogComponent>(open => this._showMetadataManualEdit = open,
                MetadataMappedInfoDialogComponent.BuildTitle(this._selectedMetadataRecord, true, false), parameters,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_FULL, AppDialogs.HEIGHT_FULL, this._jsModule));
            if (result is List<MkvMetadataChange> changes)
                this.ApplyMetadataManualEdit(changes);
        }

        /// <summary>
        /// Applica modifiche manuali metadata
        /// </summary>
        /// <param name="changes">Modifiche manuali</param>
        private void ApplyMetadataManualEdit(List<MkvMetadataChange> changes)
        {
            this.MetadataOrchestrator.ApplyManualChanges(this.MetadataOrchestrator.SelectedIndex, changes);
        }

        /// <summary>
        /// Applica preset metadata selezionato
        /// </summary>
        /// <param name="presetPath">Percorso preset</param>
        private void ApplyMetadataPreset(string presetPath)
        {
            Options opts = this.MetadataOrchestrator.CurrentOptions;
            string errorMessage;

            opts.Metadata.PresetPath = presetPath != null ? presetPath : "";
            if (this.MetadataOrchestrator.ApplyOptions(opts, out errorMessage))
            {
                this._showMetadataPreset = false;
                this._metadataPresetFiles = this.MetadataOrchestrator.GetPresetFiles();
            }
            else if (!string.IsNullOrEmpty(errorMessage))
            {
                this.MetadataOrchestrator.Log(errorMessage);
                this.NotificationService.Notify(NotificationSeverity.Warning, AppText.T("web.metadata.notify.invalidConfigTitle"), errorMessage, 8000);
            }
        }

        /// <summary>
        /// Cambia preset metadata dal dropdown principale
        /// </summary>
        /// <param name="value">Preset scelto, vuoto per nessun preset</param>
        private void ChangeMetadataPreset(string value)
        {
            this.ApplyMetadataPreset(value ?? "");
        }

        /// <summary>
        /// Cambia input metadata dalla toolbar
        /// </summary>
        /// <param name="value">Percorso digitato</param>
        private void ChangeMetadataSourcePath(string value)
        {
            MkvMetadataOptions metadata = this.GetMetadataOptions();
            metadata.SourcePath = value != null ? value.Trim() : "";
            this.ApplyMetadataRuntimeOptions(true);
        }

        /// <summary>
        /// Cambia output metadata dalla toolbar
        /// </summary>
        /// <param name="value">Percorso digitato</param>
        private void ChangeMetadataOutputDir(string value)
        {
            MkvMetadataOptions metadata = this.GetMetadataOptions();
            metadata.OutputDir = value != null ? value.Trim() : "";
            this.ApplyMetadataRuntimeOptions(false);
        }

        /// <summary>
        /// Cambia policy output metadata dalla toolbar
        /// </summary>
        /// <param name="value">Valore policy scelto</param>
        private void ChangeMetadataOutputPolicy(string value)
        {
            MkvMetadataOptions metadata = this.GetMetadataOptions();
            metadata.OutputPolicy = value == "output" ? MkvMetadataOutputPolicy.OutputPath : MkvMetadataOutputPolicy.Overwrite;
            this.ApplyMetadataRuntimeOptions(false);
        }

        /// <summary>
        /// Alterna scan ricorsivo metadata
        /// </summary>
        private void ToggleMetadataRecursive()
        {
            MkvMetadataOptions metadata = this.GetMetadataOptions();
            metadata.Recursive = !metadata.Recursive;
            this.ApplyMetadataRuntimeOptions(true);
        }

        /// <summary>
        /// Alterna preservazione cartelle metadata
        /// </summary>
        private void ToggleMetadataPreserveFolderStructure()
        {
            MkvMetadataOptions metadata = this.GetMetadataOptions();
            metadata.PreserveFolderStructure = !metadata.PreserveFolderStructure;
            this.ApplyMetadataRuntimeOptions(false);
        }

        /// <summary>
        /// Alterna la sovrascrittura degli output metadata già presenti
        /// </summary>
        private void ToggleMetadataOverwriteOutput()
        {
            MkvMetadataOptions metadata = this.GetMetadataOptions();
            metadata.OverwriteOutput = !metadata.OverwriteOutput;
            this.ApplyMetadataRuntimeOptions(false);
        }

        /// <summary>
        /// Restituisce valore select policy output metadata
        /// </summary>
        /// <returns>Valore select policy</returns>
        private string GetMetadataOutputPolicyValue()
        {
            return this.GetMetadataOptions().OutputPolicy == MkvMetadataOutputPolicy.OutputPath ? "output" : "overwrite";
        }

        /// <summary>
        /// Apre browser path per input o output metadata
        /// </summary>
        /// <param name="fieldIndex">Indice campo: 0 input, 1 output</param>
        /// <param name="showFiles">True per mostrare file</param>
        /// <param name="allowCurrentFolderSelection">True per permettere cartella corrente</param>
        private async Task BrowseMetadataPathAsync(int fieldIndex, bool showFiles, bool allowCurrentFolderSelection)
        {
            MkvMetadataOptions metadata = this.GetMetadataOptions();
            string initialPath;
            string selectedPath;

            if (fieldIndex == 0)
                initialPath = metadata.SourcePath;
            else if (fieldIndex == 1)
                initialPath = !string.IsNullOrEmpty(metadata.OutputDir) ? metadata.OutputDir : this.MetadataOrchestrator.CurrentOptions.DestinationFolder;
            else
                initialPath = "";

            this._showMetadataPathBrowse = true;
            try
            {
                selectedPath = await AppDialogs.BrowseAsync(this.DialogService, this._jsModule, initialPath, showFiles, allowCurrentFolderSelection, new List<string> { "mkv" });
            }
            finally
            {
                this._showMetadataPathBrowse = false;
            }

            this.ApplyMetadataPathBrowse(fieldIndex, selectedPath);
            await this.InvokeAsync(this.StateHasChanged);
        }

        /// <summary>
        /// Applica path selezionato dal browser metadata
        /// </summary>
        /// <param name="fieldIndex">Indice campo: 0 input, 1 output</param>
        /// <param name="selectedPath">Percorso selezionato</param>
        private void ApplyMetadataPathBrowse(int fieldIndex, string selectedPath)
        {
            if (string.IsNullOrEmpty(selectedPath))
                return;

            MkvMetadataOptions metadata = this.GetMetadataOptions();
            if (fieldIndex == 0)
            {
                metadata.SourcePath = selectedPath;
                this.ApplyMetadataRuntimeOptions(true);
            }
            else if (fieldIndex == 1)
            {
                metadata.OutputPolicy = MkvMetadataOutputPolicy.OutputPath;
                metadata.OutputDir = selectedPath;
                this.ApplyMetadataRuntimeOptions(false);
            }
        }

        /// <summary>
        /// Restituisce opzioni metadata correnti garantendo istanza valida
        /// </summary>
        /// <returns>Opzioni metadata correnti</returns>
        private MkvMetadataOptions GetMetadataOptions()
        {
            Options opts = this.MetadataOrchestrator.CurrentOptions;
            if (opts.Metadata == null)
                opts.Metadata = new MkvMetadataOptions();

            return opts.Metadata;
        }

        /// <summary>
        /// Applica opzioni runtime metadata modificate dalla toolbar
        /// </summary>
        /// <param name="clearRecords">True per svuotare record già scansionati</param>
        private void ApplyMetadataRuntimeOptions(bool clearRecords)
        {
            Options opts = this.MetadataOrchestrator.CurrentOptions;
            MkvMetadataOptions metadata = this.GetMetadataOptions();
            string errorMessage;

            metadata.SourcePath = metadata.SourcePath != null ? metadata.SourcePath.Trim() : "";
            metadata.OutputDir = metadata.OutputDir != null ? metadata.OutputDir.Trim() : "";
            metadata.DryRun = false;
            opts.Mode = Options.MODE_METADATA;
            opts.SourceFolder = metadata.SourcePath;
            opts.DestinationFolder = metadata.OutputDir;
            opts.Recursive = metadata.Recursive;
            opts.DryRun = false;
            opts.Overwrite = metadata.OutputPolicy == MkvMetadataOutputPolicy.Overwrite;

            if (this.MetadataOrchestrator.ApplyOptions(opts, out errorMessage))
            {
                if (clearRecords)
                    this.MetadataOrchestrator.Clear();
            }
            else if (!string.IsNullOrEmpty(errorMessage))
            {
                this.MetadataOrchestrator.Log(errorMessage);
                this.NotificationService.Notify(NotificationSeverity.Warning, AppText.T("web.metadata.notify.invalidConfigTitle"), errorMessage, 8000);
            }
        }

        /// <summary>
        /// Clear modalità corrente
        /// </summary>
        private async Task DoClearAsync()
        {
            if (this._currentCardId == Options.MODE_REMUX)
            {
                if (this.ProjectOrchestrator.OwnsRemux || !this.Orchestrator.Clear()) return;
                this._selection = new RowSelectionState();
                this._records = this.Orchestrator.GetRecords();
                this._selectedRecord = null;
                this._showConfig = false;
                this.CloseEditMapEditor();
                this.CloseContextMenu();
                this._contextMenuCommands.Clear();
                this._remuxPresetName = "";
                this._remuxMuxKind = RemuxMuxKind.Simple;
                this._remuxTrackUiState = null;
                this._remuxPreviewRequest = null;
                this._remuxPreviewSnapshot = null;
                return;
            }
            if (this._currentCardId == Options.MODE_SPLIT)
            {
                if (this._splitResetInProgress || !this.SplitOrchestrator.Clear()) return;
                this._splitSelection = new RowSelectionState();
                this._splitRecords = this.SplitOrchestrator.GetRecords();
                this._selectedSplitRecord = null;
                this._showConfig = false;
                this._splitReviewStage = null;
                this.CloseContextMenu();
                this._contextMenuCommands.Clear();
                return;
            }
            if (this._currentCardId == Options.MODE_METADATA)
            {
                this.MetadataOrchestrator.Clear();
                await this.ShowMetadataInputPickerAsync();
            }
        }

        /// <summary>
        /// Mostra dialog percorsi tool
        /// </summary>
        private async Task ShowToolPathsAsync()
        {
            await this.OpenAppDialogAsync<ToolPathsDialogComponent>(open => this._showToolPaths = open, AppText.T("web.toolPaths.title"), null,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_STANDARD, null, this._jsModule));
        }

        /// <summary>
        /// Mostra dialog impostazioni AI e aggiorna la disponibilità dell'AI alla chiusura
        /// </summary>
        private async Task ShowAiSettingsAsync()
        {
            await this.OpenAppDialogAsync<AiSettingsDialogComponent>(open => this._showAiSettings = open, AppText.T("web.aiSettings.title"), null,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_AI_SETTINGS, null, this._jsModule));
            this.RefreshAiConfigured();
        }

        /// <summary>
        /// Mostra dialog impostazioni dei cataloghi media
        /// </summary>
        private async Task ShowMediaCatalogSettingsAsync()
        {
            await this.OpenAppDialogAsync<MediaCatalogSettingsDialogComponent>(open => this._showMediaCatalogSettings = open, AppText.T("web.mediaCatalogSettings.title"), null,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_AI_SETTINGS, null, this._jsModule));
        }

        /// <summary>
        /// Mostra l'abbinamento dei file Metadata a un titolo del catalogo
        /// </summary>
        private async Task ShowMediaCatalogMatchAsync()
        {
            Dictionary<string, object> parameters;

            if (this._currentCardId != Options.MODE_METADATA || this.MetadataOrchestrator.IsBusy)
                return;
            if (this.MetadataInProject)
            {
                if (await ProjectPage.ConfigureCatalogAsync(this.DialogService, this.ProjectOrchestrator))
                    this.NotificationService.Notify(NotificationSeverity.Success, AppText.T("web.toolbox.project.stepName.Catalog"), AppText.T("web.toolbox.project.catalogSavedNotify"), 6000);
                return;
            }

            parameters = new Dictionary<string, object>();
            parameters.Add(nameof(MediaCatalogMatchDialogComponent.Files), this.MetadataOrchestrator.GetRecords().ConvertAll(record => record.InputFile));
            await this.OpenAppDialogAsync<MediaCatalogMatchDialogComponent>(open => this._showMediaCatalogMatch = open, AppText.T("web.mediaCatalogMatch.title"), parameters,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_AI_WIZARD, null, this._jsModule));
        }

        /// <summary>
        /// Salva nel Project il preset scelto nella card; un preset che rimuove o riordina tracce, e quindi rimuxa, chiede conferma
        /// </summary>
        private async Task SavePresetToProjectAsync()
        {
            string path = this.GetMetadataOptions().PresetPath;
            string title = AppText.T("web.toolbox.project.saveToProject");
            MkvMetadataPreset preset;

            if (string.IsNullOrEmpty(path))
            {
                this.NotificationService.Notify(NotificationSeverity.Warning, title, AppText.T("web.toolbox.project.presetRequired"), 6000);
                return;
            }
            try
            {
                preset = new MetadataPresetService(AppSettingsService.Instance.ConfigFolder).Load(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is ArgumentException || ex is JsonException)
            {
                this.NotificationService.Notify(NotificationSeverity.Error, title, ex.Message, 8000);
                return;
            }
            if (ProjectPresetConfiguration.RemuxesTracks(preset) && !await AppDialogs.ConfirmAsync(this.DialogService, AppText.T("web.toolbox.project.presetRemuxTitle"),
                    AppText.T("web.toolbox.project.presetRemuxMessage"), AppText.T("web.toolbox.project.saveToProject"), AppText.T("web.common.cancel")))
                return;

            string error = this.ProjectOrchestrator.SavePreset(path, string.IsNullOrWhiteSpace(preset.Name) ? Path.GetFileNameWithoutExtension(path) : preset.Name);
            if (error.Length > 0)
                this.NotificationService.Notify(NotificationSeverity.Error, title, error, 8000);
            else
                this.NotificationService.Notify(NotificationSeverity.Success, title, AppText.T("web.toolbox.project.presetSavedNotify"), 6000);
        }

        /// <summary>
        /// Mostra wizard preset Metadata con AI
        /// </summary>
        private async Task ShowMetadataAiWizardAsync()
        {
            Dictionary<string, object> parameters;

            if (this._currentCardId != Options.MODE_METADATA || this.MetadataOrchestrator.IsBusy)
                return;

            parameters = new Dictionary<string, object>();
            parameters.Add(nameof(MetadataAiWizardComponent.OnSaveAndActivate), EventCallback.Factory.Create<string>(this, this.ActivateAiPreset));
            parameters.Add(nameof(MetadataAiWizardComponent.OnSaveAndApply), EventCallback.Factory.Create<string>(this, this.SaveAndApplyAiPreset));
            parameters.Add(nameof(MetadataAiWizardComponent.OnApplyTemporary), EventCallback.Factory.Create<string>(this, this.ApplyTemporaryAiPreset));
            await this.OpenAppDialogAsync<MetadataAiWizardComponent>(open => this._showMetadataAiWizard = open, MetadataAiWizardComponent.GetInitialTitle(), parameters,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_AI_WIZARD, null, this._jsModule));
        }

        /// <summary>
        /// Chiude il wizard e attiva il preset appena salvato
        /// </summary>
        /// <param name="presetPath">Percorso preset salvato</param>
        private void ActivateAiPreset(string presetPath)
        {
            this.ApplyMetadataPreset(presetPath);
        }

        /// <summary>
        /// Chiude il wizard, attiva il preset salvato e avvia analisi e applicazione
        /// </summary>
        /// <param name="presetPath">Percorso preset salvato</param>
        private void SaveAndApplyAiPreset(string presetPath)
        {
            this._metadataPresetFiles = this.MetadataOrchestrator.GetPresetFiles();
            this.MetadataOrchestrator.AnalyzeAndApplyAll(presetPath, false);
        }

        /// <summary>
        /// Chiude il wizard e avvia analisi e applicazione con il preset temporaneo
        /// </summary>
        /// <param name="presetPath">Percorso preset temporaneo</param>
        private void ApplyTemporaryAiPreset(string presetPath)
        {
            this.MetadataOrchestrator.AnalyzeAndApplyAll(presetPath, true);
        }

        /// <summary>
        /// Mostra dialog impostazioni audio
        /// </summary>
        private async Task ShowAudioSettingsAsync()
        {
            await this.OpenAppDialogAsync<AudioSettingsDialogComponent>(open => this._showAudioSettings = open, AppText.T("web.audioSettings.title"), null,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_STANDARD, null, this._jsModule));
        }

        /// <summary>
        /// Mostra dialog impostazioni avanzate
        /// </summary>
        private async Task ShowAdvancedSettingsAsync()
        {
            await this.OpenAppDialogAsync<AdvancedSettingsDialogComponent>(open => this._showAdvancedSettings = open, AppText.T("web.advanced.title"), null,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_STANDARD, null, this._jsModule));
        }

        /// <summary>
        /// Mostra dialog delay del record selezionato e applica i valori confermati
        /// </summary>
        private async Task ShowDelayAsync()
        {
            Dictionary<string, object> parameters;
            object result;

            if (this._selectedRecord == null)
                return;

            parameters = new Dictionary<string, object>();
            parameters.Add(nameof(DelayDialogComponent.Record), this._selectedRecord);
            result = await this.OpenAppDialogAsync<DelayDialogComponent>(open => this._showDelay = open, AppText.F("web.delay.title", this._selectedRecord.SourceFileName), parameters,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_COMPACT, null, this._jsModule));
            if (result is ValueTuple<int, int> delays)
                this.ApplyDelay(delays);
        }

        /// <summary>
        /// Applica delay per-file
        /// </summary>
        /// <param name="delays">Tupla (audioDelay, subDelay) in ms</param>
        private void ApplyDelay((int, int) delays)
        {
            if (this.Orchestrator.SelectedIndex >= 0)
                this.Orchestrator.UpdateDelay(this.Orchestrator.SelectedIndex, delays.Item1, delays.Item2);
        }

        /// <summary>
        /// Apre l'editor EditMap sul record Remux selezionato
        /// </summary>
        private void ShowEditMapEditor()
        {
            int index = this.Orchestrator.SelectedIndex;
            if (index < 0 || index >= this._records.Count)
                return;

            FileProcessingRecord record = this._records[index];
            if (record == null || string.IsNullOrEmpty(record.SourceFilePath) || string.IsNullOrEmpty(record.LangFilePath))
                return;
            if (this.Orchestrator.CurrentOptions != null && this.Orchestrator.CurrentOptions.FrameSync && !this.Orchestrator.CurrentOptions.DeepAnalysis &&
                (record.FrameSyncResult == null || !record.FrameSyncResult.Success))
                return;

            // Con un'operazione in corso gli episodi ancora in coda non sono modificabili: la coda di AnalyzeAll e'
            // fotografata all'avvio e i record che deve ancora processare vengono mutati in place, cancellando la mappa manuale
            if (this.Orchestrator.IsBusy)
            {
                if (record.Status != FileStatus.Analyzed && record.Status != FileStatus.Error && record.Status != FileStatus.MuxError)
                    return;
            }
            else if (record.Status != FileStatus.Pending && record.Status != FileStatus.Analyzed && record.Status != FileStatus.Error && record.Status != FileStatus.MuxError &&
                !(record.Status == FileStatus.Done && !this.Orchestrator.CurrentOptions.Overwrite))
            {
                return;
            }

            this._editMapRecordIndex = index;
            this._editMapRecord = record;
            this._showEditMapEditor = true;
        }

        /// <summary>
        /// Apre l'editor sul record Split selezionato; il componente acquisisce il documento tramite OpenEditorAsync.
        /// </summary>
        private void OpenSplitEditor()
        {
            int index = this.SplitOrchestrator.SelectedIndex;

            if (this.SplitOrchestrator.IsBusy || this._splitResetInProgress || index < 0 || index >= this._splitRecords.Count)
                return;

            MkvSplitRecord record = this._splitRecords[index];
            if (record == null)
            {
                this.NotificationService.Notify(NotificationSeverity.Warning, AppText.T("web.splitEditor.notAnalyzed"), AppText.T("web.splitEditor.analyzeFirst"), 6000);
                return;
            }

            this._splitEditorIndex = index;
            this._splitEditorRecord = record;
            this._showSplitEditor = true;
        }

        /// <summary>
        /// Chiude l'editor visuale dei segmenti
        /// </summary>
        private void CloseSplitEditor()
        {
            this._splitReturnFocus = true;
            this._showSplitEditor = false;
            this._splitEditorRecord = null;
            this._splitEditorIndex = -1;
        }

        /// <summary>
        /// Riporta il record Split selezionato sotto la configurazione globale
        /// </summary>
        private async Task ClearSplitOverrideAsync()
        {
            if (this._showSplitEditor || this.SplitOrchestrator.IsBusy || this._splitResetInProgress)
                return;

            int index = this.SplitOrchestrator.SelectedIndex;
            MkvSplitRecord record = index >= 0 && index < this._splitRecords.Count ? this._splitRecords[index] : null;

            if (record == null || !record.IsOverride)
                return;

            this._splitResetInProgress = true;
            SplitEditorSnapshot snapshot = null;
            try
            {
                SplitEditorOpenResult opened = await this.SplitOrchestrator.OpenEditorAsync(index, CancellationToken.None);
                snapshot = opened.Snapshot;
                if (snapshot == null)
                {
                    this.NotifySplitResetFailure(opened.Diagnostics);
                    return;
                }

                SplitApplyResult result = await this.SplitOrchestrator.ReapplyRuleAsync(snapshot.SessionId, CancellationToken.None);
                if (result.Status == SplitApplyStatus.Applied)
                    this.NotificationService.Notify(NotificationSeverity.Info, AppText.T("web.split.clearOverride"), AppText.F("web.split.overrideCleared", System.IO.Path.GetFileName(record.InputFile)), 5000);
                else
                    this.NotifySplitResetFailure(result.Diagnostics);
            }
            finally
            {
                if (snapshot != null) this.SplitOrchestrator.CloseEditor(snapshot.SessionId);
                this._splitResetInProgress = false;
                this.StateHasChanged();
            }
        }

        private void NotifySplitResetFailure(List<MkvSplitDiagnostic> diagnostics)
        {
            this.NotificationService.Notify(NotificationSeverity.Warning, AppText.T("web.split.clearOverride"), string.Join(Environment.NewLine, diagnostics.ConvertAll(item => item.Message)), 8000);
        }

        /// <summary>
        /// Applica i metadata chiedendo conferma quando l'operazione non è reversibile
        /// </summary>
        /// <param name="selectedIndex">Indice record selezionato, oppure -1 per tutti i record</param>
        private async Task ApplyMetadataAsync(int selectedIndex)
        {
            int fileCount;
            int trackRemovalCount;
            bool inPlace;
            string message;

            // Durante la conferma l'orchestrator non è ancora occupato: senza il controllo qui un doppio click aprirebbe due dialog
            if (this.MetadataOrchestrator.IsBusy || this._operationConfirming)
                return;

            if (this.MetadataOrchestrator.NeedsApplyConfirmation(selectedIndex, out fileCount, out trackRemovalCount, out inPlace))
            {
                message = inPlace
                    ? AppText.Count("web.metadata.confirmOverwrite", fileCount)
                    : AppText.Count("web.metadata.confirmApply", fileCount);

                if (trackRemovalCount > 0)
                    message += Environment.NewLine + AppText.Count("web.metadata.confirmTrackRemoval", trackRemovalCount);

                if (!await this.ConfirmOperationAsync(message, AppText.T("web.metadata.progress.apply")))
                    return;
            }

            if (this.MetadataOrchestrator.IsBusy)
                return;

            if (selectedIndex >= 0)
                this.MetadataOrchestrator.ApplySelected(selectedIndex);
            else
                this.MetadataOrchestrator.ApplyAll();
        }

        /// <summary>
        /// Chiede conferma con un dialog dell'applicazione, mai con il dialog nativo del browser
        /// </summary>
        /// <param name="message">Testo della conferma, anche su più righe</param>
        /// <param name="title">Titolo del dialog</param>
        /// <returns>True se l'utente conferma</returns>
        private async Task<bool> ConfirmAsync(string message, string title)
        {
            RenderFragment content = builder =>
            {
                builder.OpenElement(0, "div");
                builder.AddAttribute(1, "style", "white-space: pre-line;");
                builder.AddContent(2, message);
                builder.CloseElement();
            };

            return await this.DialogService.Confirm(content, title, new ConfirmOptions { OkButtonText = AppText.T("web.common.ok"), CancelButtonText = AppText.T("web.common.cancel"), CloseDialogOnOverlayClick = false }) == true;
        }

        /// <summary>
        /// Conferma che precede un'operazione Metadata o Split, segnata come aperta finché il dialog non si chiude. Il chiamante
        /// controlla prima che l'orchestrator sia libero e che nessuna di queste conferme sia già aperta
        /// </summary>
        /// <param name="message">Testo della conferma, anche su più righe</param>
        /// <param name="title">Titolo del dialog</param>
        /// <returns>True se l'utente conferma</returns>
        private async Task<bool> ConfirmOperationAsync(string message, string title)
        {
            this._operationConfirming = true;
            try
            {
                return await this.ConfirmAsync(message, title);
            }
            finally
            {
                this._operationConfirming = false;
            }
        }

        /// <summary>
        /// Chiede conferma prima di uno scan che azzera i segmenti costruiti nell'editor
        /// </summary>
        private async Task ConfirmSplitScanAsync()
        {
            // Durante la conferma l'orchestrator non è ancora occupato: senza il controllo qui un doppio click aprirebbe due dialog
            if (this.SplitOrchestrator.IsBusy || this._operationConfirming)
                return;

            bool confirmed = await this.ConfirmOperationAsync(AppText.Count("web.split.scanClearsOverrides", this.SplitOrchestrator.CountOverrides()), AppText.T("web.status.scan"));

            if (!confirmed)
                return;
            if (!this.SplitOrchestrator.IsBusy)
                this.SplitOrchestrator.Scan();
        }

        /// <summary>
        /// Chiude l'editor EditMap e libera lo snapshot aperto
        /// </summary>
        private void CloseEditMapEditor()
        {
            this._showEditMapEditor = false;
            this._editMapRecord = null;
            this._editMapRecordIndex = -1;
        }

        /// <summary>
        /// Applica la copia validata prodotta dall'editor EditMap
        /// </summary>
        /// <param name="request">Mappa e durate indicizzate</param>
        private void ApplyEditMap((EditMap Map, double SourceDurationMs, double LanguageDurationMs, double SourceTailToleranceMs) request)
        {
            if (this._editMapRecord == null)
                return;

            bool applied = this.Orchestrator.UpdateEditMap(this._editMapRecordIndex, this._editMapRecord.EpisodeId, this._editMapRecord.SourceFilePath, this._editMapRecord.LangFilePath, request.Map, request.SourceDurationMs, request.LanguageDurationMs, request.SourceTailToleranceMs, out string errorMessage);
            if (applied)
            {
                this.CloseEditMapEditor();
            }
            else
            {
                this.NotificationService.Notify(NotificationSeverity.Warning, AppText.T("web.editMap.applyFailed"), errorMessage, 8000);
            }
        }

        /// <summary>
        /// Mostra dialog info
        /// </summary>
        private async Task ShowInfoAsync()
        {
            await this.OpenAppDialogAsync<InfoDialogComponent>(open => this._showInfo = open, AppText.T("web.info.title"), null,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_STANDARD, null, this._jsModule));
        }

        /// <summary>
        /// Mostra dialog licenze
        /// </summary>
        private async Task ShowLicensesAsync()
        {
            await this.OpenAppDialogAsync<LicensesDialogComponent>(open => this._showLicenses = open, AppText.T("web.licenses.title"), null,
                AppDialogs.CreateOptions(AppDialogs.WIDTH_WIDE, null, this._jsModule));
        }

        /// <summary>
        /// Mostra dialog profili encoding
        /// </summary>
        private async Task ShowEncodingProfilesAsync()
        {
            this._showEncodingProfiles = true;
            try
            {
                await AppDialogs.OpenEncodingProfilesAsync(this.DialogService, this._jsModule);
            }
            finally
            {
                this._showEncodingProfiles = false;
                await this.InvokeAsync(this.StateHasChanged);
            }
        }

        /// <summary>
        /// Chiude tutti i dialog aperti
        /// </summary>
        private void CloseAllDialogs()
        {
            this._showConfig = false;
            this._showEditMapEditor = false;
            this._editMapRecord = null;
            this._editMapRecordIndex = -1;
            this.CloseContextMenu();
        }

        /// <summary>
        /// Cambia tema Radzen e salva in AppSettings
        /// </summary>
        /// <param name="theme">Nome tema kebab-case</param>
        private Task ChangeThemeAsync(string theme)
        {
            this._currentTheme = theme;

            // Salva in AppSettings
            AppSettingsService.Instance.Settings.Ui.Theme = theme;
            AppSettingsService.Instance.Save();
            this.ThemeService.SetTheme(theme);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Cambia lingua UI e salva in AppSettings
        /// </summary>
        /// <param name="language">Codice lingua</param>
        private async Task ChangeLanguageAsync(string language)
        {
            string normalizedLanguage = AppText.NormalizeLanguage(language);
            if (string.IsNullOrEmpty(normalizedLanguage))
                return;

            this._currentLanguage = normalizedLanguage;

            // Salva in AppSettings
            AppSettingsService.Instance.Settings.Ui.Language = normalizedLanguage;
            AppSettingsService.Instance.Save();

            // Aggiorna il catalogo testi della sessione corrente
            AppText.Initialize(normalizedLanguage, normalizedLanguage);

            if (this._jsModule != null)
            {
                try
                {
                    await this._jsModule.InvokeVoidAsync("setLanguage", normalizedLanguage);
                }
                catch
                {
                    // Ignora errori JS durante dispose
                }
            }

            this.StateHasChanged();
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// True se la card Metadata mostra i file di un Project per configurarne il preset
        /// </summary>
        private bool MetadataInProject
        {
            get { return this.ProjectCardContext.For(Options.MODE_METADATA) != null; }
        }

        /// <summary>
        /// True se la card Remux è aperta da un Project su un suo episodio: i comandi del lotto restano spenti
        /// </summary>
        private bool RemuxOpenOnEpisode
        {
            get { return this.ProjectCardContext.For(Options.MODE_REMUX)?.Mode == ProjectCardMode.Episode; }
        }

        #endregion
    }
}
