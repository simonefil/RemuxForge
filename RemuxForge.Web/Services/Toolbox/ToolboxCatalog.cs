using Microsoft.Extensions.DependencyInjection;
using RemuxForge.Core.Models;
using RemuxForge.Web.Components.Toolbox.AddTracks;
using RemuxForge.Web.Components.Toolbox.Projects;
using RemuxForge.Web.Components.Toolbox.Rename;
using RemuxForge.Web.Components.Toolbox.SubtitleTranslation;
using RemuxForge.Web.Components.Toolbox.TrackExtraction;
using RemuxForge.Web.Components.Toolbox.VideoToMkv;
using System;
using System.Collections.Generic;

namespace RemuxForge.Web.Services.Toolbox
{
    /// <summary>
    /// Elenco ordinato delle card della home e accesso ai loro orchestratori
    /// </summary>
    public sealed class ToolboxCatalog
    {
        #region Costanti

        /// <summary>
        /// Identificativo della card Project, a cui tornano le card aperte da un Project
        /// </summary>
        public const string PROJECT_CARD_ID = "project";

        /// <summary>
        /// Identificativo della card Rinomina, che il Project apre per la sua rinomina
        /// </summary>
        public const string RENAME_CARD_ID = "rename";

        /// <summary>
        /// Identificativo della card Estrazione, che il Project apre per l'estrazione di una corsia
        /// </summary>
        public const string TRACK_EXTRACTION_CARD_ID = "track-extraction";

        /// <summary>
        /// Identificativo della card Traduzione, che il Project apre per la traduzione di una corsia
        /// </summary>
        public const string SUBTITLE_TRANSLATION_CARD_ID = "subtitle-translation";

        #endregion

        #region Variabili di classe

        /// <summary>
        /// Provider da cui si risolvono gli orchestratori singleton
        /// </summary>
        private readonly IServiceProvider _services;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="services">Provider dei servizi applicativi</param>
        public ToolboxCatalog(IServiceProvider services)
        {
            this._services = services;
            this.Cards = new List<ToolboxCard>
            {
                new ToolboxCard(Options.MODE_REMUX, "web.toolbox.cards.remux.title", "web.toolbox.cards.remux.description", "movie", typeof(MergeOrchestrator), null, "web.progress.episode"),
                new ToolboxCard(Options.MODE_SPLIT, "web.toolbox.cards.split.title", "web.toolbox.cards.split.description", "content_cut", typeof(SplitOrchestrator), null, "web.progress.episode"),
                new ToolboxCard(Options.MODE_METADATA, "web.toolbox.cards.metadata.title", "web.toolbox.cards.metadata.description", "tune", typeof(MetadataOrchestrator), null, "web.progress.episode", "web.toolbox.home.tagAi"),
                new ToolboxCard("video-to-mkv", "web.toolbox.cards.videoToMkv.title", "web.toolbox.cards.videoToMkv.description", "video_file", typeof(VideoToMkvOrchestrator), typeof(VideoToMkvPage), "web.progress.file"),
                new ToolboxCard(TRACK_EXTRACTION_CARD_ID, "web.toolbox.cards.trackExtraction.title", "web.toolbox.cards.trackExtraction.description", "call_split", typeof(TrackExtractionOrchestrator), typeof(TrackExtractionPage), "web.progress.file"),
                new ToolboxCard("add-tracks", "web.toolbox.cards.addTracks.title", "web.toolbox.cards.addTracks.description", "playlist_add", typeof(AddTracksOrchestrator), typeof(AddTracksPage), "web.progress.file"),
                new ToolboxCard(RENAME_CARD_ID, "web.toolbox.cards.rename.title", "web.toolbox.cards.rename.description", "drive_file_rename_outline", typeof(RenameOrchestrator), typeof(RenamePage), "web.progress.file"),
                new ToolboxCard(SUBTITLE_TRANSLATION_CARD_ID, "web.toolbox.cards.subtitleTranslation.title", "web.toolbox.cards.subtitleTranslation.description", "translate", typeof(SubtitleTranslationOrchestrator), typeof(SubtitleTranslationPage), "web.progress.episode", "web.toolbox.home.tagAi", "web.toolbox.home.tagBeta"),
                new ToolboxCard(PROJECT_CARD_ID, "web.toolbox.cards.project.title", "web.toolbox.cards.project.description", "account_tree", typeof(ProjectOrchestrator), typeof(ProjectPage), "web.progress.episode")
            };
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Cerca una card per identificativo
        /// </summary>
        /// <param name="id">Identificativo della card</param>
        /// <returns>Card trovata, null se l'identificativo è vuoto o ignoto</returns>
        public ToolboxCard Find(string id)
        {
            foreach (ToolboxCard card in this.Cards)
            {
                if (string.Equals(card.Id, id, StringComparison.Ordinal))
                    return card;
            }

            return null;
        }

        /// <summary>
        /// Restituisce l'orchestratore di una card
        /// </summary>
        /// <param name="card">Card richiesta</param>
        /// <returns>Orchestratore singleton della card</returns>
        public MediaOrchestratorBase GetOrchestrator(ToolboxCard card)
        {
            return (MediaOrchestratorBase)this._services.GetRequiredService(card.OrchestratorType);
        }

        /// <summary>
        /// Verifica se una card sta eseguendo un'operazione
        /// </summary>
        /// <returns>True se almeno un orchestratore è occupato</returns>
        public bool IsAnyBusy()
        {
            foreach (ToolboxCard card in this.Cards)
            {
                if (this.GetOrchestrator(card).IsBusy)
                    return true;
            }

            return false;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Card nell'ordine della home
        /// </summary>
        public IReadOnlyList<ToolboxCard> Cards { get; }

        #endregion
    }
}
