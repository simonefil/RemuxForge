using RemuxForge.Core.Audio;
using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Media.Mkv;
using RemuxForge.Core.MediaCatalog;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using RemuxForge.Core.Toolbox.Common;
using RemuxForge.Core.Toolbox.SubtitleTranslation;
using RemuxForge.Core.Toolbox.TrackExtraction;
using RemuxForge.Core.Tools;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Giro del Project: estrazione dei sottotitoli delle righe «traduci», sincronizzazione di ogni Lang con il Source per tutti gli
    /// episodi, analisi delle traduzioni, fermata, poi traduzione e scrittura dei pezzi di ogni input nella cartella di lavoro, con il
    /// tradotto di una Lang allineato insieme ai suoi sottotitoli; ogni episodio con i pezzi pronti si assembla nella destinazione e
    /// si rifinisce sul posto. Tiene in memoria un record per episodio e Lang, con un indice stabile finché il Project resta aperto
    /// </summary>
    public sealed class ProjectRun
    {
        #region Costanti

        /// <summary>
        /// Cartella dei pezzi dentro la cartella del Project
        /// </summary>
        private const string WORK_FOLDER = "work";

        /// <summary>
        /// Audio e sottotitoli di una Lang allineati al Source
        /// </summary>
        private const string LANG_MEDIA_FILE = "lang.mka";

        /// <summary>
        /// Capitoli di una Lang allineati al Source
        /// </summary>
        private const string CHAPTERS_FILE = "chapters.xml";

        /// <summary>
        /// Coda dell'impronta dei pezzi di una Lang scritti con i capitoli della riga Capitoli
        /// </summary>
        private const string CHAPTERS_MARK = ":chapters";

        /// <summary>
        /// Cartella dentro quella della riga dove si estrae di nuovo un sottotitolo già estratto, per confrontarlo con il precedente
        /// </summary>
        private const string NEXT_EXTRACTION_FOLDER = "next";

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Project preparato
        /// </summary>
        private readonly Project _project;

        /// <summary>
        /// Cartella del Project
        /// </summary>
        private readonly string _projectFolder;

        /// <summary>
        /// Lock dello stato del Project condiviso con chi lo mostra
        /// </summary>
        private readonly object _lock;

        /// <summary>
        /// Righe di log per l'utente
        /// </summary>
        private readonly Action<string> _log;

        /// <summary>
        /// Avviso di Project cambiato: salvataggio e aggiornamento della vista
        /// </summary>
        private readonly Action _changed;

        /// <summary>
        /// Errore imprevisto di un episodio, con lo stack, per il log del server
        /// </summary>
        private readonly Action<Exception> _fault;

        /// <summary>
        /// Lavori di traduzione delle righe «traduci»
        /// </summary>
        private readonly IProjectTranslator _translator;

        /// <summary>
        /// Righe «traduci» il cui lavoro ha il glossario proposto da approvare
        /// </summary>
        private readonly HashSet<string> _pendingGlossaries;

        /// <summary>
        /// Pipeline e opzioni di ogni Lang, rifatte a ogni operazione dalle impostazioni correnti
        /// </summary>
        private readonly Dictionary<string, (Options Options, ProcessingPipeline Pipeline)> _langs;

        /// <summary>
        /// Chiave episodio e Lang di ogni indice di record, in ordine di nascita
        /// </summary>
        private readonly List<string> _recordKeys;

        /// <summary>
        /// Record di ogni episodio e Lang
        /// </summary>
        private readonly Dictionary<string, FileProcessingRecord> _records;

        /// <summary>
        /// Mux del file di ogni episodio
        /// </summary>
        private readonly ProjectAssembler _assembler;

        /// <summary>
        /// Scaricamento della copertina del catalogo per la rifinitura
        /// </summary>
        private readonly MediaCatalogImageDownloader _downloader;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="projectFolder">Cartella del Project</param>
        /// <param name="stateLock">Lock dello stato del Project</param>
        /// <param name="log">Righe di log per l'utente</param>
        /// <param name="changed">Avviso di Project cambiato, chiamato fuori dal lock</param>
        /// <param name="fault">Errore imprevisto di un episodio, per il log del server</param>
        /// <param name="translator">Lavori di traduzione delle righe «traduci»</param>
        /// <param name="downloader">Scaricamento della copertina del catalogo</param>
        public ProjectRun(Project project, string projectFolder, object stateLock, Action<string> log, Action changed, Action<Exception> fault,
            IProjectTranslator translator, MediaCatalogImageDownloader downloader)
        {
            this._project = project;
            this._projectFolder = projectFolder;
            this._lock = stateLock;
            this._log = log;
            this._changed = changed;
            this._fault = fault;
            this._translator = translator;
            this._pendingGlossaries = new HashSet<string>(StringComparer.Ordinal);
            this._langs = new Dictionary<string, (Options, ProcessingPipeline)>(StringComparer.Ordinal);
            this._recordKeys = new List<string>();
            this._records = new Dictionary<string, FileProcessingRecord>(StringComparer.Ordinal);
            this._assembler = new ProjectAssembler(project, stateLock);
            this._downloader = downloader;
            this.Inventory = null;
        }

        #endregion

        #region Eventi

        /// <summary>
        /// Fermata o fine del giro da mostrare all'utente: stato, titolo e dettaglio con gli episodi
        /// </summary>
        public event Action<ProjectRunNotice> Notice;

        #endregion

        #region Proprietà

        /// <summary>
        /// Inventario corrente delle tracce degli episodi inclusi
        /// </summary>
        public ProjectInventory Inventory { get; set; }

        /// <summary>
        /// True con il glossario di un lavoro di traduzione da approvare: «Prosegui» non riparte
        /// </summary>
        public bool GlossaryPending
        {
            get
            {
                lock (this._lock)
                {
                    return this._pendingGlossaries.Count > 0;
                }
            }
        }

        #endregion

        #region Metodi pubblici statici

        /// <summary>
        /// Motivo per cui la Definizione non permette di avviare il giro
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="inventory">Inventario delle tracce, null se non letto</param>
        /// <returns>Motivo, vuoto se il giro può partire</returns>
        public static string StartError(Project project, ProjectInventory inventory)
        {
            List<ProjectElement> included = project.Elements.Where(element => element.Included).ToList();
            if (string.IsNullOrWhiteSpace(project.SourcePath))
                return AppText.T("toolbox.project.sourceRequired");
            if (string.IsNullOrWhiteSpace(project.DestinationFolder))
                return AppText.T("toolbox.project.destinationRequired");
            if (included.Count == 0)
                return AppText.T("toolbox.project.noEpisodes");
            if (inventory == null || !inventory.Complete)
                return AppText.T("toolbox.project.tracksNotRead");
            if (project.IsTitleRequired())
            {
                if (project.Catalog == null || string.IsNullOrEmpty(project.Catalog.Title))
                    return AppText.T("toolbox.project.titleRequired");
                ProjectElement unmatched = included.Find(element => !project.Catalog.IsMatched(element.Id));
                if (unmatched != null)
                    return AppText.F("toolbox.project.catalogUnmatched", Path.GetFileName(unmatched.SourcePath));
            }
            foreach (ProjectResultRow row in project.Rows.Where(item => item.Kind == ProjectRowKind.Group))
            {
                ProjectTrackGroup group = inventory.GroupOf(row);
                if (project.IsConversionRequired(row, group) && (row.Conversion == null || string.IsNullOrEmpty(row.Conversion.Format)))
                    return AppText.F("toolbox.project.conversionRequired", group.Group.Language + " · " + group.Group.Codec + " · " + group.Group.Channels + "ch (" +
                        project.InputLabel(row.InputId) + ")");
            }

            return "";
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Primo avvio: gli episodi inclusi in attesa per ogni Lang preparata, per ogni riga «traduci» il cui gruppo è nei loro file,
        /// per l'Assemblaggio e per ogni rifinitura attiva, quelli senza file Lang fermi con il motivo; estrae e sincronizza tutti, poi
        /// si ferma o traduce, scrive i pezzi, assembla e rifinisce
        /// </summary>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void Start(CancellationToken cancellationToken)
        {
            lock (this._lock)
            {
                foreach (ProjectElement element in this._project.Elements.Where(item => item.Included && !IsExcluded(item)))
                {
                    element.ManualWork.Clear();
                    element.Pieces.Clear();
                    element.States.Clear();
                    foreach (ProjectResultRow row in this.TranslationRows().Where(item => this.TranslationTrackOf(element, item) != null))
                    {
                        element.SetState(ProjectStepKind.Extraction, row.InputId, ProjectStepStatus.Pending, "", row.Id);
                        element.SetState(ProjectStepKind.Translation, row.InputId, ProjectStepStatus.Pending, "", row.Id);
                    }
                    foreach (ProjectLang lang in this.LangsOf(element))
                    {
                        bool missing = element.MatchOf(lang.Id) is not { LangPath.Length: > 0 };
                        element.SetState(ProjectStepKind.Synchronization, lang.Id, missing ? ProjectStepStatus.WaitingForUser : ProjectStepStatus.Pending,
                            missing ? ProjectReason.Of("toolbox.project.missingLang") : ProjectReason.None);
                    }
                    if (this.InputTracksOf(element, Project.SOURCE_INPUT_ID).Count > 0)
                        element.SetState(ProjectStepKind.Pieces, Project.SOURCE_INPUT_ID, ProjectStepStatus.Pending, "");
                    foreach (ProjectLang tracksLang in this.TrackLangsOf(element))
                    {
                        bool missing = element.MatchOf(tracksLang.Id) is not { LangPath.Length: > 0 };
                        element.SetState(ProjectStepKind.Pieces, tracksLang.Id, missing ? ProjectStepStatus.WaitingForUser : ProjectStepStatus.Pending,
                            missing ? ProjectReason.Of("toolbox.project.missingTracks") : ProjectReason.None);
                    }
                    element.SetState(ProjectStepKind.Assembly, "", ProjectStepStatus.Pending, "");
                    foreach (ProjectStepKind step in this.FinishingSteps())
                        element.SetState(step, "", ProjectStepStatus.Pending, "");
                    foreach (ProjectStepState state in element.States)
                        state.Fingerprint = this.FingerprintOf(element, state.Step, state.InputId, state.RowId);
                }
                this._project.RunPhase = ProjectRunPhase.Synchronization;
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();
            this._log(AppText.Count("toolbox.project.runStarted", this._project.Elements.Count(element => element.Included && !IsExcluded(element))));
            this.Run(false, false, false, cancellationToken);
        }

        /// <summary>
        /// Prosegue dalla fermata: finisce le sincronizzazioni rimaste, oppure traduce e scrive i pezzi degli episodi sincronizzati;
        /// quelli in errore o in attesa restano fermi, e il lavoro di una traduzione nasce senza i sottotitoli che l'estrazione non ha dato
        /// </summary>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void Proceed(CancellationToken cancellationToken)
        {
            bool approved;
            lock (this._lock)
            {
                approved = this._project.RunPhase == ProjectRunPhase.Pieces;
                this.ResetInterruptedSteps();
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();
            this.Run(approved, true, false, cancellationToken);
        }

        /// <summary>
        /// Riapertura di un giro avviato: i passi interrotti tornano in attesa, le sincronizzazioni fatte e non ancora diventate pezzi si
        /// rifanno con il lavoro a mano salvato, un file risultato sparito o cambiato si riassembla. Un giro chiuso mentre lavorava
        /// riprende da dove era; uno fermo resta alla sua fermata. I lavori di traduzione non ripartono: se ne rilegge lo stato, e li
        /// riprende «Prosegui»
        /// </summary>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void Resume(CancellationToken cancellationToken)
        {
            ProjectRunState prior;
            List<(ProjectElement Element, ProjectLang Lang)> recompute = new List<(ProjectElement, ProjectLang)>();
            lock (this._lock)
            {
                prior = this._project.RunState;
                this.ResetInterruptedSteps();
                foreach (ProjectElement element in this._project.Elements.Where(item => item.Included))
                {
                    if (element.FindState(ProjectStepKind.Assembly, "")?.Status == ProjectStepStatus.Done &&
                        !IsIntact(element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Result)))
                        this.SupersedeResult(element);
                    foreach (ProjectLang lang in this.LangsOf(element))
                    {
                        ProjectStepStatus sync = element.StateOf(ProjectStepKind.Synchronization, lang.Id).Status;
                        bool piecesDone = element.StateOf(ProjectStepKind.Pieces, lang.Id).Status == ProjectStepStatus.Done &&
                            element.Pieces.Where(piece => piece.InputId == lang.Id).All(IsIntact);
                        if (sync == ProjectStepStatus.Done && !piecesDone)
                        {
                            element.SetState(ProjectStepKind.Synchronization, lang.Id, ProjectStepStatus.Pending, "");
                            element.SetState(ProjectStepKind.Pieces, lang.Id, ProjectStepStatus.Pending, "");
                        }
                        else if (sync is ProjectStepStatus.Analyzed or ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser &&
                            element.MatchOf(lang.Id) is { LangPath.Length: > 0 })
                            recompute.Add((element, lang));
                    }
                }
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();

            try
            {
                if (prior == ProjectRunState.Working)
                {
                    this.Run(this._project.RunPhase == ProjectRunPhase.Pieces, false, true, cancellationToken);
                    return;
                }
                // Un giro fermo ricalcola solo le sincronizzazioni che c'erano e rilegge lo stato dei lavori di traduzione: gli altri
                // episodi aspettano «Prosegui»
                this.PrepareLangs();
                foreach (IGrouping<ProjectLang, (ProjectElement Element, ProjectLang Lang)> byLang in recompute.GroupBy(item => item.Lang))
                    this.Synchronize(byLang.Key, byLang.Select(item => item.Element).ToList(), cancellationToken);
                foreach (ProjectResultRow row in this.TranslationRows())
                    this.SyncTranslation(row);
                this.Finish(prior == ProjectRunState.Stopped ? ProjectRunState.Stopped : this.IdleRunState(), false);
            }
            catch (OperationCanceledException)
            {
                this.Finish(ProjectRunState.Stopped, false);
                this._log(AppText.T("toolbox.project.runStopped"));
            }
        }

        /// <summary>
        /// Ripete un episodio: le Lang con la sincronizzazione valida riscrivono i pezzi, se non aspettano un loro tradotto, le altre si
        /// sincronizzano di nuovo e aspettano la fermata; i pezzi del Source in errore si riscrivono. Con i pezzi pronti il file si
        /// riassembla e si rifinisce
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void Retry(string elementId, CancellationToken cancellationToken)
        {
            ProjectElement element = this._project.Elements.Find(item => item.Id == elementId);
            if (element == null)
                return;
            lock (this._lock)
            {
                this.ResetInterruptedSteps();
                this.SupersedeResult(element);
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();
            this._log(AppText.F("toolbox.project.retry", this.ElementLabel(element)));
            try
            {
                this.PrepareLangs();
                foreach (ProjectLang lang in this.LangsOf(element))
                {
                    FileProcessingRecord record = this.RecordOf(element.Id, lang.Id);
                    ProjectStepStatus sync = element.StateOf(ProjectStepKind.Synchronization, lang.Id).Status;
                    bool done = sync == ProjectStepStatus.Done;
                    bool valid = record != null && (sync == ProjectStepStatus.Analyzed || done) &&
                        record.Status is FileStatus.Analyzed or FileStatus.Done or FileStatus.MuxError;
                    if (!valid)
                        this.Synchronize(lang, new List<ProjectElement> { element }, cancellationToken);
                    if ((valid || done) && !HeldForTranslation(element, lang.Id))
                        this.WriteLangPieces(lang, element, cancellationToken);
                }
                foreach (string inputId in this.ConvertedInputsOf(element).Where(inputId =>
                    element.StateOf(ProjectStepKind.Pieces, inputId).Status is ProjectStepStatus.Error or ProjectStepStatus.Pending or ProjectStepStatus.Superseded))
                    this.WriteInputPieces(element, inputId, cancellationToken);
                this.AssembleAndFinish(cancellationToken);
                this.Finish(this.IdleRunState(), false);
            }
            catch (OperationCanceledException)
            {
                this.Finish(ProjectRunState.Stopped, false);
                this._log(AppText.T("toolbox.project.runStopped"));
            }
        }

        /// <summary>
        /// Riscrive i pezzi di una Lang di un episodio dopo una correzione, se erano già stati scritti; prima dei pezzi la correzione
        /// aspetta «Prosegui»
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void RedoPieces(string elementId, string langId, CancellationToken cancellationToken)
        {
            ProjectElement element = this._project.Elements.Find(item => item.Id == elementId);
            ProjectLang lang = this._project.Langs.Find(item => item.Id == langId);
            if (element == null || lang == null)
                return;
            lock (this._lock)
            {
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();
            try
            {
                this.PrepareLangs();
                this.WriteLangPieces(lang, element, cancellationToken);
                this.AssembleAndFinish(cancellationToken);
                this.Finish(this.IdleRunState(), false);
            }
            catch (OperationCanceledException)
            {
                this.Finish(ProjectRunState.Stopped, false);
                this._log(AppText.T("toolbox.project.runStopped"));
            }
        }

        /// <summary>
        /// Rifà l'estrazione fallita del sottotitolo di una riga «traduci» di un episodio. Il sottotitolo estratto entra nel lavoro di
        /// traduzione se il lavoro non è ancora nato; con un lavoro già nato la riga aspetta un lavoro nuovo che lo contiene
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="rowId">Riga «traduci»</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void RetryExtraction(string elementId, string rowId, CancellationToken cancellationToken)
        {
            ProjectElement element = this._project.Elements.Find(item => item.Id == elementId);
            ProjectResultRow row = this.TranslationRows().Find(item => item.Id == rowId);
            if (element == null || row == null)
                return;
            lock (this._lock)
            {
                element.SetState(ProjectStepKind.Extraction, row.InputId, ProjectStepStatus.Pending, "", row.Id);
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();
            this._log(AppText.F("toolbox.project.retryExtraction", this.ElementLabel(element), row.Language));
            try
            {
                this.Extract(cancellationToken);
                lock (this._lock)
                {
                    ProjectStepState translation = element.StateOf(ProjectStepKind.Translation, row.InputId, row.Id);
                    if (element.StateOf(ProjectStepKind.Extraction, row.InputId, row.Id).Status is ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings &&
                        translation.Status == ProjectStepStatus.Error)
                        element.SetState(ProjectStepKind.Translation, row.InputId, ProjectStepStatus.Pending, "", row.Id);
                }
                this.SyncTranslation(row);
                this.Finish(this.IdleRunState(), false);
            }
            catch (OperationCanceledException)
            {
                this.Finish(ProjectRunState.Stopped, false);
                this._log(AppText.T("toolbox.project.runStopped"));
            }
        }

        /// <summary>
        /// Lascia un episodio senza il tradotto di una riga che non arriva: estrazione fallita, sottotitolo rifiutato o tolto dal lavoro.
        /// Dopo la fermata i pezzi della Lang che lo aspettavano si scrivono senza
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="rowId">Riga «traduci»</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void ProceedWithoutSubtitle(string elementId, string rowId, CancellationToken cancellationToken)
        {
            ProjectElement element = this._project.Elements.Find(item => item.Id == elementId);
            ProjectResultRow row = this.TranslationRows().Find(item => item.Id == rowId);
            if (element == null || row == null)
                return;
            bool pieces;
            lock (this._lock)
            {
                element.SetState(ProjectStepKind.Translation, row.InputId, ProjectStepStatus.Excluded, "", row.Id);
                pieces = this._project.RunPhase == ProjectRunPhase.Pieces;
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();
            this._log(AppText.F("toolbox.project.withoutSubtitle", this.ElementLabel(element), row.Language));
            try
            {
                ProjectLang lang = this._project.Langs.Find(item => item.Id == row.InputId);
                if (pieces && lang != null && this.LangsOf(element).Contains(lang) && !HeldForTranslation(element, lang.Id) &&
                    element.StateOf(ProjectStepKind.Synchronization, lang.Id).Status == ProjectStepStatus.Analyzed)
                {
                    this.PrepareLangs();
                    this.WriteLangPieces(lang, element, cancellationToken);
                }
                if (pieces)
                    this.AssembleAndFinish(cancellationToken);
                this.Finish(this.IdleRunState(), false);
            }
            catch (OperationCanceledException)
            {
                this.Finish(ProjectRunState.Stopped, false);
                this._log(AppText.T("toolbox.project.runStopped"));
            }
        }

        /// <summary>
        /// Riprova una rifinitura ferma di un episodio dopo l'intervento dell'utente: il passo e quelli che lo seguono tornano in attesa
        /// e si rifanno sul file risultato
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="step">Rifinitura ferma</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        public void RetryFinishing(string elementId, ProjectStepKind step, CancellationToken cancellationToken)
        {
            ProjectElement element = this._project.Elements.Find(item => item.Id == elementId);
            if (element == null)
                return;
            lock (this._lock)
            {
                List<ProjectStepKind> steps = this.FinishingSteps();
                foreach (ProjectStepKind later in steps.Skip(steps.IndexOf(step)))
                    element.SetState(later, "", ProjectStepStatus.Pending, "");
                this._project.RunState = ProjectRunState.Working;
            }
            this._changed();
            this._log(AppText.F("toolbox.project.retryStep", AppText.T("web.toolbox.project.stepName." + step), this.ElementLabel(element)));
            try
            {
                this.AssembleAndFinish(cancellationToken);
                this.Finish(this.IdleRunState(), false);
            }
            catch (OperationCanceledException)
            {
                this.Finish(ProjectRunState.Stopped, false);
                this._log(AppText.T("toolbox.project.runStopped"));
            }
        }

        /// <summary>
        /// Rilegge lo stato di un lavoro di traduzione del Project dopo un intervento nella pagina Traduzione: glossario, revisione,
        /// file ricominciato o tolto, ripresa. A giro fermo ricalcola il suo stato
        /// </summary>
        /// <param name="taskId">Lavoro</param>
        public void RefreshTranslation(string taskId)
        {
            ProjectResultRow row = this.TranslationRows().Find(item => item.Translation.TaskId == taskId);
            if (row == null)
                return;
            this.SyncTranslation(row);
            lock (this._lock)
            {
                if (this._project.RunState is ProjectRunState.WaitingForUser or ProjectRunState.Finished or ProjectRunState.FinishedWithStuck)
                    this._project.RunState = this.IdleRunState();
            }
            this._changed();
        }

        /// <summary>
        /// Corregge i ritardi manuali di un episodio in una Lang e li salva nel Project
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <param name="audioDelayMs">Ritardo manuale dell'audio</param>
        /// <param name="subDelayMs">Ritardo manuale dei sottotitoli</param>
        /// <returns>True se i pezzi già scritti vanno riscritti</returns>
        public bool UpdateDelay(string elementId, string langId, int audioDelayMs, int subDelayMs)
        {
            FileProcessingRecord record = this.RecordOf(elementId, langId);
            ProjectElement element = this._project.Elements.Find(item => item.Id == elementId);
            if (record == null || element == null || !this._langs.TryGetValue(langId, out (Options Options, ProcessingPipeline Pipeline) run))
                return false;
            record.ManualAudioDelayMs = audioDelayMs;
            record.ManualSubDelayMs = subDelayMs;
            run.Pipeline.RecalculateDelays(record);
            run.Pipeline.BuildMergeCommand(record);
            bool redo;
            lock (this._lock)
            {
                ProjectRemuxWork work = WorkOf(element, langId);
                work.LangPath = record.LangFilePath;
                work.ManualAudioDelayMs = audioDelayMs;
                work.ManualSubDelayMs = subDelayMs;
                // Un lavoro a mano che non contiene più nulla si toglie
                if (work.ManualMap == null && work.ManualAudioDelayMs == 0 && work.ManualSubDelayMs == 0)
                    element.ManualWork.Remove(work);
                redo = element.StateOf(ProjectStepKind.Pieces, langId).Status is ProjectStepStatus.Done or ProjectStepStatus.Error;
            }
            this._changed();
            return redo;
        }

        /// <summary>
        /// Mette al posto della mappa dell'analisi quella corretta nell'editor e la salva nel Project con le durate lette dall'editor
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <param name="map">Mappa corretta</param>
        /// <param name="sourceDurationMs">Durata del Source</param>
        /// <param name="languageDurationMs">Durata della Lang</param>
        /// <param name="sourceTailToleranceMs">Durata dell'ultimo fotogramma del Source</param>
        /// <param name="redo">True se i pezzi già scritti vanno riscritti</param>
        /// <returns>Errore, vuoto se la mappa è applicata</returns>
        public string UpdateEditMap(string elementId, string langId, EditMap map, double sourceDurationMs, double languageDurationMs, double sourceTailToleranceMs, out bool redo)
        {
            redo = false;
            FileProcessingRecord record = this.RecordOf(elementId, langId);
            ProjectElement element = this._project.Elements.Find(item => item.Id == elementId);
            if (record == null || element == null || !this._langs.ContainsKey(langId))
                return AppText.T("web.editMap.recordChanged");
            string error = this.ApplyMap(record, langId, map, sourceDurationMs, languageDurationMs, sourceTailToleranceMs);
            if (error.Length > 0)
                return error;
            lock (this._lock)
            {
                ProjectRemuxWork work = WorkOf(element, langId);
                work.LangPath = record.LangFilePath;
                work.ManualMap = EditMapTimelineHelper.Clone(map);
                work.SourceDurationMs = sourceDurationMs;
                work.LanguageDurationMs = languageDurationMs;
                work.SourceTailToleranceMs = sourceTailToleranceMs;
                redo = element.StateOf(ProjectStepKind.Pieces, langId).Status is ProjectStepStatus.Done or ProjectStepStatus.Error;
                element.SetState(ProjectStepKind.Synchronization, langId, ProjectStepStatus.Analyzed, "");
                if (this._project.RunState != ProjectRunState.NotStarted)
                    this._project.RunState = this.IdleRunState();
            }
            this._log(AppText.F("web.editMap.appliedLog", record.EpisodeId, record.DeepAnalysisMap.Operations.Count));
            this._changed();
            return "";
        }

        /// <summary>
        /// Esclude un episodio dal giro: i suoi passi restano fermi e non contano per la fine; il loro stato si conserva per quando torna
        /// </summary>
        /// <param name="elementId">Episodio</param>
        public void Exclude(string elementId)
        {
            ProjectElement element;
            lock (this._lock)
            {
                element = this._project.Elements.Find(item => item.Id == elementId);
                if (element == null || IsExcluded(element))
                    return;
                element.StatesBeforeExclusion = element.States.ConvertAll(state => new ProjectStepState
                {
                    Step = state.Step,
                    InputId = state.InputId,
                    RowId = state.RowId,
                    Status = state.Status,
                    Reason = state.Reason,
                    ReasonKey = state.ReasonKey,
                    ReasonArgs = state.ReasonArgs,
                    Fingerprint = state.Fingerprint,
                    UpdatedAt = state.UpdatedAt
                });
                foreach (ProjectStepState state in element.States)
                    state.Change(ProjectStepStatus.Excluded, ProjectReason.None);
                this._project.RunState = this.IdleRunState();
            }
            this._log(AppText.F("toolbox.project.excluded", this.ElementLabel(element)));
            this._changed();
        }

        /// <summary>
        /// Riporta nel giro un episodio escluso dal punto in cui era; il lavoro di traduzione nato durante l'esclusione non ha il suo
        /// sottotitolo, e l'episodio aspetta la scelta
        /// </summary>
        /// <param name="elementId">Episodio</param>
        public void Include(string elementId)
        {
            ProjectElement element;
            lock (this._lock)
            {
                element = this._project.Elements.Find(item => item.Id == elementId);
                if (element == null || !IsExcluded(element))
                    return;
                foreach (ProjectStepState state in element.States)
                {
                    ProjectStepState before = element.StatesBeforeExclusion.Find(item => item.Step == state.Step && item.InputId == state.InputId && item.RowId == state.RowId);
                    state.Change(before?.Status ?? ProjectStepStatus.Pending, before?.Cause ?? ProjectReason.None);
                }
                element.StatesBeforeExclusion.Clear();
                // Le modifiche fatte mentre era escluso valgono ora
                this.ApplyDefinition();
            }
            // Un lavoro di traduzione nato durante l'esclusione non ha il sottotitolo dell'episodio
            foreach (ProjectResultRow row in this.TranslationRows())
                this.SyncTranslation(row);
            lock (this._lock)
            {
                this._project.RunState = this.IdleRunState();
            }
            this._log(AppText.F("toolbox.project.included", this.ElementLabel(element)));
            this._changed();
        }

        /// <summary>
        /// Porta il giro avviato sulla Definizione corrente. Ogni episodio nel giro riceve i passi che ora gli spettano e perde quelli
        /// che non gli spettano più; un passo fatto con ingressi diversi da quelli correnti diventa da rifare, con i passi a valle e i
        /// suoi pezzi. Del profilo di codifica e del preset Metadata conta solo il nome. Un file Lang cambiato azzera il lavoro a mano
        /// della coppia. Un episodio escluso la riceve quando torna
        /// </summary>
        /// <returns>True se un episodio ha passi da rifare</returns>
        public bool ApplyDefinition()
        {
            List<ProjectElement> touched = new List<ProjectElement>();
            lock (this._lock)
            {
                if (this._project.RunState == ProjectRunState.NotStarted || this.Inventory == null || !this.Inventory.Complete)
                    return false;
                List<ProjectResultRow> translations = this.TranslationRows();
                List<ProjectStepKind> finishing = this.FinishingSteps();
                bool synchronization = false;
                foreach (ProjectElement element in this._project.Elements.Where(item => item.Included && !IsExcluded(item)))
                {
                    bool changed = false;
                    List<ProjectResultRow> rows = translations.Where(row => this.TranslationTrackOf(element, row) != null).ToList();
                    List<ProjectLang> langs = this.LangsOf(element);
                    List<string> sourceRows = this.InputTracksOf(element, Project.SOURCE_INPUT_ID).Select(item => item.Row.Id).Distinct().ToList();
                    List<ProjectLang> trackLangs = this.TrackLangsOf(element);

                    // Il lavoro a mano e la sincronizzazione in memoria valgono per il file Lang su cui sono stati fatti: con un altro file
                    // il lavoro a mano si azzera, come al primo avvio, e la sincronizzazione si rifà
                    element.ManualWork.RemoveAll(work => work.LangPath != (element.MatchOf(work.LangId)?.LangPath ?? ""));
                    lock (this._recordKeys)
                    {
                        foreach (ProjectLang lang in this._project.Langs.Where(item => this._records.GetValueOrDefault(RecordKey(element.Id, item.Id)) is { } record &&
                            record.LangFilePath != (element.MatchOf(item.Id)?.LangPath ?? "")))
                            this._records.Remove(RecordKey(element.Id, lang.Id));
                    }

                    // Passi che non spettano più all'episodio, con i loro pezzi
                    changed |= element.States.RemoveAll(state => !(state.Step switch
                    {
                        ProjectStepKind.Extraction or ProjectStepKind.Translation => rows.Exists(row => row.Id == state.RowId && row.InputId == state.InputId),
                        ProjectStepKind.Synchronization => langs.Exists(lang => lang.Id == state.InputId),
                        ProjectStepKind.Pieces => state.InputId == Project.SOURCE_INPUT_ID ? sourceRows.Count > 0 :
                            langs.Exists(lang => lang.Id == state.InputId) || trackLangs.Exists(tracksLang => tracksLang.Id == state.InputId),
                        ProjectStepKind.Assembly => true,
                        _ => finishing.Contains(state.Step)
                    })) > 0;
                    changed |= element.Pieces.RemoveAll(piece => piece.Kind switch
                    {
                        ProjectPieceKind.Extracted or ProjectPieceKind.Translated => element.FindState(ProjectStepKind.Translation, piece.InputId, piece.RowId) == null,
                        ProjectPieceKind.LangMedia or ProjectPieceKind.Chapters => element.FindState(ProjectStepKind.Synchronization, piece.InputId) == null,
                        ProjectPieceKind.SourceAudio => piece.InputId == Project.SOURCE_INPUT_ID ? sourceRows.Count == 0 : !trackLangs.Exists(tracksLang => tracksLang.Id == piece.InputId),
                        _ => false
                    }) > 0;

                    // Passi che ora spettano all'episodio, in attesa come al primo avvio
                    List<(ProjectStepKind Step, string InputId, string RowId)> added = rows.SelectMany(row => new[]
                    {
                        (ProjectStepKind.Extraction, row.InputId, row.Id), (ProjectStepKind.Translation, row.InputId, row.Id)
                    }).Concat(langs.Select(lang => (ProjectStepKind.Synchronization, lang.Id, "")))
                        .Concat(sourceRows.Count > 0 ? new[] { (ProjectStepKind.Pieces, Project.SOURCE_INPUT_ID, "") } : Array.Empty<(ProjectStepKind, string, string)>())
                        .Concat(trackLangs.Select(tracksLang => (ProjectStepKind.Pieces, tracksLang.Id, "")))
                        .Append((ProjectStepKind.Assembly, "", "")).Concat(finishing.Select(step => (step, "", "")))
                        .Where(item => element.FindState(item.Item1, item.Item2, item.Item3) == null).ToList();
                    foreach ((ProjectStepKind step, string inputId, string rowId) in added)
                    {
                        element.StateOf(step, inputId, rowId).Fingerprint = this.FingerprintOf(element, step, inputId, rowId);
                        synchronization |= step == ProjectStepKind.Synchronization;
                        changed = true;
                    }

                    // Passi fatti con ingressi diversi da quelli correnti: da rifare, con i passi a valle. Un lavoro di traduzione già
                    // nato è fatto anche per i sottotitoli che sta ancora traducendo
                    foreach (ProjectStepState state in element.States.ToList())
                    {
                        string current = this.FingerprintOf(element, state.Step, state.InputId, state.RowId);
                        bool tracksLang = state.Step == ProjectStepKind.Pieces && this._project.IsTracksLang(state.InputId);
                        bool missing = (state.Step == ProjectStepKind.Synchronization || tracksLang) && element.MatchOf(state.InputId) is not { LangPath.Length: > 0 };
                        bool started = state.Status != ProjectStepStatus.Pending || (state.Step == ProjectStepKind.Translation &&
                            this._project.Rows.Find(row => row.Id == state.RowId)?.Translation?.TaskId.Length > 0);
                        bool same = state.Fingerprint == current || (state.Step == ProjectStepKind.Pieces && state.Fingerprint == current + CHAPTERS_MARK);
                        if (missing && (state.Status != ProjectStepStatus.WaitingForUser || !same))
                        {
                            // Il file Lang tolto ferma l'episodio finché non se ne abbina un altro, o finché non lo si esclude
                            // dalla Lang di tracce sfuse
                            this.SupersedeFrom(element, state);
                            element.SetState(state.Step, state.InputId, ProjectStepStatus.WaitingForUser, ProjectReason.Of(tracksLang ? "toolbox.project.missingTracks" : "toolbox.project.missingLang"));
                            state.Fingerprint = current;
                            changed = true;
                        }
                        else if (!missing && started && !same && state.Fingerprint.Length > 0)
                        {
                            // Dei pezzi del Source e di una Lang di tracce sfuse si rifanno solo quelli delle righe cambiate
                            if (state.Step == ProjectStepKind.Pieces && (state.InputId == Project.SOURCE_INPUT_ID || tracksLang))
                            {
                                List<string> unchanged = state.Fingerprint.Split(';').Intersect(current.Split(';')).ToList();
                                foreach (ProjectPiece piece in element.Pieces.Where(piece => piece.Kind == ProjectPieceKind.SourceAudio && piece.InputId == state.InputId &&
                                    !unchanged.Exists(part => part.StartsWith(piece.RowId + "=", StringComparison.Ordinal))))
                                    piece.State = ProjectPieceState.Superseded;
                            }
                            changed |= this.SupersedeFrom(element, state);
                            synchronization |= state.Step == ProjectStepKind.Synchronization;
                        }
                    }
                    if (changed)
                        touched.Add(element);
                }
                if (touched.Count == 0)
                    return false;
                // Una sincronizzazione da rifare riporta il giro alla fermata dopo la sincronizzazione
                if (synchronization)
                    this._project.RunPhase = ProjectRunPhase.Synchronization;
                // Il glossario del lavoro superato o di una riga tolta non trattiene più il giro
                this._pendingGlossaries.RemoveWhere(rowId => translations.Find(row => row.Id == rowId) is not { } row || this.AwaitsNewTask(row));
                if (this._project.RunState is ProjectRunState.WaitingForUser or ProjectRunState.Finished or ProjectRunState.FinishedWithStuck)
                    this._project.RunState = this.IdleRunState();
            }
            foreach (ProjectElement element in touched)
                this._log(AppText.F("toolbox.project.redoAfterChange", this.ElementLabel(element)));
            return true;
        }

        /// <summary>
        /// Lang di video preparate di un episodio: quelle con tracce tenute o un sottotitolo da tradurre nei suoi file, quella della riga Capitoli, e
        /// quelle di cui manca il file
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Lang nell'ordine del Project</returns>
        public List<ProjectLang> LangsOf(ProjectElement element)
        {
            List<ProjectLang> result = new List<ProjectLang>();
            foreach (ProjectLang lang in this._project.Langs.Where(item => !item.Tracks && this.HasResultRows(item.Id)))
            {
                ProjectLangMatch match = element.MatchOf(lang.Id);
                if (match == null || match.LangPath.Length == 0 || this.SelectionOf(element, lang, match.LangPath).IsProcessable)
                    result.Add(lang);
            }
            return result;
        }

        /// <summary>
        /// Indice stabile del record di un episodio in una Lang, finché il Project resta aperto
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <returns>Indice, -1 senza record</returns>
        public int IndexOf(string elementId, string langId)
        {
            lock (this._recordKeys)
            {
                return this._records.ContainsKey(RecordKey(elementId, langId)) ? this._recordKeys.IndexOf(RecordKey(elementId, langId)) : -1;
            }
        }

        /// <summary>
        /// Record di un indice
        /// </summary>
        /// <param name="index">Indice</param>
        /// <returns>Record, null senza</returns>
        public FileProcessingRecord RecordAt(int index)
        {
            lock (this._recordKeys)
            {
                return index >= 0 && index < this._recordKeys.Count ? this._records.GetValueOrDefault(this._recordKeys[index]) : null;
            }
        }

        /// <summary>
        /// Record di un episodio in una Lang
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <returns>Record, null se la Lang non è stata sincronizzata da quando il Project è aperto</returns>
        public FileProcessingRecord RecordOf(string elementId, string langId)
        {
            lock (this._recordKeys)
            {
                return this._records.GetValueOrDefault(RecordKey(elementId, langId));
            }
        }

        /// <summary>
        /// Episodio e Lang di un indice di record
        /// </summary>
        /// <param name="index">Indice</param>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <returns>True se l'indice esiste</returns>
        public bool KeyAt(int index, out string elementId, out string langId)
        {
            elementId = "";
            langId = "";
            lock (this._recordKeys)
            {
                if (index < 0 || index >= this._recordKeys.Count)
                    return false;
                string[] parts = this._recordKeys[index].Split('/');
                elementId = parts[0];
                langId = parts[1];
                return true;
            }
        }

        /// <summary>
        /// Opzioni con cui la Lang è stata sincronizzata l'ultima volta
        /// </summary>
        /// <param name="langId">Lang</param>
        /// <returns>Opzioni, null prima della prima sincronizzazione</returns>
        public Options OptionsOf(string langId)
        {
            return this._langs.TryGetValue(langId, out (Options Options, ProcessingPipeline Pipeline) run) ? run.Options : null;
        }

        /// <summary>
        /// Cartella dei pezzi di un input di un episodio
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="inputId">Source, Lang</param>
        /// <returns>Percorso completo</returns>
        private string WorkFolder(string elementId, string inputId)
        {
            return Path.Combine(WorkRoot(this._projectFolder), elementId, inputId);
        }

        /// <summary>
        /// Cartella del sottotitolo estratto e del tradotto di una riga «traduci» di un episodio
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="rowId">Riga «traduci»</param>
        /// <returns>Percorso completo</returns>
        private string RowFolder(string elementId, string rowId)
        {
            return Path.Combine(WorkRoot(this._projectFolder), elementId, rowId);
        }

        /// <summary>
        /// Cartella con i pezzi di tutti gli episodi di un Project, che sparisce con il Project
        /// </summary>
        /// <param name="projectFolder">Cartella del Project</param>
        /// <returns>Percorso completo</returns>
        public static string WorkRoot(string projectFolder)
        {
            return Path.Combine(projectFolder, WORK_FOLDER);
        }

        /// <summary>
        /// Stato del giro a riposo dagli stati degli episodi: attende l'utente finché resta da estrarre, sincronizzare, tradurre,
        /// scrivere, assemblare o rifinire e alla fermata dopo la sincronizzazione, poi finito, con episodi fermi se ne restano. Una
        /// traduzione che attende glossario, revisione o ripresa è lavoro da fare; Assemblaggio e rifiniture di un episodio fermo no.
        /// Da chiamare sotto il lock
        /// </summary>
        /// <returns>Stato del giro</returns>
        private ProjectRunState IdleRunState()
        {
            if (this._project.RunState == ProjectRunState.NotStarted)
                return ProjectRunState.NotStarted;
            bool work = false;
            bool stuck = false;
            foreach (ProjectElement element in this._project.Elements.Where(item => item.Included && !IsExcluded(item)))
            {
                foreach (ProjectStepState state in element.States.Where(item => item.Step is ProjectStepKind.Synchronization or ProjectStepKind.Pieces))
                {
                    work |= state.Status is ProjectStepStatus.Pending or ProjectStepStatus.Running or ProjectStepStatus.Analyzed or ProjectStepStatus.Superseded;
                    stuck |= state.Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser;
                }
                foreach (ProjectStepState state in element.States.Where(item => item.Step is ProjectStepKind.Extraction or ProjectStepKind.Translation))
                    work |= state.Status is ProjectStepStatus.Pending or ProjectStepStatus.Running or ProjectStepStatus.Superseded ||
                        (state.Step == ProjectStepKind.Translation && state.Status == ProjectStepStatus.WaitingForUser);
                bool elementStuck = StuckState(element) != null;
                work |= !elementStuck && element.States.Exists(state => IsResultStep(state.Step) &&
                    state.Status is ProjectStepStatus.Pending or ProjectStepStatus.Running or ProjectStepStatus.Superseded);
                stuck |= elementStuck;
            }

            // Prima dei pezzi la fermata dopo la sincronizzazione attende sempre «Prosegui», anche con tutti gli episodi fermi
            return work || (stuck && this._project.RunPhase == ProjectRunPhase.Synchronization) ? ProjectRunState.WaitingForUser
                : stuck ? ProjectRunState.FinishedWithStuck : ProjectRunState.Finished;
        }

        /// <summary>
        /// Passo fermo di un episodio: una sincronizzazione o dei pezzi in errore o in attesa dell'utente, poi un tradotto che non arriva,
        /// con il motivo dell'estrazione fallita o della traduzione, finché l'episodio non è lasciato senza, poi l'Assemblaggio o una
        /// rifinitura in errore o in attesa dell'utente
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Primo passo fermo, null se nessuno</returns>
        public static ProjectStepState StuckState(ProjectElement element)
        {
            return StuckStates(element).FirstOrDefault();
        }

        /// <summary>
        /// Passi fermi di un episodio allo stesso punto di StuckState: tutte le sincronizzazioni e i pezzi fermi, tutti i tradotti che
        /// non arrivano, oppure l'Assemblaggio o le rifiniture ferme
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Passi fermi, vuoto se nessuno</returns>
        public static List<ProjectStepState> StuckStates(ProjectElement element)
        {
            List<ProjectStepState> stuck = element.States.FindAll(state => state.Step is ProjectStepKind.Synchronization or ProjectStepKind.Pieces &&
                state.Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser);
            if (stuck.Count == 0)
                stuck = element.States.FindAll(state => state.Step == ProjectStepKind.Extraction && state.Status == ProjectStepStatus.Error &&
                    element.FindState(ProjectStepKind.Translation, state.InputId, state.RowId)?.Status != ProjectStepStatus.Excluded);
            if (stuck.Count == 0)
                stuck = element.States.FindAll(state => state.Step == ProjectStepKind.Translation && state.Status == ProjectStepStatus.Error);
            if (stuck.Count == 0)
                stuck = element.States.FindAll(state => IsResultStep(state.Step) && state.Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser);
            return stuck;
        }

        /// <summary>
        /// True per i passi del file risultato: Assemblaggio e rifiniture
        /// </summary>
        /// <param name="step">Passo</param>
        /// <returns>True per Assemblaggio, Catalogo, Preset e Rinomina</returns>
        public static bool IsResultStep(ProjectStepKind step)
        {
            return step is ProjectStepKind.Assembly or ProjectStepKind.Catalog or ProjectStepKind.Preset or ProjectStepKind.Rename;
        }

        /// <summary>
        /// True se l'episodio è escluso dal giro
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>True con tutti i passi esclusi</returns>
        public static bool IsExcluded(ProjectElement element)
        {
            return element.States.Count > 0 && element.States.TrueForAll(state => state.Status == ProjectStepStatus.Excluded);
        }

        /// <summary>
        /// Etichetta di un episodio per log e avvisi
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Codice dell'episodio, o nome del file Source</returns>
        public string ElementLabel(ProjectElement element)
        {
            string label = this._project.EpisodeLabel(element);
            return label.Length > 0 ? label : Path.GetFileName(element.SourcePath);
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Corpo di avvio, prosecuzione e ripresa: estrae i sottotitoli da tradurre, sincronizza gli episodi in attesa, crea e analizza i
        /// lavori di traduzione, poi si ferma, oppure traduce, scrive i pezzi, assembla e rifinisce gli episodi pronti. Il pezzo di una
        /// Lang aspetta i tradotti che allinea
        /// </summary>
        /// <param name="approved">True se la fermata è già stata passata</param>
        /// <param name="proceeding">True per «Prosegui»: un lavoro di traduzione nasce anche senza i sottotitoli che l'estrazione non ha dato</param>
        /// <param name="resuming">True per la ripresa alla riapertura: i lavori di traduzione non partono, se ne rilegge lo stato</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        private void Run(bool approved, bool proceeding, bool resuming, CancellationToken cancellationToken)
        {
            try
            {
                if (!this.PrepareLangs())
                {
                    this.Finish(ProjectRunState.Stopped, false);
                    return;
                }

                this.Extract(cancellationToken);
                bool synchronized = false;
                foreach (ProjectLang lang in this.PreparedLangs())
                {
                    List<ProjectElement> pending = this.ElementsIn(lang, ProjectStepStatus.Pending, ProjectStepStatus.Superseded);
                    if (pending.Count == 0)
                        continue;
                    if (!approved)
                        this.SavePhase(ProjectRunPhase.Synchronization);
                    this.Synchronize(lang, pending, cancellationToken);
                    int failed;
                    lock (this._lock)
                    {
                        failed = pending.Count(element => element.StateOf(ProjectStepKind.Synchronization, lang.Id).Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser);
                    }
                    this._log(AppText.F("toolbox.project.synchronizationDone", this._project.LangLabel(lang), pending.Count - failed, failed));
                    synchronized = true;
                }

                // Fermata dopo la sincronizzazione: con AUTO remux si prosegue solo se nessuna sincronizzazione, in nessuna Lang, è ferma
                bool passed;
                lock (this._lock)
                {
                    bool failed = this._project.Elements.Exists(element => element.Included && !IsExcluded(element) && element.States.Exists(state =>
                        state.Step == ProjectStepKind.Synchronization && state.Status is ProjectStepStatus.Error or ProjectStepStatus.WaitingForUser));
                    passed = synchronized ? approved || (this._project.AutoRemux && !failed) : true;
                }

                // L'analisi delle traduzioni segue la sincronizzazione e la fermata è una sola: un glossario da approvare ferma il giro
                bool glossary = false;
                foreach (ProjectResultRow row in this.TranslationRows())
                    glossary |= resuming ? this.SyncTranslation(row) : this.PrepareTranslation(row, proceeding, cancellationToken);
                if (!passed || glossary)
                {
                    this.Finish(this.IdleRunState(), true);
                    return;
                }

                // Prima le traduzioni, poi i pezzi: un tradotto di una Lang si allinea con gli altri suoi sottotitoli
                this.SavePhase(ProjectRunPhase.Pieces);
                List<(ProjectElement Element, string InputId)> rewrite = new List<(ProjectElement, string)>();
                foreach (ProjectResultRow row in this.TranslationRows())
                {
                    if (resuming)
                        this.SyncTranslation(row);
                    else
                        rewrite.AddRange(this.TranslateAndExport(row, cancellationToken));
                }
                // Un tradotto del Source o di tracce sfuse corretto entra nel file risultato con un nuovo Assemblaggio
                lock (this._lock)
                {
                    foreach ((ProjectElement element, string _) in rewrite.Where(item => item.InputId == Project.SOURCE_INPUT_ID || this._project.IsTracksLang(item.InputId)))
                        this.SupersedeResult(element);
                }
                foreach (ProjectLang lang in this.PreparedLangs())
                {
                    List<ProjectElement> ready;
                    lock (this._lock)
                    {
                        // Pezzi da scrivere: sincronizzazioni nuove, tradotti cambiati, pezzi da rifare su una sincronizzazione valida
                        ready = this.ElementsIn(lang, ProjectStepStatus.Analyzed).Union(rewrite.Where(item => item.InputId == lang.Id &&
                            item.Element.FindState(ProjectStepKind.Pieces, lang.Id)?.Status == ProjectStepStatus.Done).Select(item => item.Element))
                            .Union(this.ElementsIn(lang, ProjectStepStatus.Done).Where(element => element.FindState(ProjectStepKind.Pieces, lang.Id)?.Status == ProjectStepStatus.Superseded))
                            .Where(element => !HeldForTranslation(element, lang.Id)).ToList();
                    }
                    foreach (ProjectElement element in ready)
                        this.WriteLangPieces(lang, element, cancellationToken);
                    if (ready.Count > 0)
                    {
                        int failed;
                        lock (this._lock)
                        {
                            failed = ready.Count(element => element.StateOf(ProjectStepKind.Pieces, lang.Id).Status != ProjectStepStatus.Done);
                        }
                        this._log(AppText.F("toolbox.project.piecesDone", this._project.LangLabel(lang), ready.Count - failed, failed));
                    }
                }
                foreach ((ProjectElement element, string inputId) in this._project.Elements.Where(item => item.Included && !IsExcluded(item))
                    .SelectMany(item => this.ConvertedInputsOf(item).Select(inputId => (item, inputId)))
                    .Where(item => item.item.StateOf(ProjectStepKind.Pieces, item.inputId).Status is ProjectStepStatus.Pending or ProjectStepStatus.Superseded).ToList())
                    this.WriteInputPieces(element, inputId, cancellationToken);
                this.AssembleAndFinish(cancellationToken);

                this.Finish(this.IdleRunState(), true);
            }
            catch (OperationCanceledException)
            {
                this.Finish(ProjectRunState.Stopped, false);
                this._log(AppText.T("toolbox.project.runStopped"));
            }
        }

        /// <summary>
        /// Estrae nella cartella della riga il sottotitolo d'origine di ogni riga «traduci» per gli episodi in attesa, uno alla volta, dal
        /// file del suo input. Un sottotitolo già estratto si confronta con il nuovo: con lo stesso contenuto restano il file e il tradotto
        /// di prima, con un contenuto diverso la traduzione dell'episodio è da rifare. Un episodio in errore non ferma gli altri; uno
        /// interrotto dallo stop torna in attesa
        /// </summary>
        /// <param name="cancellationToken">Stop dell'utente</param>
        private void Extract(CancellationToken cancellationToken)
        {
            TrackExtractionService service = null;
            foreach (ProjectResultRow row in this.TranslationRows())
            {
                List<(ProjectElement Element, TrackInfo Track)> pending;
                lock (this._lock)
                {
                    pending = this._project.Elements.Where(element => element.Included && !IsExcluded(element) &&
                        element.FindState(ProjectStepKind.Extraction, row.InputId, row.Id)?.Status is ProjectStepStatus.Pending or ProjectStepStatus.Superseded)
                        .Select(element => (element, this.TranslationTrackOf(element, row))).Where(item => item.Item2 != null).ToList();
                }
                foreach ((ProjectElement element, TrackInfo track) in pending)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string path;
                    string folder = this.RowFolder(element.Id, row.Id);
                    ProjectPiece previous;
                    lock (this._lock)
                    {
                        path = row.InputId == Project.SOURCE_INPUT_ID ? element.SourcePath : element.MatchOf(row.InputId).LangPath;
                        previous = element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Extracted && piece.RowId == row.Id && File.Exists(piece.Path));
                        if (previous == null)
                            element.Pieces.RemoveAll(piece => piece.RowId == row.Id && piece.Kind is ProjectPieceKind.Extracted or ProjectPieceKind.Translated);
                        this.SetRunning(element, ProjectStepKind.Extraction, row.InputId, row.Id);
                    }
                    this._changed();
                    // Il sottotitolo già estratto resta al suo posto finché non si confronta con il nuovo, estratto a parte
                    string target = previous != null ? Path.Combine(folder, NEXT_EXTRACTION_FOLDER) : folder;
                    service ??= new TrackExtractionService(AppSettingsService.Instance.Settings.Tools.MkvMergePath, AppSettingsService.Instance.Settings.Tools.MkvExtractPath,
                        AppSettingsService.Instance.Settings.Tools.FfprobePath, AppSettingsService.Instance.Settings.Tools.FfmpegPath);

                    string extracted = "";
                    ProjectReason reason = ProjectReason.None;
                    bool warnings = false;
                    try
                    {
                        ResetFolder(target);
                        // Il sottotitolo sfuso è già il file da tradurre: si copia così com'è, nella sua codifica
                        if (this._project.IsTracksLang(row.InputId))
                        {
                            extracted = Path.Combine(target, Path.GetFileName(path));
                            File.Copy(path, extracted);
                        }
                        else
                        {
                            // Il file si rilegge: la traccia è quella dell'inventario, se il file la ha ancora
                            TrackExtractionSource source = service.ReadTracks(path, cancellationToken);
                            ExtractableTrack chosen = source.Tracks.FirstOrDefault(item => item.Number == track.Id && item.Kind == TrackExtractionKind.Subtitles);
                            if (chosen == null)
                                reason = ProjectReason.Of("toolbox.project.extractionNoTrack", track.Id, Path.GetFileName(path));
                            else if (!chosen.IsExtractable)
                                reason = chosen.UnavailableReason;
                            else
                            {
                                TrackExtractionResult result = service.Extract(source, new List<ExtractableTrack> { chosen }, target, new OutputPathAllocator(new[] { source.Path }), null,
                                    new List<string>())[0];
                                cancellationToken.ThrowIfCancellationRequested();
                                if (result.IsDone)
                                    extracted = result.OutputPath;
                                else
                                    reason = result.Message;
                                warnings = result.Status == ToolboxItemStatus.DoneWithWarnings;
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        lock (this._lock)
                        {
                            element.SetState(ProjectStepKind.Extraction, row.InputId, ProjectStepStatus.Pending, "", row.Id);
                        }
                        if (previous != null && Directory.Exists(target))
                            Directory.Delete(target, true);
                        this._changed();
                        throw;
                    }
                    catch (Exception ex)
                    {
                        extracted = "";
                        reason = this.FailureReason(ex);
                    }

                    string sha256 = extracted.Length > 0 ? TranslationFilePreparer.ComputeSha256(File.ReadAllBytes(extracted)) : "";
                    bool same = previous != null && sha256.Length > 0 && sha256 == previous.Sha256;
                    if (previous != null)
                    {
                        // Con lo stesso contenuto resta il file di prima; altrimenti il nuovo prende il posto del vecchio e del suo tradotto
                        if (!same)
                        {
                            foreach (string stale in Directory.GetFiles(folder))
                                File.Delete(stale);
                            if (extracted.Length > 0)
                            {
                                string moved = Path.Combine(folder, Path.GetFileName(extracted));
                                File.Move(extracted, moved);
                                extracted = moved;
                            }
                        }
                        if (Directory.Exists(target))
                            Directory.Delete(target, true);
                    }

                    ProjectStepStatus status = extracted.Length == 0 ? ProjectStepStatus.Error : warnings ? ProjectStepStatus.DoneWithWarnings : ProjectStepStatus.Done;
                    lock (this._lock)
                    {
                        if (same)
                            previous.State = ProjectPieceState.Valid;
                        else
                        {
                            element.Pieces.RemoveAll(piece => piece.RowId == row.Id && piece.Kind is ProjectPieceKind.Extracted or ProjectPieceKind.Translated);
                            ProjectPiece piece = extracted.Length > 0 ? AddPiece(element, ProjectPieceKind.Extracted, row.InputId, row.Id, extracted) : null;
                            if (piece != null)
                                piece.Sha256 = sha256;
                            ProjectStepState translation = element.FindState(ProjectStepKind.Translation, row.InputId, row.Id);
                            // Il sottotitolo che sostituisce quello tradotto, in traduzione o rifiutato fa rifare la traduzione dell'episodio. Uno
                            // estratto per la prima volta prima della nascita del lavoro è il contenuto da cui la traduzione partirà; dopo, la
                            // traduzione tiene l'impronta con cui il lavoro è nato, e il confronto con il lavoro decide
                            if (previous != null && translation != null)
                                this.SupersedeFrom(element, translation);
                            else if (translation != null && row.Translation.TaskId.Length == 0)
                                translation.Fingerprint = this.FingerprintOf(element, ProjectStepKind.Translation, row.InputId, row.Id);
                        }
                        element.SetState(ProjectStepKind.Extraction, row.InputId, status, reason, row.Id);
                    }
                    this._changed();
                    this._log(AppText.F("toolbox.project.extractionLog", this.ElementLabel(element), row.Language,
                        AppText.T("web.toolbox.project.status." + status) + (reason.IsEmpty ? "" : " · " + reason)));
                }
            }
        }

        /// <summary>
        /// Crea il lavoro di una riga «traduci» con i sottotitoli estratti, quando nessuna estrazione è in attesa e nessuna è fallita,
        /// oppure con «Prosegui»: una volta sola, e di nuovo quando la traduzione è da rifare per un cambio del pannello Traduzione, del
        /// contesto per l'AI o di un sottotitolo estratto, o per un sottotitolo che il lavoro non contiene; il lavoro sostituito si elimina.
        /// Poi ne fa l'analisi, e con AUTO traduzione il glossario proposto si approva da sé. Gli episodi senza un sottotitolo da tradurre, o
        /// con un sottotitolo che il lavoro rifiuterebbe, restano fuori dal lavoro e attendono la scelta
        /// </summary>
        /// <param name="row">Riga «traduci»</param>
        /// <param name="proceeding">True per «Prosegui»</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        /// <returns>True con il glossario da approvare</returns>
        private bool PrepareTranslation(ProjectResultRow row, bool proceeding, CancellationToken cancellationToken)
        {
            string taskId;
            bool auto;
            TranslationTaskSettings settings = null;
            List<string> files = new List<string>();
            HashSet<string> used = null;
            // Il confronto con il lavoro già nato dice se un sottotitolo ne è rimasto fuori
            this.SyncTranslation(row);
            lock (this._lock)
            {
                auto = this._project.AutoTranslation;
                List<ProjectElement> elements = this.TranslationElements(row);
                // Il lavoro nato con altri ingressi lascia il posto a uno nuovo e si elimina
                if (row.Translation.TaskId.Length > 0 && this.AwaitsNewTask(row))
                {
                    row.Translation.TaskId = "";
                    this._pendingGlossaries.Remove(row.Id);
                    used = this._project.TranslationTaskIds();
                }
                taskId = row.Translation.TaskId;
                bool extracting = elements.Exists(element => element.StateOf(ProjectStepKind.Extraction, row.InputId, row.Id).Status is ProjectStepStatus.Pending or ProjectStepStatus.Running);
                bool failed = elements.Exists(element => element.StateOf(ProjectStepKind.Extraction, row.InputId, row.Id).Status == ProjectStepStatus.Error &&
                    element.StateOf(ProjectStepKind.Translation, row.InputId, row.Id).Status != ProjectStepStatus.Excluded);
                if (taskId.Length == 0 && !extracting && (!failed || proceeding))
                {
                    ProjectResultRow origin = this._project.Rows.Find(item => item.Id == row.TranslatedRowId);
                    settings = new TranslationTaskSettings
                    {
                        Name = row.Translation.Name,
                        SourceLanguage = origin.Language.Length > 0 ? origin.Language : this.Inventory.GroupOf(origin).Group.Language,
                        TargetLanguage = row.Language,
                        Context = this._project.AiContext,
                        ReviewMode = row.Translation.ReviewMode,
                        Models = row.Translation.Models,
                        ReasoningEfforts = row.Translation.ReasoningEfforts,
                        MaxParallelFiles = row.Translation.MaxParallelFiles,
                        GlossaryFileName = row.Translation.Glossary?.FileName ?? "",
                        GlossaryContent = row.Translation.GlossaryContent
                    };
                    string encoding = this.TranslationEncodingOf(row);
                    foreach (ProjectElement element in elements.Where(item => item.StateOf(ProjectStepKind.Translation, row.InputId, row.Id).Status != ProjectStepStatus.Excluded))
                    {
                        ProjectPiece source = element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Extracted && piece.RowId == row.Id);
                        ProjectReason reason = ProjectReason.None;
                        if (source != null)
                        {
                            // Il sottotitolo che il lavoro rifiuterebbe resta fuori con il motivo
                            TranslationFilePreparer.TryGetFormat(source.Path, out SubtitleTranslationFormat format);
                            TranslationTaskFile probe = new TranslationTaskFile { Path = source.Path, Format = format, Encoding = encoding };
                            if (TranslationFilePreparer.Prepare(probe, new List<TranslationTaskStyle>(), null, false) == null)
                                reason = ProjectReason.Of("web.toolbox.subtitleTranslation.fileRejected." + probe.RejectedReason);
                        }
                        if (source == null || !reason.IsEmpty)
                            element.SetState(ProjectStepKind.Translation, row.InputId, ProjectStepStatus.Error, reason, row.Id);
                        else
                        {
                            files.Add(source.Path);
                            settings.FileEncodings[source.Path] = encoding;
                            element.SetState(ProjectStepKind.Translation, row.InputId, ProjectStepStatus.Pending, "", row.Id);
                        }
                        element.StateOf(ProjectStepKind.Translation, row.InputId, row.Id).Fingerprint = this.TranslationFingerprint(row, element);
                    }
                }
            }
            if (used != null)
            {
                this._changed();
                this._translator.DeleteUnusedTasks(this._project.Id, used);
            }

            if (files.Count > 0)
            {
                taskId = this._translator.CreateTask(this._project, settings, files, out string error);
                if (taskId.Length == 0)
                {
                    this._log(AppText.F("toolbox.project.translationNotCreated", row.Language, error));
                    return false;
                }
                lock (this._lock)
                {
                    row.Translation.TaskId = taskId;
                }
                this._changed();
                this._log(AppText.Count("toolbox.project.translationCreated", files.Count));
            }
            if (taskId.Length == 0)
                return false;

            string refusal = this._translator.Analyze(taskId, auto, cancellationToken);
            if (refusal.Length > 0)
                this._log(AppText.F("toolbox.project.translationRefused", row.Language, refusal));
            return this.SyncTranslation(row, refusal);
        }

        /// <summary>
        /// Dopo la fermata: traduce, chiude da sé la revisione con AUTO traduzione e senza battute non tradotte, e a revisione approvata
        /// scrive i tradotti nella cartella della riga
        /// </summary>
        /// <param name="row">Riga «traduci»</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        /// <returns>Episodi il cui tradotto è cambiato, con l'input della riga</returns>
        private List<(ProjectElement Element, string InputId)> TranslateAndExport(ProjectResultRow row, CancellationToken cancellationToken)
        {
            List<(ProjectElement, string)> rewrite = new List<(ProjectElement, string)>();
            string taskId;
            bool auto;
            List<string> missing;
            lock (this._lock)
            {
                taskId = row.Translation.TaskId;
                auto = this._project.AutoTranslation;
                missing = this.TranslationElements(row).Where(element => element.StateOf(ProjectStepKind.Translation, row.InputId, row.Id).Status != ProjectStepStatus.Excluded &&
                    !element.Pieces.Exists(piece => piece.Kind == ProjectPieceKind.Translated && piece.RowId == row.Id && piece.State == ProjectPieceState.Valid &&
                        File.Exists(piece.Path))).Select(element => element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Extracted && piece.RowId == row.Id)?.Path).Where(path => path != null).ToList();
            }
            if (taskId.Length == 0)
                return rewrite;

            List<ProjectTranslatedFile> written = this._translator.Translate(taskId, auto, missing, out string refusal, cancellationToken);
            if (refusal.Length > 0)
                this._log(AppText.F("toolbox.project.translationRefused", row.Language, refusal));
            lock (this._lock)
            {
                foreach (ProjectTranslatedFile file in written)
                {
                    ProjectElement element = this._project.Elements.Find(item => item.Pieces.Exists(piece => piece.Kind == ProjectPieceKind.Extracted && piece.RowId == row.Id &&
                        piece.Path == file.SourcePath));
                    if (element == null)
                        continue;
                    ProjectPiece previous = element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Translated && piece.RowId == row.Id);
                    element.Pieces.Remove(previous);
                    ProjectPiece translated = AddPiece(element, ProjectPieceKind.Translated, row.InputId, row.Id, file.OutputPath);
                    if (translated == null)
                        continue;
                    translated.Encoding = file.Encoding;
                    // Un tradotto corretto dopo i pezzi della sua Lang li fa riscrivere
                    if (previous != null && (previous.Size != translated.Size || previous.ModifiedAt != translated.ModifiedAt))
                        rewrite.Add((element, row.InputId));
                }
            }
            this._changed();
            this.SyncTranslation(row, refusal);
            return rewrite;
        }

        /// <summary>
        /// Riporta negli episodi lo stato del lavoro di una riga «traduci»: analisi, glossario, traduzione, pause, file bloccati o tolti,
        /// revisione ed export. Un tradotto non ancora scritto nella cartella della riga, o da rifare, resta da fare; un sottotitolo estratto
        /// che il lavoro non contiene rende da rifare la traduzione dell'episodio, e la riga aspetta un lavoro nuovo che lo contiene, salvo
        /// quello rifiutato prima di entrarci, che aspetta la scelta; un episodio lasciato senza il tradotto resta escluso; una traduzione da
        /// rifare per un cambio della riga aspetta il lavoro nuovo
        /// </summary>
        /// <param name="row">Riga «traduci»</param>
        /// <param name="refusal">Motivo per cui il lavoro non è partito: gli episodi in attesa lo mostrano</param>
        /// <returns>True con il glossario da approvare</returns>
        private bool SyncTranslation(ProjectResultRow row, string refusal = "")
        {
            string taskId = row.Translation.TaskId;
            ProjectTranslationStatus status = taskId.Length > 0 ? this._translator.StatusOf(taskId) : null;
            if (status == null)
                return false;
            bool awaiting;
            lock (this._lock)
            {
                // Il sottotitolo che il lavoro non contiene rende il lavoro superato, e il lavoro nuovo ha tutta la riga, lui compreso: quello
                // estratto dopo la nascita del lavoro, e quello rimasto fuori perché mancava o era rifiutato, se da allora è cambiato. Il
                // sottotitolo rifiutato e rimasto uguale resta fuori con il motivo
                foreach (ProjectElement element in this.TranslationElements(row))
                {
                    ProjectPiece source = element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Extracted && piece.RowId == row.Id);
                    ProjectStepState state = element.StateOf(ProjectStepKind.Translation, row.InputId, row.Id);
                    if (source != null && !status.Files.ContainsKey(source.Path) && state.Status is not (ProjectStepStatus.Excluded or ProjectStepStatus.Superseded) &&
                        (state.Status != ProjectStepStatus.Error || state.Fingerprint != this.TranslationFingerprint(row, element)))
                    {
                        state.Fingerprint = this.TranslationFingerprint(row, element, false);
                        this.SupersedeFrom(element, state);
                    }
                }
                // Il lavoro nato con altri ingressi non trattiene il giro: la riga aspetta il lavoro nuovo
                awaiting = this.AwaitsNewTask(row);
                if (awaiting)
                    this._pendingGlossaries.Remove(row.Id);
                else if (status.GlossaryPending)
                    this._pendingGlossaries.Add(row.Id);
                else
                    this._pendingGlossaries.Remove(row.Id);
            }
            if (awaiting)
            {
                this._changed();
                return false;
            }
            lock (this._lock)
            {
                foreach (ProjectElement element in this.TranslationElements(row))
                {
                    ProjectPiece source = element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Extracted && piece.RowId == row.Id);
                    ProjectStepState state = element.StateOf(ProjectStepKind.Translation, row.InputId, row.Id);
                    if (source == null || state.Status == ProjectStepStatus.Excluded)
                        continue;
                    // Il sottotitolo rifiutato prima di entrare nel lavoro resta con il motivo
                    if (!status.Files.TryGetValue(source.Path, out (ProjectStepStatus Status, ProjectReason Reason) file))
                        continue;
                    if (file.Status is ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings &&
                        !element.Pieces.Exists(piece => piece.Kind == ProjectPieceKind.Translated && piece.RowId == row.Id && piece.State == ProjectPieceState.Valid &&
                            File.Exists(piece.Path)))
                        file = (ProjectStepStatus.Pending, ProjectReason.None);
                    if (file.Status == ProjectStepStatus.Pending && refusal.Length > 0)
                        file = (ProjectStepStatus.WaitingForUser, refusal);
                    if (state.Status != file.Status || !state.Cause.Equals(file.Reason))
                        element.SetState(ProjectStepKind.Translation, row.InputId, file.Status, file.Reason, row.Id);
                }
            }
            this._changed();
            return status.GlossaryPending;
        }

        /// <summary>
        /// Rifà pipeline e opzioni di ogni Lang preparata dalle impostazioni correnti: coppie Source↔Lang degli episodi inclusi, tracce
        /// tenute e loro conversione, impostazioni del pannello della Lang
        /// </summary>
        /// <returns>False se una Lang non si inizializza: il motivo è nel log e nell'avviso</returns>
        private bool PrepareLangs()
        {
            foreach (ProjectLang lang in this.PreparedLangs())
            {
                List<ProjectElement> elements;
                lock (this._lock)
                {
                    elements = this._project.Elements.Where(element => element.Included && element.MatchOf(lang.Id) is { LangPath.Length: > 0 } &&
                        this.SelectionOf(element, lang, element.MatchOf(lang.Id).LangPath).IsProcessable).ToList();
                }
                if (elements.Count == 0)
                    continue;
                // Pannello della Lang, coppie dei suoi episodi e, per ogni coppia, tracce tenute con la loro conversione. Formato e
                // riduzione delle opzioni sono quelli di una riga convertita della Lang: servono alla validazione e agli strumenti, ogni
                // traccia usa la conversione della sua riga
                List<AudioConversion> conversions = this._project.Rows.Where(row => row.Kind == ProjectRowKind.Group && row.Kept && row.InputId == lang.Id &&
                    row.Conversion != null && this.Inventory.GroupOf(row)?.Group.Type == "audio").Select(row => row.Conversion).ToList();
                // Deep e correzione della velocità vogliono un formato anche senza audio Lang tenuto (soli sottotitoli o solo il tradotto): il
                // formato non tocca nessuna traccia, perché la selezione non ha audio Lang
                AudioConversion sample = conversions.Find(conversion => conversion.Downsample24To16) ?? conversions.FirstOrDefault() ??
                    (lang.MuxKind == RemuxMuxKind.DeepAnalysis || lang.SpeedCorrectionMode != Options.SPEED_CORRECTION_OFF ? new AudioConversion("flac", false, false, -1, false, 0) : null);
                Options options = new Options
                {
                    Mode = Options.MODE_REMUX,
                    SourceFolder = this._project.SourcePath,
                    LanguageFolder = lang.Path,
                    Recursive = this._project.Recursive,
                    MatchPattern = this._project.MatchPattern,
                    DeepAnalysis = lang.MuxKind == RemuxMuxKind.DeepAnalysis,
                    ConstantDelayFirst = lang.MuxKind == RemuxMuxKind.DeepAnalysis && lang.ConstantDelayFirst,
                    DestinationFolder = this._project.DestinationFolder,
                    CopyLangChapters = this._project.ChaptersInputId == lang.Id,
                    AudioDelay = lang.AudioDelay,
                    SubtitleDelay = lang.SubtitleDelay,
                    SpeedCorrectionMode = lang.SpeedCorrectionMode,
                    ManualStretchFactor = lang.ManualStretchFactor,
                    AnalysisCropSourcePx = lang.AnalysisCropSourcePx,
                    AnalysisCropLanguagePx = lang.AnalysisCropLanguagePx,
                    AudioSourceFillThresholdMs = lang.AudioSourceFillThresholdMs,
                    AudioSourceFillLanguage = lang.AudioSourceFillLanguage,
                    AudioSourceFillStart = lang.AudioSourceFillStart,
                    AudioSourceFillEnd = lang.AudioSourceFillEnd,
                    AudioSourceFillInsertSilence = lang.AudioSourceFillInsertSilence,
                    AudioSourceFillGainDb = lang.AudioSourceFillGainDb,
                    SubtitleCanvasRewrite = lang.SubtitleCanvasRewrite,
                    AudioFormat = sample != null ? sample.Format : "",
                    AudioDownsample24To16 = sample != null && sample.Downsample24To16,
                    AudioPeakNormalize = sample != null && sample.PeakNormalize,
                    AudioPeakTargetDb = sample != null ? sample.PeakTargetDb : -1.0,
                    AudioFixedGain = sample != null && sample.FixedGain,
                    AudioFixedGainDb = sample != null ? sample.FixedGainDb : 0.0,
                    AudioProcessingScope = sample != null ? "lang" : "disabled",
                    SkipPairsWithoutSelectedLangTracks = true,
                    ExplicitPairs = new List<RemuxExplicitPair>(),
                    ExplicitTrackSelection = new RemuxTrackSelection()
                };
                foreach (ProjectElement element in elements)
                {
                    string langPath = element.MatchOf(lang.Id).LangPath;
                    options.ExplicitPairs.Add(new RemuxExplicitPair { SourceFilePath = element.SourcePath, LangFilePath = langPath, EpisodeId = element.EpisodeId });
                    options.ExplicitTrackSelection.Pairs.Add(this.SelectionOf(element, lang, langPath));
                }
                ProcessingPipeline pipeline = new ProcessingPipeline();
                pipeline.OnLogMessage += (section, level, text) =>
                {
                    if (level == LogLevel.Error)
                        this._log(text);
                };
                PipelineInitializationResult init = pipeline.InitializeDetailed(options);
                if (!init.Success)
                {
                    string reason = string.Join(" · ", init.Errors.Select(issue => issue.Message));
                    this._log(AppText.F("toolbox.project.langNotReady", this._project.LangLabel(lang), reason));
                    // Il giro qui è ancora in lavorazione: lo stato dell'avviso è la fermata che segue
                    this.Notice?.Invoke(new ProjectRunNotice(ProjectRunState.Stopped, AppText.T("web.toolbox.project.run.Stopped"),
                        new List<string> { AppText.F("toolbox.project.langNotReady", this._project.LangLabel(lang), reason) }, ""));
                    return false;
                }
                this._langs[lang.Id] = (options, pipeline);
            }
            return true;
        }

        /// <summary>
        /// Tracce di una coppia: della Lang quelle delle righe tenute presenti nei file dell'episodio, con la conversione della riga; del
        /// Source tutto l'audio, fra cui il riempimento sceglie la sua traccia. Un sottotitolo della Lang da tradurre rende la coppia
        /// elaborabile anche senza tracce tenute, perché il tradotto si allinea come sottotitolo esterno; lo stesso la riga Capitoli che
        /// punta alla Lang, perché i capitoli si allineano
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="lang">Lang</param>
        /// <param name="langPath">File Lang dell'episodio</param>
        /// <returns>Selezione della coppia</returns>
        private RemuxPairTrackSelection SelectionOf(ProjectElement element, ProjectLang lang, string langPath)
        {
            RemuxPairTrackSelection selection = new RemuxPairTrackSelection
            {
                SourceFilePath = element.SourcePath,
                LangFilePath = langPath,
                LangAudioConversions = new Dictionary<int, AudioConversion>()
            };
            if (this.Inventory == null)
                return selection;
            selection.HasExternalSubtitles = this.TranslationRows().Exists(row => row.InputId == lang.Id && this.TranslationTrackOf(element, row) != null);
            selection.HasLangChapters = this._project.ChaptersInputId == lang.Id;
            foreach (ProjectResultRow row in this._project.Rows.Where(item => item.Kind == ProjectRowKind.Group && item.Kept && item.InputId == lang.Id))
            {
                ProjectTrackGroup group = this.Inventory.GroupOf(row);
                if (group == null)
                    continue;
                foreach (RemuxTrackMember member in group.Group.Members.Where(item => item.PairKey == element.Id))
                {
                    if (group.Group.Type == "audio")
                    {
                        selection.LangAudioIds.Add(member.Track.Id);
                        if (row.Conversion != null)
                            selection.LangAudioConversions[member.Track.Id] = row.Conversion;
                    }
                    else if (group.Group.Type == "subtitles")
                        selection.LangSubIds.Add(member.Track.Id);
                }
            }
            foreach (ProjectTrackGroup group in this.Inventory.Groups.Where(item => item.InputId == Project.SOURCE_INPUT_ID && item.Group.Type == "audio"))
            {
                foreach (RemuxTrackMember member in group.Group.Members.Where(item => item.PairKey == element.Id))
                    selection.SourceAudioIds.Add(member.Track.Id);
            }
            return selection;
        }

        /// <summary>
        /// Righe «converti» del Source o di una Lang di tracce sfuse con le tracce dell'episodio
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="inputId">Source o Lang di tracce sfuse</param>
        /// <returns>Riga e traccia, nell'ordine della tabella</returns>
        private List<(ProjectResultRow Row, TrackInfo Track)> InputTracksOf(ProjectElement element, string inputId)
        {
            List<(ProjectResultRow, TrackInfo)> result = new List<(ProjectResultRow, TrackInfo)>();
            if (this.Inventory == null)
                return result;
            foreach (ProjectResultRow row in this._project.Rows.Where(item => item.Kind == ProjectRowKind.Group && item.Kept && item.InputId == inputId &&
                item.Conversion != null))
            {
                ProjectTrackGroup group = this.Inventory.GroupOf(row);
                if (group == null || group.Group.Type != "audio")
                    continue;
                result.AddRange(group.Group.Members.Where(member => member.PairKey == element.Id).Select(member => (row, member.Track)));
            }
            return result;
        }

        /// <summary>
        /// Lang di tracce sfuse di un episodio: quelle con una riga tenuta o una riga «traduci» nella tabella, da cui l'episodio non è
        /// stato escluso; una senza file abbinato aspetta l'utente
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Lang nell'ordine del Project</returns>
        private List<ProjectLang> TrackLangsOf(ProjectElement element)
        {
            return this._project.Langs.Where(lang => lang.Tracks && this.HasResultRows(lang.Id) && element.MatchOf(lang.Id)?.Excluded != true).ToList();
        }

        /// <summary>
        /// Input i cui pezzi sono l'audio convertito: il Source con una riga «converti», ogni Lang di tracce sfuse dell'episodio
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <returns>Input nell'ordine del Project</returns>
        private List<string> ConvertedInputsOf(ProjectElement element)
        {
            List<string> inputs = this.InputTracksOf(element, Project.SOURCE_INPUT_ID).Count > 0 ? new List<string> { Project.SOURCE_INPUT_ID } : new List<string>();
            inputs.AddRange(this.TrackLangsOf(element).Select(tracksLang => tracksLang.Id));
            return inputs;
        }

        /// <summary>
        /// Lang di video con almeno una riga tenuta o una riga «traduci» nella tabella, o con la riga Capitoli che punta a lei
        /// </summary>
        /// <returns>Lang nell'ordine del Project</returns>
        private List<ProjectLang> PreparedLangs()
        {
            lock (this._lock)
            {
                return this._project.Langs.Where(lang => !lang.Tracks && this.HasResultRows(lang.Id)).ToList();
            }
        }

        /// <summary>
        /// True se una Lang dà qualcosa al risultato: una riga tenuta, il tradotto di una riga «traduci» o
        /// i capitoli della riga Capitoli
        /// </summary>
        /// <param name="inputId">Lang</param>
        /// <returns>True con una riga tenuta o «traduci» dell'input, o con la riga Capitoli che punta a lui</returns>
        private bool HasResultRows(string inputId)
        {
            return this._project.ChaptersInputId == inputId ||
                this._project.Rows.Exists(row => row.InputId == inputId && ((row.Kind == ProjectRowKind.Group && row.Kept) || (row.Kind == ProjectRowKind.Translation && row.Translation != null)));
        }

        /// <summary>
        /// Righe «traduci» il cui gruppo d'origine è nell'inventario
        /// </summary>
        /// <returns>Righe nell'ordine della tabella</returns>
        private List<ProjectResultRow> TranslationRows()
        {
            lock (this._lock)
            {
                return this._project.Rows.Where(row => row.Kind == ProjectRowKind.Translation && row.Translation != null && this.Inventory != null &&
                    this._project.Rows.Find(origin => origin.Id == row.TranslatedRowId) is ProjectResultRow origin && this.Inventory.GroupOf(origin) != null).ToList();
            }
        }

        /// <summary>
        /// Traccia d'origine di una riga «traduci» nei file di un episodio: c'è se il gruppo d'origine è nei suoi file e, per una Lang,
        /// se il file Lang è abbinato. Da chiamare sotto il lock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="row">Riga «traduci»</param>
        /// <returns>Traccia, null se l'episodio non ha il sottotitolo da tradurre</returns>
        private TrackInfo TranslationTrackOf(ProjectElement element, ProjectResultRow row)
        {
            ProjectResultRow origin = this._project.Rows.Find(item => item.Id == row.TranslatedRowId);
            ProjectTrackGroup group = origin != null ? this.Inventory?.GroupOf(origin) : null;
            if (group == null || (row.InputId != Project.SOURCE_INPUT_ID && element.MatchOf(row.InputId) is not { LangPath.Length: > 0 }))
                return null;
            return group.Group.Members.FirstOrDefault(member => member.PairKey == element.Id)?.Track;
        }

        /// <summary>
        /// Episodi inclusi e non esclusi che hanno il sottotitolo da tradurre di una riga «traduci»; da chiamare sotto il lock
        /// </summary>
        /// <param name="row">Riga «traduci»</param>
        /// <returns>Episodi nell'ordine dell'elenco</returns>
        private List<ProjectElement> TranslationElements(ProjectResultRow row)
        {
            return this._project.Elements.Where(element => element.Included && !IsExcluded(element) && this.TranslationTrackOf(element, row) != null).ToList();
        }

        /// <summary>
        /// True se i pezzi di un input di un episodio aspettano un tradotto: una sua riga «traduci» non l'ha ancora scritto, né
        /// l'episodio è stato lasciato senza, oppure il suo sottotitolo è da estrarre di nuovo
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="inputId">Input</param>
        /// <returns>True se i pezzi aspettano</returns>
        private static bool HeldForTranslation(ProjectElement element, string inputId)
        {
            return element.States.Exists(state => state.InputId == inputId &&
                ((state.Step == ProjectStepKind.Translation && state.Status is not (ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings or ProjectStepStatus.Excluded)) ||
                (state.Step == ProjectStepKind.Extraction && state.Status is ProjectStepStatus.Pending or ProjectStepStatus.Running or ProjectStepStatus.Superseded)));
        }

        /// <summary>
        /// Sincronizza gli episodi dati con una Lang: un record nuovo per ciascuno, analisi, lavoro a mano salvato rimesso sopra
        /// </summary>
        /// <param name="lang">Lang</param>
        /// <param name="elements">Episodi</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        private void Synchronize(ProjectLang lang, List<ProjectElement> elements, CancellationToken cancellationToken)
        {
            if (!this._langs.TryGetValue(lang.Id, out (Options Options, ProcessingPipeline Pipeline) run))
                return;
            List<FileProcessingRecord> scanned = run.Pipeline.ScanFiles(true);
            foreach (ProjectElement element in elements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string langPath = element.MatchOf(lang.Id)?.LangPath ?? "";
                FileProcessingRecord record = scanned.Find(item => item.SourceFilePath == element.SourcePath && item.LangFilePath == langPath);
                if (record == null)
                    continue;
                lock (this._recordKeys)
                {
                    string key = RecordKey(element.Id, lang.Id);
                    if (!this._recordKeys.Contains(key))
                        this._recordKeys.Add(key);
                    this._records[key] = record;
                }
                lock (this._lock)
                {
                    this.SetRunning(element, ProjectStepKind.Synchronization, lang.Id);
                }
                this._changed();
                try
                {
                    run.Pipeline.AnalyzeFile(record, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    lock (this._lock)
                    {
                        element.SetState(ProjectStepKind.Synchronization, lang.Id, ProjectStepStatus.Pending, "");
                    }
                    this._changed();
                    throw;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    ProjectReason exception = this.FailureReason(ex);
                    if (exception.Key.Length > 0)
                        record.FailWith(LogSection.General, exception.Key, exception.Args.ToArray<object>());
                    else
                        record.Fail(LogSection.General, exception.Text);
                }

                ProjectRemuxWork work;
                lock (this._lock)
                {
                    work = element.ManualWork.Find(item => item.LangId == lang.Id);
                }
                if (work != null && record.Status is FileStatus.Analyzed or FileStatus.Error)
                {
                    if (work.ManualAudioDelayMs != 0 || work.ManualSubDelayMs != 0)
                    {
                        record.ManualAudioDelayMs = work.ManualAudioDelayMs;
                        record.ManualSubDelayMs = work.ManualSubDelayMs;
                        run.Pipeline.RecalculateDelays(record);
                        run.Pipeline.BuildMergeCommand(record);
                    }
                    string error = work.ManualMap == null ? "" :
                        this.ApplyMap(record, lang.Id, work.ManualMap, work.SourceDurationMs, work.LanguageDurationMs, work.SourceTailToleranceMs);
                    if (error.Length > 0)
                        this._log(AppText.F("toolbox.project.mapNotRestored", this.ElementLabel(element), error));
                }

                // Lo skip con un codice e l'errore da una risorsa di testo restano risorse, mostrate nella lingua del momento
                ProjectReason skip = record.SkippedByTrackSelection ? ProjectReason.Of("remuxConfiguration.noLangSelected") :
                    !string.IsNullOrEmpty(record.SkipCode) ? ProjectReason.Of(record.SkipCode) : record.SkipReason ?? "";
                ProjectReason failure = ProjectReason.OfError(record);
                (ProjectStepStatus status, ProjectReason reason) = record.Status switch
                {
                    FileStatus.Analyzed => (ProjectStepStatus.Analyzed, ProjectReason.None),
                    FileStatus.Skipped => (ProjectStepStatus.Error, skip),
                    // Un'analisi rifiutata con la mappa candidata attende l'utente nell'editor
                    FileStatus.Error when record.DeepAnalysisMap != null => (ProjectStepStatus.WaitingForUser, failure),
                    _ => (ProjectStepStatus.Error, failure)
                };
                lock (this._lock)
                {
                    element.SetState(ProjectStepKind.Synchronization, lang.Id, status, reason);
                }
                this._changed();
            }
        }

        /// <summary>
        /// Mette una mappa corretta al posto di quella dell'analisi e riporta il record pronto per i pezzi
        /// </summary>
        /// <param name="record">Record</param>
        /// <param name="langId">Lang</param>
        /// <param name="map">Mappa corretta</param>
        /// <param name="sourceDurationMs">Durata del Source</param>
        /// <param name="languageDurationMs">Durata della Lang</param>
        /// <param name="sourceTailToleranceMs">Durata dell'ultimo fotogramma del Source</param>
        /// <returns>Errore, vuoto se applicata</returns>
        private string ApplyMap(FileProcessingRecord record, string langId, EditMap map, double sourceDurationMs, double languageDurationMs, double sourceTailToleranceMs)
        {
            ProcessingPipeline pipeline = this._langs[langId].Pipeline;
            string error = new PipelineManualEditMapApplier().Apply(record, map, sourceDurationMs, languageDurationMs, sourceTailToleranceMs);
            if (error.Length > 0)
                return error;
            record.ReopenForRemux();
            pipeline.RecalculateDelays(record);
            pipeline.BuildMergeCommand(record);
            return record.Status == FileStatus.Analyzed ? "" : !string.IsNullOrEmpty(record.ErrorMessage) ? record.ErrorMessage : AppText.T("web.editMap.rebuildFailed");
        }

        /// <summary>
        /// Scrive i pezzi di una Lang di un episodio sincronizzato: audio e sottotitoli allineati, con i tradotti delle sue righe
        /// «traduci» come sottotitoli esterni sulla base della Lang, capitoli se la riga Capitoli punta alla Lang. Una sincronizzazione
        /// persa dalla memoria si rifà prima, con il lavoro a mano salvato; uno stop o un errore non lasciano pezzi
        /// </summary>
        /// <param name="lang">Lang</param>
        /// <param name="element">Episodio</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        private void WriteLangPieces(ProjectLang lang, ProjectElement element, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!this._langs.TryGetValue(lang.Id, out (Options Options, ProcessingPipeline Pipeline) run))
                return;
            FileProcessingRecord record = this.RecordOf(element.Id, lang.Id);
            if (record == null || record.Status is not (FileStatus.Analyzed or FileStatus.Done or FileStatus.MuxError))
            {
                this.Synchronize(lang, new List<ProjectElement> { element }, cancellationToken);
                record = this.RecordOf(element.Id, lang.Id);
                if (record == null || record.Status != FileStatus.Analyzed)
                    return;
            }

            string folder = this.WorkFolder(element.Id, lang.Id);
            record.ReopenForRemux();
            List<ProjectPiece> translated;
            lock (this._lock)
            {
                // Il tradotto entra senza nome né flag di default, che sono dell'Assemblaggio, e con il flag forced dell'origine
                translated = element.Pieces.Where(piece => piece.Kind == ProjectPieceKind.Translated && piece.InputId == lang.Id &&
                    element.FindState(ProjectStepKind.Translation, lang.Id, piece.RowId)?.Status is ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings).ToList();
                record.ExternalSubtitles = translated.Select(piece =>
                {
                    ProjectResultRow row = this._project.Rows.Find(item => item.Id == piece.RowId);
                    return new ExternalSubtitle
                    {
                        FilePath = piece.Path,
                        Language = row.Language,
                        ForcedTrack = this.TranslationTrackOf(element, row)?.ForcedTrack ?? false,
                        TimeBase = Options.EXTERNAL_SUBTITLE_BASE_LANG,
                        Codec = ExternalSubtitle.CodecForExtension(Path.GetExtension(piece.Path)),
                        Charset = piece.Encoding.Length > 0 ? piece.Encoding : ExternalSubtitle.DEFAULT_CHARSET
                    };
                }).ToList();
                element.Pieces.RemoveAll(piece => piece.InputId == lang.Id && piece.Kind is ProjectPieceKind.LangMedia or ProjectPieceKind.Chapters);
                this.SetRunning(element, ProjectStepKind.Pieces, lang.Id);
            }
            this._changed();
            ResetFolder(folder);
            string mediaFile = Path.Combine(folder, LANG_MEDIA_FILE);
            string chaptersFile = Path.Combine(folder, CHAPTERS_FILE);
            List<TrackInfo> mediaTracks = new List<TrackInfo>();
            bool written = run.Pipeline.WriteLangPieces(record, mediaFile, chaptersFile, mediaTracks, cancellationToken);
            if (!written)
                ResetFolder(folder);
            bool chaptersMissing = false;
            lock (this._lock)
            {
                if (cancellationToken.IsCancellationRequested)
                    element.SetState(ProjectStepKind.Pieces, lang.Id, ProjectStepStatus.Pending, "");
                else if (!written)
                    element.SetState(ProjectStepKind.Pieces, lang.Id, ProjectStepStatus.Error, ProjectReason.OfError(record));
                else
                {
                    // Un sottotitolo esterno ha l'ID negativo del record: -(i+1) per l'i-esimo tradotto
                    ProjectPiece media = AddPiece(element, ProjectPieceKind.LangMedia, lang.Id, "", mediaFile);
                    media?.Tracks.AddRange(mediaTracks.Select(track => track.Id >= 0 ? new ProjectPieceTrack { TrackId = track.Id } :
                        new ProjectPieceTrack { TrackId = -1, RowId = translated[-track.Id - 1].RowId }));
                    // La Lang della riga Capitoli senza capitoli nel file dell'episodio: il file risultato esce senza capitoli
                    chaptersMissing = AddPiece(element, ProjectPieceKind.Chapters, lang.Id, "", chaptersFile) == null && this._project.ChaptersInputId == lang.Id;
                    element.SetState(ProjectStepKind.Synchronization, lang.Id, ProjectStepStatus.Done, "");
                    element.SetState(ProjectStepKind.Pieces, lang.Id, ProjectStepStatus.Done, "");
                    this.SupersedeResult(element);
                }
            }
            this._changed();
            if (chaptersMissing)
                this._log(AppText.F("toolbox.project.noLangChapters", this.ElementLabel(element), this._project.LangLabel(lang)));
            cancellationToken.ThrowIfCancellationRequested();
        }

        /// <summary>
        /// Scrive l'audio convertito del Source o di una Lang di tracce sfuse per le righe «converti» che non hanno il pezzo valido:
        /// un file per traccia dell'episodio, nel formato della sua riga. I pezzi delle altre righe restano. Una traccia già nel formato
        /// chiesto, senza nulla da cambiare, resta nel suo file senza pezzo; una Lang di tracce sfuse senza righe «converti» è subito
        /// pronto
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="inputId">Source o Lang di tracce sfuse</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        private void WriteInputPieces(ProjectElement element, string inputId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<(ProjectResultRow Row, TrackInfo Track)> tracks;
            HashSet<string> kept;
            string inputPath;
            string folder = this.WorkFolder(element.Id, inputId);
            lock (this._lock)
            {
                element.Pieces.RemoveAll(piece => piece.Kind == ProjectPieceKind.SourceAudio && piece.InputId == inputId && piece.State != ProjectPieceState.Valid);
                kept = element.Pieces.Where(piece => piece.Kind == ProjectPieceKind.SourceAudio && piece.InputId == inputId).Select(piece => piece.Path).ToHashSet(StringComparer.Ordinal);
                tracks = this.InputTracksOf(element, inputId).Where(item => !element.Pieces.Exists(piece => piece.Kind == ProjectPieceKind.SourceAudio && piece.RowId == item.Row.Id)).ToList();
                inputPath = inputId == Project.SOURCE_INPUT_ID ? element.SourcePath : element.MatchOf(inputId)?.LangPath ?? "";
                this.SetRunning(element, ProjectStepKind.Pieces, inputId);
            }
            this._changed();
            // Nella cartella restano solo i pezzi validi
            Directory.CreateDirectory(folder);
            foreach (string stale in Directory.GetFiles(folder).Where(path => !kept.Contains(path)))
                File.Delete(stale);

            FileProcessingRecord record = new FileProcessingRecord
            {
                SourceFilePath = inputPath,
                SourceFileName = Path.GetFileName(inputPath),
                EpisodeId = element.EpisodeId
            };
            Options options = new Options();
            List<(string RowId, string Path)> written = new List<(string, string)>();
            ProjectReason error = ProjectReason.None;
            PipelineRecordMedia media = null;
            try
            {
                string openError = "";
                if (tracks.Count > 0)
                    media = PipelineRecordMedia.Open(record, options, false, out openError);
                error = openError;
                if (media != null && error.IsEmpty)
                {
                    MkvToolsService mkvService = new MkvToolsService(options.MkvMergePath);
                    MkvFileInfo sourceInfo = mkvService.GetFileInfo(media.SourcePath);
                    string ffmpegPath = new ToolPathResolverService(AppSettingsService.Instance.ConfigFolder).ResolveFfmpegPath(true, true,
                        tracks.Exists(item => item.Row.Conversion.Downsample24To16));
                    if (sourceInfo == null)
                        error = ProjectReason.Of("remux.pipeline.sourceTracksReadFailed");
                    else if (string.IsNullOrEmpty(ffmpegPath))
                        error = ProjectReason.Of("toolbox.project.ffmpegUnavailable");
                    else
                    {
                        AudioProcessingRequest request = new AudioProcessingRequest
                        {
                            Record = record,
                            Options = options,
                            SourceFilePath = media.SourcePath,
                            SourceInfo = sourceInfo
                        };
                        foreach ((ProjectResultRow row, TrackInfo track) in tracks)
                        {
                            TrackInfo sourceTrack = sourceInfo.Tracks.Find(item => item.Id == track.Id);
                            if (sourceTrack == null)
                                continue;
                            request.SourceTracksToProcess.Add(sourceTrack);
                            request.GenericSourceTrackIds.Add(sourceTrack.Id);
                            request.SourceConversions[sourceTrack.Id] = row.Conversion;
                        }
                        AudioProcessingResult result = new AudioProcessingService(ffmpegPath, folder, mkvService).Process(request);
                        // Un errore scritto anche nel record ne porta la risorsa di testo
                        if (!result.Success)
                            error = result.ErrorMessage == record.ErrorMessage ? ProjectReason.OfError(record) : result.ErrorMessage ?? "";
                        else
                        {
                            foreach ((ProjectResultRow row, TrackInfo track) in tracks)
                            {
                                if (!result.SourceOutputFiles.TryGetValue(track.Id, out string file) || string.IsNullOrEmpty(file))
                                    continue;
                                string target = Path.Combine(folder, row.Id + "-t" + track.Id + Path.GetExtension(file));
                                File.Move(file, target, true);
                                written.Add((row.Id, target));
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                error = this.FailureReason(ex);
            }
            finally
            {
                media?.Dispose();
            }

            bool stopped = cancellationToken.IsCancellationRequested;
            if (stopped || !error.IsEmpty)
            {
                foreach (string stale in Directory.GetFiles(folder).Where(path => !kept.Contains(path)))
                    File.Delete(stale);
            }
            lock (this._lock)
            {
                if (stopped)
                    element.SetState(ProjectStepKind.Pieces, inputId, ProjectStepStatus.Pending, "");
                else if (!error.IsEmpty)
                    element.SetState(ProjectStepKind.Pieces, inputId, ProjectStepStatus.Error, error);
                else
                {
                    foreach ((string rowId, string path) in written)
                        AddPiece(element, ProjectPieceKind.SourceAudio, inputId, rowId, path);
                    element.SetState(ProjectStepKind.Pieces, inputId, ProjectStepStatus.Done, "");
                    this.SupersedeResult(element);
                }
            }
            this._changed();
            cancellationToken.ThrowIfCancellationRequested();
        }

        /// <summary>
        /// Assembla e rifinisce gli episodi pronti: tutti i pezzi delle loro Lang e del Source scritti e nessun tradotto del Source
        /// atteso. Ogni file si scrive nella destinazione e prende il posto del risultato precedente, che si cancella se stava altrove;
        /// poi, per episodio e nell'ordine fisso, Catalogo e Preset fino al primo passo non riuscito, e in fondo la Rinomina, in una volta
        /// sola per tutti gli episodi arrivati lì
        /// </summary>
        /// <param name="cancellationToken">Stop dell'utente</param>
        private void AssembleAndFinish(CancellationToken cancellationToken)
        {
            List<ProjectExpectedFile> files;
            List<ProjectElement> ready;
            lock (this._lock)
            {
                files = ProjectExpectedFile.Build(this._project, this.Inventory);
                ready = this._project.Elements.Where(element => element.Included && !IsExcluded(element) &&
                    element.FindState(ProjectStepKind.Assembly, "")?.Status is ProjectStepStatus.Pending or ProjectStepStatus.Superseded &&
                    this.LangsOf(element).All(lang => element.FindState(ProjectStepKind.Pieces, lang.Id)?.Status == ProjectStepStatus.Done) &&
                    this.ConvertedInputsOf(element).All(inputId => element.FindState(ProjectStepKind.Pieces, inputId)?.Status == ProjectStepStatus.Done) &&
                    !HeldForTranslation(element, Project.SOURCE_INPUT_ID) && this.TrackLangsOf(element).All(tracksLang => !HeldForTranslation(element, tracksLang.Id))).ToList();
            }

            int failed = 0;
            foreach (ProjectElement element in ready)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ProjectExpectedFile file = files.Find(item => item.Element == element);
                lock (this._lock)
                {
                    this.SetRunning(element, ProjectStepKind.Assembly, "");
                }
                this._changed();
                ProjectReason error;
                try
                {
                    error = file == null ? ProjectReason.Of("toolbox.project.tracksNotRead") : this._assembler.Assemble(element, file, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    lock (this._lock)
                    {
                        element.SetState(ProjectStepKind.Assembly, "", ProjectStepStatus.Pending, "");
                    }
                    this._changed();
                    throw;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    error = this.FailureReason(ex);
                }

                string superseded = "";
                lock (this._lock)
                {
                    // Lo stop uccide mkvmerge o ffmpeg: l'errore che ne viene non è dell'episodio
                    if (!error.IsEmpty && cancellationToken.IsCancellationRequested)
                        element.SetState(ProjectStepKind.Assembly, "", ProjectStepStatus.Pending, "");
                    else if (!error.IsEmpty)
                        element.SetState(ProjectStepKind.Assembly, "", ProjectStepStatus.Error, error);
                    else
                    {
                        // Il risultato precedente rimasto a un altro percorso, per esempio rinominato, lascia il posto al nuovo
                        ProjectPiece previous = element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Result);
                        if (previous != null && !PathIdentity.IsSame(previous.Path, file.Path))
                            superseded = previous.Path;
                        this.SupersedeResult(element);
                        element.Pieces.RemoveAll(piece => piece.Kind == ProjectPieceKind.Result);
                        AddPiece(element, ProjectPieceKind.Result, "", "", file.Path);
                        element.SetState(ProjectStepKind.Assembly, "", ProjectStepStatus.Done, "");
                    }
                }
                if (superseded.Length > 0 && File.Exists(superseded))
                {
                    try
                    {
                        File.Delete(superseded);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        this._log(AppText.F("toolbox.project.oldResultKept", this.ElementLabel(element), superseded, ex.Message));
                    }
                }
                this._changed();
                cancellationToken.ThrowIfCancellationRequested();
                failed += error.IsEmpty ? 0 : 1;
                this._log(AppText.F("toolbox.project.finalStepLog", AppText.T("web.toolbox.project.stepName." + ProjectStepKind.Assembly), this.ElementLabel(element),
                    AppText.T("web.toolbox.project.status." + (error.IsEmpty ? ProjectStepStatus.Done : ProjectStepStatus.Error)) + (error.IsEmpty ? "" : " · " + error)));
            }
            if (ready.Count > 0)
                this._log(AppText.F("toolbox.project.assemblyDone", ready.Count - failed, failed));

            // Catalogo e Preset sul posto, episodio per episodio, fino al primo passo non riuscito
            ProjectFinishing finishing = new ProjectFinishing(this._downloader);
            List<ProjectStepKind> steps;
            List<ProjectElement> assembled;
            lock (this._lock)
            {
                steps = this.FinishingSteps();
                assembled = this._project.Elements.Where(element => element.Included && !IsExcluded(element) &&
                    element.FindState(ProjectStepKind.Assembly, "")?.Status == ProjectStepStatus.Done).ToList();
            }
            foreach (ProjectElement element in assembled)
            {
                foreach (ProjectStepKind step in steps.Where(item => item != ProjectStepKind.Rename))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string resultPath;
                    lock (this._lock)
                    {
                        ProjectStepStatus current = element.StateOf(step, "").Status;
                        if (current is ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings)
                            continue;
                        if (current is not (ProjectStepStatus.Pending or ProjectStepStatus.Superseded))
                            break;
                        ProjectPiece result = element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Result);
                        resultPath = result != null && File.Exists(result.Path) ? result.Path : "";
                        this.SetRunning(element, step, "");
                    }
                    this._changed();

                    ProjectFinishingOutcome outcome = resultPath.Length == 0 ?
                        new ProjectFinishingOutcome(ProjectStepStatus.Error, ProjectReason.Of("toolbox.project.resultMissing"), resultPath) :
                        step == ProjectStepKind.Catalog ? finishing.WriteCatalog(this._project.Catalog, element, resultPath, cancellationToken) :
                        finishing.ApplyPreset(this._project.PresetName, resultPath);
                    lock (this._lock)
                    {
                        element.SetState(step, "", outcome.Status, outcome.Reason);
                        StampResult(element);
                    }
                    this._changed();
                    if (outcome.Status != ProjectStepStatus.Pending)
                        this._log(AppText.F("toolbox.project.finalStepLog", AppText.T("web.toolbox.project.stepName." + step), this.ElementLabel(element),
                            AppText.T("web.toolbox.project.status." + outcome.Status) + (outcome.Reason.IsEmpty ? "" : " · " + outcome.Reason)));
                    if (outcome.Status is not (ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings))
                        break;
                }
            }

            // La Rinomina in fondo, in una volta sola: i nomi si calcolano su tutti gli episodi del giro
            cancellationToken.ThrowIfCancellationRequested();
            List<ProjectRenameEntry> entries;
            List<ProjectElement> batch;
            lock (this._lock)
            {
                if (!steps.Contains(ProjectStepKind.Rename))
                    return;
                List<ProjectElement> elements = this._project.Elements.Where(element => element.Included && !IsExcluded(element)).ToList();
                batch = elements.Where(element => element.FindState(ProjectStepKind.Assembly, "")?.Status == ProjectStepStatus.Done &&
                    steps.TakeWhile(step => step != ProjectStepKind.Rename).All(step => element.StateOf(step, "").Status is ProjectStepStatus.Done or ProjectStepStatus.DoneWithWarnings) &&
                    element.StateOf(ProjectStepKind.Rename, "").Status is ProjectStepStatus.Pending or ProjectStepStatus.Superseded).ToList();
                if (batch.Count == 0)
                    return;
                foreach (ProjectElement element in batch)
                    this.SetRunning(element, ProjectStepKind.Rename, "");
                entries = elements.Select(element =>
                {
                    ProjectPiece result = element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Result);
                    string planned = files.Find(item => item.Element == element)?.Path ?? "";
                    return new ProjectRenameEntry(element, planned, result != null && File.Exists(result.Path) ? result.Path : "");
                }).ToList();
            }
            this._changed();

            Dictionary<ProjectElement, ProjectFinishingOutcome> outcomes = finishing.Rename(this._project.Rename, this._project.Catalog, entries, batch, cancellationToken);
            lock (this._lock)
            {
                foreach ((ProjectElement element, ProjectFinishingOutcome outcome) in outcomes)
                {
                    ProjectPiece result = element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Result);
                    if (result != null && outcome.ResultPath.Length > 0)
                        result.Path = outcome.ResultPath;
                    StampResult(element);
                    element.SetState(ProjectStepKind.Rename, "", outcome.Status, outcome.Reason);
                }
            }
            this._changed();
            this._log(AppText.Count("toolbox.project.renameLog", outcomes.Values.Count(outcome => outcome.Status == ProjectStepStatus.Done)));
            foreach ((ProjectElement element, ProjectFinishingOutcome outcome) in outcomes.Where(item => item.Value.Status is not (ProjectStepStatus.Done or ProjectStepStatus.Pending)))
                this._log(AppText.F("toolbox.project.finalStepLog", AppText.T("web.toolbox.project.stepName." + ProjectStepKind.Rename), this.ElementLabel(element),
                    AppText.T("web.toolbox.project.status." + outcome.Status) + (outcome.Reason.IsEmpty ? "" : " · " + outcome.Reason)));
            cancellationToken.ThrowIfCancellationRequested();
        }

        /// <summary>
        /// Rifiniture attive del Project, nell'ordine fisso: Catalogo, Preset, Rinomina. Da chiamare sotto il lock
        /// </summary>
        /// <returns>Passi attivi</returns>
        private List<ProjectStepKind> FinishingSteps()
        {
            List<ProjectStepKind> steps = new List<ProjectStepKind>();
            if (this._project.CatalogEnabled)
                steps.Add(ProjectStepKind.Catalog);
            if (this._project.PresetEnabled)
                steps.Add(ProjectStepKind.Preset);
            if (this._project.RenameEnabled)
                steps.Add(ProjectStepKind.Rename);
            return steps;
        }

        /// <summary>
        /// Rende da rifare Assemblaggio e rifiniture già fatti di un episodio: il file risultato va riscritto. Da chiamare sotto il lock
        /// </summary>
        /// <param name="element">Episodio</param>
        private void SupersedeResult(ProjectElement element)
        {
            this.SupersedeFrom(element, element.FindState(ProjectStepKind.Assembly, ""));
        }

        /// <summary>
        /// Rende da rifare un passo già fatto di un episodio, con i suoi pezzi e i passi a valle: traduzione, pezzi dell'input che allinea
        /// il tradotto o Assemblaggio per il Source; sincronizzazione, pezzi della Lang, Assemblaggio, rifiniture. Un'estrazione rifatta
        /// decide da sé, dal contenuto del sottotitolo, se la traduzione è da rifare. Un passo
        /// in attesa, escluso o già da rifare resta com'è; la traduzione di un lavoro già nato è fatta anche se è in attesa. Da chiamare
        /// sotto il lock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="state">Passo, null se l'episodio non l'ha</param>
        /// <returns>True se il passo è diventato da rifare</returns>
        private bool SupersedeFrom(ProjectElement element, ProjectStepState state)
        {
            if (state == null || state.Status is ProjectStepStatus.Excluded or ProjectStepStatus.Superseded || (state.Status == ProjectStepStatus.Pending &&
                !(state.Step == ProjectStepKind.Translation && this._project.Rows.Find(row => row.Id == state.RowId)?.Translation?.TaskId.Length > 0)))
                return false;
            state.Change(ProjectStepStatus.Superseded, ProjectReason.None);
            foreach (ProjectPiece piece in element.Pieces.Where(piece => state.Step switch
            {
                ProjectStepKind.Extraction => piece.Kind == ProjectPieceKind.Extracted && piece.RowId == state.RowId,
                ProjectStepKind.Translation => piece.Kind == ProjectPieceKind.Translated && piece.RowId == state.RowId,
                ProjectStepKind.Synchronization or ProjectStepKind.Pieces => piece.InputId == state.InputId && piece.Kind is ProjectPieceKind.LangMedia or ProjectPieceKind.Chapters,
                ProjectStepKind.Assembly => piece.Kind == ProjectPieceKind.Result,
                _ => false
            }))
                piece.State = ProjectPieceState.Superseded;

            this.SupersedeFrom(element, state.Step switch
            {
                ProjectStepKind.Translation when state.InputId == Project.SOURCE_INPUT_ID => element.FindState(ProjectStepKind.Assembly, ""),
                ProjectStepKind.Translation or ProjectStepKind.Synchronization => element.FindState(ProjectStepKind.Pieces, state.InputId),
                ProjectStepKind.Pieces => element.FindState(ProjectStepKind.Assembly, ""),
                _ => null
            });
            if (state.Step == ProjectStepKind.Assembly)
            {
                foreach (ProjectStepState finishing in element.States.Where(item => IsResultStep(item.Step) && item.Step != ProjectStepKind.Assembly).ToList())
                    this.SupersedeFrom(element, finishing);
            }
            return true;
        }

        /// <summary>
        /// Impronta degli ingressi di un passo di un episodio. Il file Source e l'episodio
        /// entrano in tutti i passi che ne leggono i file. Estrazione: file dell'input e traccia. Traduzione: riga, codifica e contenuto del
        /// sottotitolo estratto dell'episodio. Sincronizzazione: file e pannello della Lang, tracce scelte e loro conversione.
        /// Pezzi di una Lang: righe «traduci» che allinea e, in coda, i capitoli. Pezzi del Source: una parte per riga «converti», con
        /// tracce e conversione. Assemblaggio: file atteso con le tracce nell'ordine della tabella, nomi e flag, capitoli, ricodifica e
        /// nome del profilo. Rifiniture: interruttori, nome del preset, pila della Rinomina, titolo e abbinamento dell'episodio. Da
        /// chiamare sotto il lock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="step">Passo</param>
        /// <param name="inputId">Input del passo</param>
        /// <param name="rowId">Riga del passo</param>
        /// <returns>Impronta</returns>
        private string FingerprintOf(ProjectElement element, ProjectStepKind step, string inputId, string rowId)
        {
            ProjectResultRow row = this._project.Rows.Find(item => item.Id == rowId);
            switch (step)
            {
                case ProjectStepKind.Extraction:
                    return Fingerprint(new
                    {
                        element.SourcePath,
                        element.EpisodeId,
                        InputPath = inputId == Project.SOURCE_INPUT_ID ? element.SourcePath : element.MatchOf(inputId)?.LangPath ?? "",
                        Track = row != null ? this.TranslationTrackOf(element, row)?.Id : null
                    });
                case ProjectStepKind.Translation:
                    return row?.Translation != null ? this.TranslationFingerprint(row, element) : "";
                case ProjectStepKind.Synchronization:
                {
                    ProjectLang lang = this._project.Langs.Find(item => item.Id == inputId);
                    string langPath = element.MatchOf(inputId)?.LangPath ?? "";
                    RemuxPairTrackSelection selection = lang != null ? this.SelectionOf(element, lang, langPath) : null;
                    return Fingerprint(new
                    {
                        element.SourcePath,
                        element.EpisodeId,
                        LangPath = langPath,
                        lang?.MuxKind,
                        lang?.AudioDelay,
                        lang?.SubtitleDelay,
                        lang?.SpeedCorrectionMode,
                        lang?.ManualStretchFactor,
                        lang?.AnalysisCropSourcePx,
                        lang?.AnalysisCropLanguagePx,
                        lang?.AudioSourceFillThresholdMs,
                        lang?.AudioSourceFillLanguage,
                        lang?.AudioSourceFillStart,
                        lang?.AudioSourceFillEnd,
                        lang?.AudioSourceFillInsertSilence,
                        lang?.AudioSourceFillGainDb,
                        lang?.SubtitleCanvasRewrite,
                        LangAudio = selection?.LangAudioIds.OrderBy(id => id).Select(id => new { Id = id, Conversion = selection.LangAudioConversions.GetValueOrDefault(id) }),
                        LangSubtitles = selection?.LangSubIds.OrderBy(id => id),
                        SourceAudio = selection?.SourceAudioIds.OrderBy(id => id)
                    });
                }
                case ProjectStepKind.Pieces when inputId == Project.SOURCE_INPUT_ID || this._project.IsTracksLang(inputId):
                {
                    // Una Lang di tracce sfuse guarda anche il file abbinato, che senza righe «converti» è il suo unico ingresso
                    string inputPath = inputId == Project.SOURCE_INPUT_ID ? element.SourcePath : element.MatchOf(inputId)?.LangPath ?? "";
                    string file = inputId == Project.SOURCE_INPUT_ID ? "" : Fingerprint(inputPath);
                    IEnumerable<string> parts = this.InputTracksOf(element, inputId).GroupBy(item => item.Row).Select(group => group.Key.Id + "=" + Fingerprint(new
                    {
                        element.SourcePath,
                        element.EpisodeId,
                        Tracks = group.Select(item => item.Track.Id),
                        group.Key.Conversion
                    }) + file);
                    return string.Join(";", inputId == Project.SOURCE_INPUT_ID ? parts : parts.Append("file=" + file));
                }
                case ProjectStepKind.Pieces:
                    return Fingerprint(this.TranslationRows().Where(item => item.InputId == inputId && this.TranslationTrackOf(element, item) != null)
                        .Select(item => item.Id).OrderBy(id => id, StringComparer.Ordinal)) + (this._project.ChaptersInputId == inputId ? CHAPTERS_MARK : "");
                case ProjectStepKind.Assembly:
                {
                    ProjectExpectedFile file = ProjectExpectedFile.Build(this._project, this.Inventory).Find(item => item.Element == element);
                    return Fingerprint(new
                    {
                        file?.Path,
                        Tracks = file?.Tracks.Select(track => new
                        {
                            track.Row.Id,
                            track.Kind,
                            Track = track.Track.Id,
                            track.Row.Name,
                            track.Row.Default,
                            track.Row.Forced,
                            track.Row.Language,
                            Converted = track.Row.Conversion != null
                        }),
                        this._project.ChaptersInputId,
                        this._project.Reencode,
                        Profile = this._project.Reencode ? this._project.EncodingProfileName : ""
                    }) + string.Concat(file?.Tracks.Where(track => this._project.IsTracksLang(track.Row.InputId)).Select(track => ";" + Fingerprint(new
                    {
                        track.Row.Id,
                        // Il delay di un tradotto è quello del gruppo esterno tradotto
                        Delay = track.Row.Kind == ProjectRowKind.Translation ? this._project.Rows.Find(item => item.Id == track.Row.TranslatedRowId)?.Delay : track.Row.Delay,
                        Charset = track.Row.Kind == ProjectRowKind.Group ? track.Row.Charset : "",
                        Input = element.MatchOf(track.Row.InputId)?.LangPath
                    })) ?? Enumerable.Empty<string>());
                }
                default:
                {
                    ProjectCatalogMatch catalog = this._project.CatalogEnabled || this._project.RenameEnabled ? this._project.Catalog : null;
                    return Fingerprint(new
                    {
                        this._project.CatalogEnabled,
                        this._project.PresetEnabled,
                        this._project.RenameEnabled,
                        Preset = this._project.PresetEnabled ? this._project.PresetName : "",
                        Rename = this._project.RenameEnabled ? this._project.Rename : null,
                        Catalog = catalog != null ? new
                        {
                            catalog.Provider,
                            catalog.Language,
                            catalog.Series,
                            catalog.Movie,
                            catalog.TitleTemplate,
                            Episodes = catalog.EpisodesOf(element.Id),
                            MovieElement = catalog.MovieElementId == element.Id
                        } : null
                    });
                }
            }
        }

        /// <summary>
        /// Una riga «traduci» aspetta un lavoro nuovo quando un suo episodio ha la traduzione da rifare per ingressi cambiati
        /// </summary>
        /// <param name="row">Riga «traduci»</param>
        /// <returns>True se il lavoro attuale della riga è superato</returns>
        private bool AwaitsNewTask(ProjectResultRow row)
        {
            return this.TranslationElements(row).Exists(element => element.FindState(ProjectStepKind.Translation, row.InputId, row.Id) is
                { Status: ProjectStepStatus.Superseded } state && state.Fingerprint.Length > 0 && state.Fingerprint != this.TranslationFingerprint(row, element));
        }

        /// <summary>
        /// Impronta della traduzione di un episodio in una riga «traduci»: lingue, pannello Traduzione senza il nome del lavoro, contesto
        /// per l'AI del Project, codifica e contenuto del sottotitolo estratto dell'episodio
        /// </summary>
        /// <param name="row">Riga «traduci»</param>
        /// <param name="element">Episodio</param>
        /// <param name="extracted">False per l'impronta dell'episodio senza il sottotitolo, quella di un lavoro nato senza di lui</param>
        /// <returns>Impronta</returns>
        private string TranslationFingerprint(ProjectResultRow row, ProjectElement element, bool extracted = true)
        {
            return Fingerprint(new
            {
                row.TranslatedRowId,
                row.Language,
                row.Translation.ReviewMode,
                row.Translation.Models,
                row.Translation.ReasoningEfforts,
                row.Translation.MaxParallelFiles,
                row.Translation.GlossaryContent,
                Encoding = this.TranslationEncodingOf(row),
                Content = extracted ? element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Extracted && piece.RowId == row.Id)?.Sha256 ?? "" : "",
                this._project.AiContext
            });
        }

        /// <summary>
        /// Codifica con cui la traduzione legge il sottotitolo di una riga «traduci»: quella della riga d'origine per un sottotitolo di una
        /// Lang di tracce sfuse, UTF-8 per un sottotitolo estratto da un video
        /// </summary>
        /// <param name="row">Riga «traduci»</param>
        /// <returns>Codifica</returns>
        private string TranslationEncodingOf(ProjectResultRow row)
        {
            ProjectResultRow origin = this._project.Rows.Find(item => item.Id == row.TranslatedRowId);
            return origin != null && this._project.IsTracksLang(origin.InputId) ? origin.Charset : SubtitleTranslationDocument.DEFAULT_ENCODING;
        }

        /// <summary>
        /// Impronta di un insieme di ingressi: SHA-256 del loro JSON
        /// </summary>
        /// <typeparam name="T">Tipo degli ingressi</typeparam>
        /// <param name="inputs">Ingressi</param>
        /// <returns>Impronta esadecimale</returns>
        private static string Fingerprint<T>(T inputs)
        {
            return Convert.ToHexString(SHA256.HashData(ConfigJsonFile.Serialize(inputs)));
        }

        /// <summary>
        /// Rimette in attesa i passi rimasti in corso da un'operazione interrotta, così l'operazione che parte li rifà. Da chiamare sotto il
        /// lock
        /// </summary>
        private void ResetInterruptedSteps()
        {
            foreach (ProjectStepState state in this._project.Elements.Where(item => item.Included).SelectMany(item => item.States)
                .Where(item => item.Status == ProjectStepStatus.Running))
                state.Status = ProjectStepStatus.Pending;
        }

        /// <summary>
        /// Motivo per l'utente di un passo di un episodio fallito per un'eccezione: il messaggio degli errori di file e strumenti, un testo
        /// generico per quelli imprevisti, che vanno con lo stack nel log del server
        /// </summary>
        /// <param name="ex">Eccezione</param>
        /// <returns>Motivo</returns>
        private ProjectReason FailureReason(Exception ex)
        {
            if (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                return ex.Message;
            this._fault(ex);
            return ProjectReason.Of("toolbox.project.unexpectedError");
        }

        /// <summary>
        /// Mette in corso un passo di un episodio con l'impronta degli ingressi con cui si fa. Da chiamare sotto il lock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="step">Passo</param>
        /// <param name="inputId">Input del passo</param>
        /// <param name="rowId">Riga del passo</param>
        private void SetRunning(ProjectElement element, ProjectStepKind step, string inputId, string rowId = "")
        {
            element.SetState(step, inputId, ProjectStepStatus.Running, "", rowId);
            element.StateOf(step, inputId, rowId).Fingerprint = this.FingerprintOf(element, step, inputId, rowId);
        }

        /// <summary>
        /// True se il file di un pezzo è quello scritto: stessa dimensione e stessa data
        /// </summary>
        /// <param name="piece">Pezzo, null se manca</param>
        /// <returns>True con il file intatto</returns>
        private static bool IsIntact(ProjectPiece piece)
        {
            FileInfo file = piece != null ? new FileInfo(piece.Path) : null;
            return file != null && file.Exists && file.Length == piece.Size && new DateTimeOffset(file.LastWriteTimeUtc) == piece.ModifiedAt;
        }

        /// <summary>
        /// Riprende dimensione e data del file risultato dopo una rifinitura sul posto, così alla riapertura resta fatto. Da chiamare
        /// sotto il lock
        /// </summary>
        /// <param name="element">Episodio</param>
        private static void StampResult(ProjectElement element)
        {
            ProjectPiece result = element.Pieces.Find(piece => piece.Kind == ProjectPieceKind.Result);
            FileInfo file = result != null ? new FileInfo(result.Path) : null;
            if (file == null || !file.Exists)
                return;
            result.Size = file.Length;
            result.ModifiedAt = new DateTimeOffset(file.LastWriteTimeUtc);
        }

        /// <summary>
        /// Fine di un'operazione: salva lo stato del giro e, alla fermata o alla fine, avvisa con gli episodi fermi
        /// </summary>
        /// <param name="state">Stato del giro</param>
        /// <param name="notify">True per avvisare</param>
        private void Finish(ProjectRunState state, bool notify)
        {
            string title = "";
            List<string> items = new List<string>();
            string separator = "";
            lock (this._lock)
            {
                this._project.RunState = state;
                List<ProjectElement> stuck = this._project.Elements.Where(element => element.Included && !IsExcluded(element) && StuckState(element) != null).ToList();
                if (state == ProjectRunState.WaitingForUser)
                {
                    // Gli episodi fermi raggruppati in un avviso solo, con il motivo di ciascuno
                    List<string> parts = stuck.Select(element =>
                    {
                        ProjectStepState stuckState = StuckState(element);
                        if (stuckState.Step is ProjectStepKind.Extraction or ProjectStepKind.Translation)
                            return AppText.F("toolbox.project.waitingSubtitle", this.ElementLabel(element), this._project.Rows.Find(row => row.Id == stuckState.RowId)?.Language ?? "",
                                stuckState.Cause);
                        if (IsResultStep(stuckState.Step))
                            return AppText.F("toolbox.project.waitingStep", this.ElementLabel(element), AppText.T("web.toolbox.project.stepName." + stuckState.Step), stuckState.Cause);
                        return AppText.F(stuckState.Status == ProjectStepStatus.WaitingForUser && stuckState.Step == ProjectStepKind.Synchronization &&
                            element.MatchOf(stuckState.InputId) is { LangPath.Length: > 0 } ? "toolbox.project.waitingEditMap" : "toolbox.project.waitingReason",
                            this.ElementLabel(element), stuckState.Cause);
                    }).ToList();
                    // Dopo gli episodi fermi, una volta per riga, quello che le traduzioni aspettano: glossario, revisione, ripresa
                    parts.AddRange(this.TranslationRows().SelectMany(row => this._project.Elements.Where(element => element.Included && !IsExcluded(element))
                        .Select(element => element.FindState(ProjectStepKind.Translation, row.InputId, row.Id)).Where(item => item?.Status == ProjectStepStatus.WaitingForUser)
                        .Select(item => AppText.F("toolbox.project.waitingTranslation", row.Language, item.Cause))).Distinct());
                    // Senza episodi fermi la fermata aspetta «Prosegui» per i sincronizzati; senza sincronizzati, nomina i passi rimasti da fare
                    int analyzed = this._project.Elements.Count(element => element.States.Exists(item => item.Step == ProjectStepKind.Synchronization &&
                        item.Status == ProjectStepStatus.Analyzed));
                    if (parts.Count == 0 && analyzed == 0)
                        parts.AddRange(this._project.Elements.Where(element => element.Included && !IsExcluded(element)).Select(element => (element, state: element.States
                            .Where(item => item.Status is ProjectStepStatus.Pending or ProjectStepStatus.Running or ProjectStepStatus.Superseded).MinBy(item => item.Step)))
                            .Where(item => item.state != null).Select(item => AppText.F("toolbox.project.waitingStep", this.ElementLabel(item.element),
                                AppText.T("web.toolbox.project.stepName." + item.state.Step), AppText.T("web.toolbox.project.status." + item.state.Status))));
                    title = AppText.T("web.toolbox.project.run.WaitingForUser");
                    items = parts.Count > 0 ? parts : new List<string> { AppText.Count("toolbox.project.waitingAnalyzed", analyzed) };
                    separator = " · ";
                }
                else if (state == ProjectRunState.FinishedWithStuck)
                {
                    title = AppText.T("toolbox.project.finishedStuckTitle");
                    items = stuck.Select(this.ElementLabel).ToList();
                    separator = ", ";
                }
                else if (state == ProjectRunState.Finished)
                {
                    title = AppText.T("toolbox.project.finishedTitle");
                    items.Add(AppText.F("toolbox.project.finished", this._project.Elements.Count(element => element.Included && !IsExcluded(element)),
                        this._project.Elements.Count(element => element.Included && IsExcluded(element))));
                }
            }
            this._changed();
            if (!notify || title.Length == 0)
                return;
            ProjectRunNotice notice = new ProjectRunNotice(state, title, items, separator);
            this._log(title + (notice.Detail.Length > 0 ? ": " + notice.Detail : ""));
            this.Notice?.Invoke(notice);
        }

        /// <summary>
        /// Salva la fase del giro
        /// </summary>
        /// <param name="phase">Fase</param>
        private void SavePhase(ProjectRunPhase phase)
        {
            lock (this._lock)
            {
                this._project.RunPhase = phase;
            }
            this._changed();
        }

        /// <summary>
        /// Episodi inclusi e non esclusi con il file di una Lang, in uno degli stati della sincronizzazione dati
        /// </summary>
        /// <param name="lang">Lang</param>
        /// <param name="statuses">Stati</param>
        /// <returns>Episodi nell'ordine dell'elenco</returns>
        private List<ProjectElement> ElementsIn(ProjectLang lang, params ProjectStepStatus[] statuses)
        {
            lock (this._lock)
            {
                return this._project.Elements.Where(element => element.Included && !IsExcluded(element) && element.MatchOf(lang.Id) is { LangPath.Length: > 0 } &&
                    element.States.Exists(state => state.Step == ProjectStepKind.Synchronization && state.InputId == lang.Id && statuses.Contains(state.Status))).ToList();
            }
        }

        /// <summary>
        /// Lavoro a mano di una Lang dell'episodio, creato se manca; da chiamare sotto il lock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <returns>Lavoro a mano</returns>
        private static ProjectRemuxWork WorkOf(ProjectElement element, string langId)
        {
            ProjectRemuxWork work = element.ManualWork.Find(item => item.LangId == langId);
            if (work == null)
            {
                work = new ProjectRemuxWork { LangId = langId };
                element.ManualWork.Add(work);
            }
            return work;
        }

        /// <summary>
        /// Registra un pezzo scritto, con dimensione e data per riconoscerlo alla riapertura; un file non scritto non è un pezzo. Da
        /// chiamare sotto il lock
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="kind">Tipo di pezzo</param>
        /// <param name="inputId">Input</param>
        /// <param name="rowId">Riga, vuota per i pezzi di una Lang intera</param>
        /// <param name="path">File</param>
        /// <returns>Pezzo registrato, null per un file non scritto</returns>
        private static ProjectPiece AddPiece(ProjectElement element, ProjectPieceKind kind, string inputId, string rowId, string path)
        {
            FileInfo file = new FileInfo(path);
            if (!file.Exists)
                return null;
            ProjectPiece piece = new ProjectPiece
            {
                Kind = kind,
                InputId = inputId,
                RowId = rowId,
                Path = path,
                Size = file.Length,
                ModifiedAt = new DateTimeOffset(file.LastWriteTimeUtc),
                State = ProjectPieceState.Valid
            };
            element.Pieces.Add(piece);
            return piece;
        }

        /// <summary>
        /// Svuota la cartella dei pezzi di un input, creandola se manca
        /// </summary>
        /// <param name="folder">Cartella</param>
        private static void ResetFolder(string folder)
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
        }

        /// <summary>
        /// Chiave di un record
        /// </summary>
        /// <param name="elementId">Episodio</param>
        /// <param name="langId">Lang</param>
        /// <returns>Chiave</returns>
        private static string RecordKey(string elementId, string langId)
        {
            return elementId + "/" + langId;
        }

        #endregion
    }
}
