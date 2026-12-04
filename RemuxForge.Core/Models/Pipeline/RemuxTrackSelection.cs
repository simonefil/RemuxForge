using RemuxForge.Core.Audio;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;

namespace RemuxForge.Core.Models
{
    /// <summary>Input esplicito del lavoro; null significa regole legacy, non una selezione vuota.</summary>
    public sealed class RemuxTrackSelection
    {
        public List<RemuxPairTrackSelection> Pairs { get; set; } = new List<RemuxPairTrackSelection>();

        public RemuxTrackSelection Clone()
        {
            return new RemuxTrackSelection { Pairs = this.Pairs.Select(pair => pair.Clone()).ToList() };
        }
    }

    /// <summary>Quattro insiemi ID riferiti a una coppia concreta, indipendenti dai risultati.</summary>
    public sealed class RemuxPairTrackSelection
    {
        public string SourceFilePath { get; set; } = "";
        public string LangFilePath { get; set; } = "";
        public HashSet<int> SourceAudioIds { get; set; } = new HashSet<int>();
        public HashSet<int> SourceSubIds { get; set; } = new HashSet<int>();
        public HashSet<int> LangAudioIds { get; set; } = new HashSet<int>();
        public HashSet<int> LangSubIds { get; set; } = new HashSet<int>();
        /// <summary>Conversione di ogni traccia audio Lang, per ID: una traccia senza voce resta com'è. Null: la conversione delle opzioni vale per tutte</summary>
        public Dictionary<int, AudioConversion> LangAudioConversions { get; set; }
        /// <summary>True se la coppia riceve sottotitoli esterni da allineare, come i tradotti di un Project: la coppia si elabora anche senza tracce Lang</summary>
        public bool HasExternalSubtitles { get; set; }
        /// <summary>True se la coppia dà i capitoli allineati, come la Lang della riga Capitoli di un Project: la coppia si elabora anche senza tracce Lang</summary>
        public bool HasLangChapters { get; set; }
        public string PairKey => CreatePairKey(this.SourceFilePath, this.LangFilePath);
        public bool HasLangTracks => this.LangAudioIds.Count > 0 || this.LangSubIds.Count > 0;
        /// <summary>True se la coppia ha qualcosa da elaborare: tracce Lang, sottotitoli esterni o capitoli</summary>
        public bool IsProcessable => this.HasLangTracks || this.HasExternalSubtitles || this.HasLangChapters;

        public static string CreatePairKey(string source, string lang)
        {
            string sourcePath = Path.GetFullPath(source);
            string langPath = Path.GetFullPath(lang);
            return sourcePath.Length.ToString(CultureInfo.InvariantCulture) + ":" + sourcePath +
                langPath.Length.ToString(CultureInfo.InvariantCulture) + ":" + langPath;
        }

        public RemuxPairTrackSelection Clone()
        {
            return new RemuxPairTrackSelection
            {
                SourceFilePath = this.SourceFilePath, LangFilePath = this.LangFilePath,
                SourceAudioIds = new HashSet<int>(this.SourceAudioIds), SourceSubIds = new HashSet<int>(this.SourceSubIds),
                LangAudioIds = new HashSet<int>(this.LangAudioIds), LangSubIds = new HashSet<int>(this.LangSubIds),
                LangAudioConversions = this.LangAudioConversions != null ? new Dictionary<int, AudioConversion>(this.LangAudioConversions) : null,
                HasExternalSubtitles = this.HasExternalSubtitles,
                HasLangChapters = this.HasLangChapters
            };
        }
    }
}
