using RemuxForge.Core.Toolbox.SubtitleTranslation;
using System.Collections.Generic;
using System.Threading;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Lavori di traduzione che il giro del Project crea e porta avanti, uno per riga «traduci»
    /// </summary>
    public interface IProjectTranslator
    {
        /// <summary>
        /// Crea il lavoro di una riga con i sottotitoli estratti, con il Project come proprietario, e lo apre
        /// </summary>
        /// <param name="project">Project proprietario</param>
        /// <param name="settings">Impostazione del lavoro: nome, lingue, contesto e pannello Traduzione della riga</param>
        /// <param name="files">Sottotitoli estratti da tradurre</param>
        /// <param name="error">Motivo per cui il lavoro non nasce</param>
        /// <returns>Identificativo del lavoro, vuoto se non è nato</returns>
        string CreateTask(Project project, TranslationTaskSettings settings, List<string> files, out string error);

        /// <summary>
        /// Fa l'analisi del lavoro, se manca o si è fermata, e la aspetta; con l'approvazione automatica approva il glossario proposto
        /// </summary>
        /// <param name="taskId">Lavoro</param>
        /// <param name="approveGlossary">True per approvare da sé il glossario proposto</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        /// <returns>Motivo per cui l'analisi o l'approvazione non partono, vuoto se partite o non necessarie</returns>
        string Analyze(string taskId, bool approveGlossary, CancellationToken cancellationToken);

        /// <summary>
        /// Con il glossario approvato avvia o riprende la traduzione e la aspetta; con la chiusura automatica approva la revisione se
        /// non restano battute non tradotte; a revisione approvata scrive i tradotti accanto ai sottotitoli estratti
        /// </summary>
        /// <param name="taskId">Lavoro</param>
        /// <param name="closeReview">True per chiudere da sé la revisione senza battute non tradotte</param>
        /// <param name="missing">Sottotitoli estratti il cui tradotto manca nella cartella di lavoro: si riscrivono</param>
        /// <param name="refusal">Motivo per cui la traduzione non parte, vuoto se partita o non necessaria</param>
        /// <param name="cancellationToken">Stop dell'utente</param>
        /// <returns>Tradotti scritti</returns>
        List<ProjectTranslatedFile> Translate(string taskId, bool closeReview, List<string> missing, out string refusal, CancellationToken cancellationToken);

        /// <summary>
        /// Stato del lavoro per ogni sottotitolo estratto che contiene
        /// </summary>
        /// <param name="taskId">Lavoro</param>
        /// <returns>Stato, null se il lavoro non si apre</returns>
        ProjectTranslationStatus StatusOf(string taskId);

        /// <summary>
        /// Elimina i lavori del Project che le sue righe non usano più; un lavoro che la card Traduzione tiene occupato resta, e si elimina
        /// alla volta successiva
        /// </summary>
        /// <param name="projectId">Project proprietario</param>
        /// <param name="used">Lavori che le righe del Project usano</param>
        /// <returns>True se non resta nessun lavoro del Project fuori da quelli usati</returns>
        bool DeleteUnusedTasks(string projectId, HashSet<string> used);
    }

    /// <summary>
    /// Tradotto scritto da un lavoro di traduzione
    /// </summary>
    public sealed class ProjectTranslatedFile
    {
        #region Proprietà

        /// <summary>
        /// Sottotitolo estratto di partenza
        /// </summary>
        public string SourcePath { get; set; } = "";

        /// <summary>
        /// Tradotto scritto
        /// </summary>
        public string OutputPath { get; set; } = "";

        /// <summary>
        /// Codifica del tradotto
        /// </summary>
        public string Encoding { get; set; } = "";

        #endregion
    }

    /// <summary>
    /// Stato di un lavoro di traduzione per il giro del Project
    /// </summary>
    public sealed class ProjectTranslationStatus
    {
        #region Proprietà

        /// <summary>
        /// True con il glossario proposto da approvare
        /// </summary>
        public bool GlossaryPending { get; set; }

        /// <summary>
        /// Stato e motivo di ogni sottotitolo estratto del lavoro, per percorso
        /// </summary>
        public Dictionary<string, (ProjectStepStatus Status, ProjectReason Reason)> Files { get; set; } = new Dictionary<string, (ProjectStepStatus, ProjectReason)>();

        #endregion
    }
}
