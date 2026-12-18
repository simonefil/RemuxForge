using System.Text.Json;
using RemuxForge.Core.Media.Mkv;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using RemuxForge.Web.Services;

MkvToolsService service = new MkvToolsService("mkvmerge");
Options options = new Options { PreferEnglishSourceAudio = true };
FileProcessingRecord fileRecord = new FileProcessingRecord();
int passed = 0;

TrackInfo Audio(int id, string language, bool isDefault = false) =>
    new TrackInfo { Id = id, Type = "audio", Language = language, DefaultTrack = isDefault };

void Check(string name, bool condition)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
    passed++;
}

void CheckSelection(string name, List<TrackInfo> tracks, params int[] expected)
{
    ResolvedRemuxTracks resolved = PipelineTrackSelectionResolver.Resolve(fileRecord, options, tracks,
        new List<TrackInfo>(), service, null, null);
    Check(name, resolved.FilterSourceAudio && resolved.SourceAudioIds.SequenceEqual(expected));
}

CheckSelection("default English beats earlier English", new() { Audio(8, "eng"), Audio(3, "eng", true), Audio(4, "spa", true) }, 3);
CheckSelection("English beats non-English default", new() { Audio(1, "spa", true), Audio(2, "eng"), Audio(3, "eng") }, 2);
CheckSelection("first English follows container order, not ID", new() { Audio(9, "eng"), Audio(2, "eng") }, 9);
CheckSelection("default fallback without English", new() { Audio(1, "fra"), Audio(2, "spa", true) }, 2);
CheckSelection("first audio fallback without default or English", new() { Audio(9, "fra"), Audio(2, "spa") }, 9);
CheckSelection("first default wins when several defaults exist", new() { Audio(9, "spa", true), Audio(2, "fra", true) }, 9);
CheckSelection("IETF English is recognized", new() { Audio(1, "spa", true), new TrackInfo { Id = 2, Type = "audio", Language = "und", LanguageIetf = "en-US" } }, 2);
CheckSelection("non-audio tracks do not participate", new() { new TrackInfo { Id = 0, Type = "video", Language = "eng", DefaultTrack = true }, Audio(1, "spa") }, 1);
CheckSelection("no source audio stays empty", new() { new TrackInfo { Id = 0, Type = "video" } });
options.KeepSourceAudioLangs.Add("spa");
options.KeepSourceAudioCodec.Add("flac");
CheckSelection("preferred selection replaces language and codec filters", new() { Audio(1, "spa", true), Audio(2, "eng") }, 2);

options = new Options();
ResolvedRemuxTracks legacy = PipelineTrackSelectionResolver.Resolve(fileRecord, options,
    new() { Audio(1, "eng"), Audio(2, "eng"), Audio(3, "spa") }, new(), service, null, null);
Check("disabled rule preserves all source audio", !legacy.FilterSourceAudio && legacy.SourceAudioIds.SequenceEqual(new[] { 1, 2, 3 }));
options.KeepSourceAudioLangs.Add("eng");
CheckSelection("disabled rule preserves existing language filtering", new() { Audio(1, "eng"), Audio(2, "eng"), Audio(3, "spa") }, 1, 2);

options.PreferEnglishSourceAudio = true;
fileRecord.SourceFilePath = Path.GetFullPath("source.mkv");
fileRecord.LangFilePath = Path.GetFullPath("language.mkv");
fileRecord.ExplicitTrackSelection = new RemuxPairTrackSelection
{
    SourceFilePath = fileRecord.SourceFilePath,
    LangFilePath = fileRecord.LangFilePath,
    SourceAudioIds = new HashSet<int> { 1, 3 }
};
CheckSelection("manual selection takes precedence", new() { Audio(1, "spa"), Audio(2, "eng", true), Audio(3, "fra") }, 1, 3);
fileRecord.ExplicitTrackSelection.SourceAudioIds.Clear();
CheckSelection("empty manual selection is respected", new() { Audio(2, "eng", true) });

Options parsed = Options.Parse(new[] { "--mode", "remux", "--prefer-english-source-audio" });
Check("CLI accepts the flag", parsed.PreferEnglishSourceAudio && string.IsNullOrEmpty(parsed.ErrorMessage));
RemuxPreset preset = RemuxPresetUiHelper.Capture(options, RemuxMuxKind.DelayCorrection, "English preferred");
RemuxPreset restoredPreset = JsonSerializer.Deserialize<RemuxPreset>(JsonSerializer.Serialize(preset));
Check("preset JSON round-trip preserves rule", RemuxPresetUiHelper.Restore(restoredPreset).PreferEnglishSourceAudio);
Check("option clone preserves rule", RemuxPresetUiHelper.CloneOptions(options, RemuxMuxKind.DelayCorrection).PreferEnglishSourceAudio);
Check("old preset keeps rule disabled", !RemuxPresetUiHelper.Restore(JsonSerializer.Deserialize<RemuxPreset>("{} ")).PreferEnglishSourceAudio);
RemuxConfigurationDraft draft = new RemuxConfigurationDraft(new Options(), RemuxMuxKind.Simple, "");
draft.Options.PreferEnglishSourceAudio = true;
draft.SetAdvanced(true);
Check("switching to Advanced clears rule", !draft.Options.PreferEnglishSourceAudio);
Console.WriteLine($"{passed} checks passed.");