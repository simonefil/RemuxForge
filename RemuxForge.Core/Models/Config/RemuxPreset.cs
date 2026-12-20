using System.Collections.Generic;

namespace RemuxForge.Core.Models
{
    /// <summary>Tipo di sincronizzazione: Mux semplice o sincronizzazione automatica. I preset salvano il numero: il 1 era FrameSync</summary>
    public enum RemuxMuxKind { Simple = 0, DeepAnalysis = 2 }

    /// <summary>Whitelist riutilizzabile. Non contiene Options, percorsi, strumenti, record, ID traccia o la sovrascrittura del sorgente.</summary>
    public sealed class RemuxPreset
    {
        public string Name { get; set; } = "";
        public RemuxMuxKind MuxKind { get; set; }
        public bool Recursive { get; set; } = true;
        public string MatchPattern { get; set; } = @"S(\d+)E(\d+)";
        public List<string> TargetLanguage { get; set; } = new List<string>();
        public List<string> AudioCodec { get; set; } = new List<string>();
        public List<string> KeepSourceAudioLangs { get; set; } = new List<string>();
        public List<string> KeepSourceAudioCodec { get; set; } = new List<string>();
        public List<string> KeepSourceSubtitleLangs { get; set; } = new List<string>();
        public bool SubOnly { get; set; }
        public bool AudioOnly { get; set; }
        public bool ConstantDelayFirst { get; set; } = true;
        public string SpeedCorrectionMode { get; set; } = Options.SPEED_CORRECTION_OFF;
        public string ManualStretchFactor { get; set; } = "";
        public int AudioDelay { get; set; }
        public int SubtitleDelay { get; set; }
        public string AnalysisCropSourcePx { get; set; } = "";
        public string AnalysisCropLanguagePx { get; set; } = "";
        public bool SubtitleCanvasRewrite { get; set; }
        public bool CopyLangChapters { get; set; }
        public string AudioFormat { get; set; } = "";
        public string AudioProcessingScope { get; set; } = "disabled";
        public bool AudioDownsample24To16 { get; set; }
        public bool AudioPeakNormalize { get; set; }
        public double AudioPeakTargetDb { get; set; } = -1;
        public bool AudioFixedGain { get; set; }
        public double AudioFixedGainDb { get; set; }
        public int AudioSourceFillThresholdMs { get; set; }
        public string AudioSourceFillLanguage { get; set; } = "";
        public bool AudioSourceFillStart { get; set; }
        public bool AudioSourceFillEnd { get; set; }
        public bool AudioSourceFillInsertSilence { get; set; }
        public double AudioSourceFillGainDb { get; set; }
        public string EncodingProfileName { get; set; } = "";

        public RemuxPreset Clone()
        {
            RemuxPreset copy = (RemuxPreset)this.MemberwiseClone();
            copy.TargetLanguage = new List<string>(this.TargetLanguage ?? new List<string>());
            copy.AudioCodec = new List<string>(this.AudioCodec ?? new List<string>());
            copy.KeepSourceAudioLangs = new List<string>(this.KeepSourceAudioLangs ?? new List<string>());
            copy.KeepSourceAudioCodec = new List<string>(this.KeepSourceAudioCodec ?? new List<string>());
            copy.KeepSourceSubtitleLangs = new List<string>(this.KeepSourceSubtitleLangs ?? new List<string>());
            return copy;
        }
    }
}
