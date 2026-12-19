using RemuxForge.Core.Configuration;
using RemuxForge.Core.Localization;
using RemuxForge.Core.Media.Mkv;
using RemuxForge.Core.Models;
using RemuxForge.Core.Media;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace RemuxForge.Core.Pipeline
{
    /// <summary>Scanner e inventario isolati per richiesta; nessuna pipeline attiva o impostazione globale viene mutata.</summary>
    public sealed class RemuxConfigurationPreviewService
    {
        private readonly string _mkvMergePath;
        public RemuxConfigurationPreviewService(string mkvMergePath) { this._mkvMergePath = mkvMergePath; }

        public Task<RemuxPreviewSnapshot> PreviewAsync(RemuxPreviewRequest request,
            IProgress<RemuxPreviewProgress> progress = null, CancellationToken cancellationToken = default)
        {
            return Task.Run(() => this.Preview(request, progress, cancellationToken), cancellationToken);
        }

        private RemuxPreviewSnapshot Preview(RemuxPreviewRequest request, IProgress<RemuxPreviewProgress> progress, CancellationToken cancellation)
        {
            List<RemuxPreviewError> errors = new List<RemuxPreviewError>();
            List<RemuxPreviewPair> pairs = new List<RemuxPreviewPair>();
            List<RemuxTrackGroup> groups = new List<RemuxTrackGroup>();
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if ((!File.Exists(request.SourcePath) && !Directory.Exists(request.SourcePath)) ||
                    (!File.Exists(request.LangPath) && !Directory.Exists(request.LangPath)))
                    throw new ArgumentException(AppText.T("remuxConfiguration.inputPathsUnavailable"));
                if (File.Exists(request.SourcePath) != File.Exists(request.LangPath))
                    throw new ArgumentException(AppText.T("remuxConfiguration.inputPairType"));
                if (File.Exists(request.SourcePath) && new[] { request.SourcePath, request.LangPath }.Any(file => !MediaContainerFormats.IsSupported(file)))
                    throw new ArgumentException(AppText.T("remuxConfiguration.inputExtensionNotAllowed"));
                if (!File.Exists(request.SourcePath)) _ = new Regex(request.MatchPattern);
                Options scanOptions = new Options(false)
                {
                    SourceFolder = Path.GetFullPath(request.SourcePath), LanguageFolder = Path.GetFullPath(request.LangPath),
                    MatchPattern = request.MatchPattern, Recursive = request.Recursive,
                    ExplicitPairs = request.Pairs?.Select(pair => pair.Clone()).ToList()
                };
                PipelineFileScanner scanner = new PipelineFileScanner((section, level, text) => { });
                foreach (FileProcessingRecord record in scanner.Scan(scanOptions, true, cancellation))
                {
                    pairs.Add(new RemuxPreviewPair(string.IsNullOrEmpty(record.LangFilePath) ? record.SourceFilePath :
                        RemuxPairTrackSelection.CreatePairKey(record.SourceFilePath, record.LangFilePath),
                        record.SourceFilePath, record.LangFilePath, record.EpisodeId, record.SkipReason));
                }
                cancellation.ThrowIfCancellationRequested();
                string[] files = pairs.Where(pair => pair.IsMatched).SelectMany(pair => new[] { pair.SourceFilePath, pair.LangFilePath })
                    .Distinct(StringComparer.Ordinal).ToArray();
                Dictionary<string, MkvFileInfo> cache = this.ReadTracks(files, errors, progress, cancellation);
                cancellation.ThrowIfCancellationRequested();
                // Non pubblicare coperture parziali come inventario definitivo.
                if (errors.Count == 0)
                {
                    List<RemuxTrackMember> members = new List<RemuxTrackMember>();
                    foreach (RemuxPreviewPair pair in pairs.Where(pair => pair.IsMatched))
                    {
                        members.AddRange(cache[pair.SourceFilePath].Tracks.Select(track => new RemuxTrackMember(pair.PairKey, RemuxTrackSide.Source, track)));
                        members.AddRange(cache[pair.LangFilePath].Tracks.Select(track => new RemuxTrackMember(pair.PairKey, RemuxTrackSide.Lang, track)));
                    }
                    groups.AddRange(BuildGroups(members, pairs.Count(pair => pair.IsMatched)));
                }
                cancellation.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errors.Add(new RemuxPreviewError("", ex.Message)); }
            return new RemuxPreviewSnapshot(pairs.AsReadOnly(), groups.AsReadOnly(), errors.AsReadOnly());
        }

        /// <summary>Chiave del gruppo di una traccia: lato, tipo, lingua, codec, canali, flag e, se richiesto, nome.</summary>
        public static string CreateGroupKey(RemuxTrackSide side, TrackInfo track, bool includeTitle = true)
        {
            string type = (track.Type ?? "").Trim().ToUpperInvariant();
            string language = CanonicalLanguage(track.Language);
            string title = includeTitle ? Regex.Replace((track.Name ?? "").Normalize(NormalizationForm.FormC).Trim(), @"\s+", " ").ToUpperInvariant() : "";
            string[] values = { side.ToString(), type, language.ToUpperInvariant(), (track.Codec ?? "").Trim().ToUpperInvariant(),
                type == "AUDIO" ? track.Channels.ToString(CultureInfo.InvariantCulture) : "",
                track.DefaultTrack ? "1" : "0", track.ForcedTrack ? "1" : "0", title };
            return string.Concat(values.Select(value => value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value));
        }

        private static string CanonicalLanguage(string language)
        {
            string value = string.IsNullOrWhiteSpace(language) ? "und" : language.Trim();
            return LanguageValidator.TryNormalizeToIso6392(value, out string normalized) ? normalized : value;
        }

        /// <summary>Legge in isolamento le tracce dei file, uno per volta con l'avanzamento; un file che non si legge finisce negli
        /// errori e resta fuori dal risultato.</summary>
        public Dictionary<string, MkvFileInfo> ReadTracks(IReadOnlyList<string> files, List<RemuxPreviewError> errors,
            IProgress<RemuxPreviewProgress> progress, CancellationToken cancellation)
        {
            Dictionary<string, MkvFileInfo> cache = new Dictionary<string, MkvFileInfo>(StringComparer.Ordinal);
            MkvToolsService tools = new MkvToolsService(this._mkvMergePath);
            progress?.Report(new RemuxPreviewProgress(0, files.Count));
            for (int index = 0; index < files.Count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                string message = "";
                MkvFileInfo info = tools.GetFileInfoIsolated(files[index], 30000, cancellation, text => message = text);
                if (info == null) errors.Add(new RemuxPreviewError(files[index], string.IsNullOrEmpty(message) ? AppText.T("remuxConfiguration.tracksReadFailed") : message));
                else cache[files[index]] = info;
                progress?.Report(new RemuxPreviewProgress(index + 1, files.Count));
            }
            return cache;
        }

        /// <summary>Gruppi delle tracce audio e sottotitoli con la chiave di CreateGroupKey; la copertura di un gruppo si conta sulle
        /// chiavi distinte dei suoi membri. Senza il nome nella chiave, tracce uguali con nomi diversi stanno nello stesso gruppo.</summary>
        public static IEnumerable<RemuxTrackGroup> BuildGroups(IReadOnlyList<RemuxTrackMember> members, int totalPairs, bool includeTitle = true)
        {
            foreach (var group in members.Where(member => string.Equals(member.Track.Type, "audio", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(member.Track.Type, "subtitles", StringComparison.OrdinalIgnoreCase))
                .GroupBy(member => CreateGroupKey(member.Side, member.Track, includeTitle), StringComparer.Ordinal))
            {
                RemuxTrackMember first = group.First();
                TrackInfo track = first.Track;
                yield return new RemuxTrackGroup(group.Key, first.Side, track.Type, CanonicalLanguage(track.Language), track.Codec,
                    string.Equals(track.Type, "audio", StringComparison.OrdinalIgnoreCase) ? track.Channels : 0,
                    track.DefaultTrack, track.ForcedTrack, track.Name, group.ToList().AsReadOnly(), totalPairs);
            }
        }

        /// <summary>Valida tutte le coppie e gli ID rispetto allo snapshot corrente, prima di applicare il lavoro.</summary>
        public static OptionsValidationResult ValidateSelection(RemuxPreviewSnapshot snapshot, RemuxTrackSelection selection)
        {
            OptionsValidationResult result = new OptionsValidationResult();
            if (snapshot == null || !snapshot.InventoryComplete || selection?.Pairs == null)
            {
                result.AddError(AppText.T("remuxConfiguration.selectionInventoryUnavailable"));
                return result;
            }
            string[] matched = snapshot.Pairs.Where(pair => pair.IsMatched).Select(pair => pair.PairKey).ToArray();
            if (selection.Pairs.Any(pair => pair == null || pair.SourceAudioIds == null || pair.SourceSubIds == null || pair.LangAudioIds == null || pair.LangSubIds == null))
            {
                result.AddError(AppText.T("remuxConfiguration.selectionIncomplete"));
                return result;
            }
            try
            {
                if (selection.Pairs.Count != matched.Length || selection.Pairs.Select(pair => pair.PairKey).Distinct().Count() != matched.Length ||
                    !new HashSet<string>(matched, StringComparer.Ordinal).SetEquals(selection.Pairs.Select(pair => pair.PairKey)))
                {
                    result.AddError(AppText.T("remuxConfiguration.selectionPairMismatch"));
                    return result;
                }
                foreach (RemuxPairTrackSelection pair in selection.Pairs)
                {
                    foreach (var part in new[] { (RemuxTrackSide.Source, "audio", pair.SourceAudioIds), (RemuxTrackSide.Source, "subtitles", pair.SourceSubIds),
                        (RemuxTrackSide.Lang, "audio", pair.LangAudioIds), (RemuxTrackSide.Lang, "subtitles", pair.LangSubIds) })
                    {
                        int[] available = snapshot.Groups.Where(group => group.Side == part.Item1 && string.Equals(group.Type, part.Item2, StringComparison.OrdinalIgnoreCase))
                            .SelectMany(group => group.Members).Where(member => member.PairKey == pair.PairKey).Select(member => member.Track.Id).ToArray();
                        if (!part.Item3.IsSubsetOf(available)) result.AddError(AppText.F("remuxConfiguration.selectionIdsMissingPair", pair.SourceFilePath));
                    }
                }
                Dictionary<string, RemuxPairTrackSelection> byPair = selection.Pairs.ToDictionary(pair => pair.PairKey, StringComparer.Ordinal);
                foreach (RemuxTrackGroup group in snapshot.Groups)
                {
                    int selectedMembers = 0;
                    foreach (RemuxTrackMember member in group.Members)
                    {
                        RemuxPairTrackSelection pair = byPair[member.PairKey];
                        bool audio = string.Equals(group.Type, "audio", StringComparison.OrdinalIgnoreCase);
                        HashSet<int> ids = group.Side == RemuxTrackSide.Source ? (audio ? pair.SourceAudioIds : pair.SourceSubIds) :
                            (audio ? pair.LangAudioIds : pair.LangSubIds);
                        if (ids.Contains(member.Track.Id)) selectedMembers++;
                    }
                    if (selectedMembers > 0 && selectedMembers != group.Members.Count)
                        result.AddError(AppText.T("remuxConfiguration.selectionGroupUniform"));
                }
                if (!selection.Pairs.Any(pair => pair.HasLangTracks)) result.AddError(AppText.T("remuxConfiguration.noProcessablePairs"));
            }
            catch (ArgumentException ex) { result.AddError(AppText.F("remuxConfiguration.selectionError", ex.Message)); }
            return result;
        }
    }
}
