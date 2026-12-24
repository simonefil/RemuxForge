using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Models;
using System;

namespace RemuxForge.Core.MediaCatalog
{
    /// <summary>
    /// Impostazioni dei cataloghi media: file privato nella cartella di configurazione, tenuto in memoria dopo la prima lettura
    /// </summary>
    public class MediaCatalogSettingsService : PrivateSettingsService<MediaCatalogSettings>
    {
        #region Costanti

        /// <summary>
        /// Nome del file delle impostazioni
        /// </summary>
        public const string FILE_NAME = "media-catalog-settings.json";

        /// <summary>
        /// Lingua usata quando né il file né la lingua dell'interfaccia ne danno una valida
        /// </summary>
        private const string FALLBACK_LANGUAGE = "eng";

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="configFolder">Cartella configurazione RemuxForge</param>
        public MediaCatalogSettingsService(string configFolder) : base(configFolder, FILE_NAME, "mediaCatalog.settingsLoadError")
        {
        }

        #endregion

        #region Metodi protetti

        /// <summary>
        /// Ripulisce le credenziali e completa la lingua di default
        /// </summary>
        /// <param name="settings">Impostazioni da normalizzare</param>
        /// <returns>Le stesse impostazioni</returns>
        protected override MediaCatalogSettings Normalize(MediaCatalogSettings settings)
        {
            string language;

            settings.TvdbApiKey = settings.TvdbApiKey != null ? settings.TvdbApiKey.Trim() : "";
            settings.TmdbCredential = settings.TmdbCredential != null ? settings.TmdbCredential.Trim() : "";
            if (!Enum.IsDefined(settings.TvdbMode))
                settings.TvdbMode = TvdbAccessMode.Api;

            // Senza una scelta salvata si propone la lingua dell'interfaccia
            language = LanguageValidator.NormalizeToIso6392(settings.DefaultLanguage);
            if (language.Length == 0)
                language = LanguageValidator.NormalizeToIso6392(AppSettingsService.Instance.Settings.Ui.Language);

            settings.DefaultLanguage = language.Length > 0 ? language : FALLBACK_LANGUAGE;
            return settings;
        }

        #endregion
    }
}
