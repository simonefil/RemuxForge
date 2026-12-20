using RemuxForge.Core.Configuration;
using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Media.Mkv;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using RemuxForge.Core.Toolbox.Common;
using RemuxForge.Core.Tools;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Assemblaggio del file di un episodio: un mux solo dal Source, dai pezzi della Preparazione e dai file di tracce sfuse, con le
    /// tracce, i nomi, i flag, i delay delle tracce sfuse e l'ordine del file atteso, i capitoli della riga Capitoli e, se chiesta, la
    /// ricodifica del video con il profilo per nome. Il file si scrive nella destinazione, mai sopra il Source o un file abbinato
    /// </summary>
    public sealed class ProjectAssembler
    {
        #region Variabili di classe

        /// <summary>
        /// Project assemblato
        /// </summary>
        private readonly Project _project;

        /// <summary>
        /// Lock dello stato del Project condiviso con chi lo mostra
        /// </summary>
        private readonly object _lock;

        #endregion

        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="stateLock">Lock dello stato del Project</param>
        public ProjectAssembler(Project project, object stateLock)
        {
            this._project = project;
            this._lock = stateLock;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Scrive il file atteso di un episodio. Ogni traccia viene dal Source, dal pezzo che la porta o dal file di tracce sfuse, con
        /// lingua della traccia (d'arrivo per un tradotto, scelta per un gruppo di tracce sfuse), nome e flag della sua riga; una traccia
        /// sfusa, e il suo tradotto, entrano con il delay della riga. Il tradotto lasciato con «Prosegui senza» non entra, ogni altra
        /// traccia mancante ferma l'episodio. Il file prende il nome finale solo a lavoro finito
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="expected">File atteso dell'episodio</param>
        /// <param name="cancellationToken">Stop dell'utente: il file non prende il nome finale</param>
        /// <returns>Errore, vuoto se il file è scritto</returns>
        public ProjectReason Assemble(ProjectElement element, ProjectExpectedFile expected, CancellationToken cancellationToken)
        {
            bool reencode;
            string profileName;
            string chapters;
            List<(ProjectExpectedTrack Expected, string File, int TrackId, string Charset, int Delay)> placed = new List<(ProjectExpectedTrack, string, int, string, int)>();
            lock (this._lock)
            {
                reencode = this._project.Reencode;
                profileName = this._project.EncodingProfileName;
                if (reencode && AppSettingsService.Instance.GetProfile(profileName) == null)
                    return ProjectReason.Of("toolbox.project.profileMissing", profileName);
                string input = new[] { element.SourcePath }.Concat(element.Matches.Select(match => match.LangPath)).FirstOrDefault(path => PathIdentity.IsSame(path, expected.Path));
                if (input != null)
                    return ProjectReason.Of("toolbox.project.outputIsInput", Path.GetFileName(input));

                foreach (ProjectExpectedTrack track in expected.Tracks)
                {
                    ProjectResultRow row = track.Row;
                    if (row.Kind == ProjectRowKind.Translation && element.FindState(ProjectStepKind.Translation, row.InputId, row.Id)?.Status == ProjectStepStatus.Excluded)
                        continue;
                    ProjectPiece piece;
                    if (row.Kind == ProjectRowKind.Video || (row.InputId == Project.SOURCE_INPUT_ID && row.Kind == ProjectRowKind.Group))
                    {
                        // Un audio del Source convertito ha il suo pezzo; senza pezzo era già nel formato chiesto e resta nel Source
                        piece = element.Pieces.Find(item => item.Kind == ProjectPieceKind.SourceAudio && item.RowId == row.Id &&
                            Path.GetFileNameWithoutExtension(item.Path) == row.Id + "-t" + track.Track.Id);
                        placed.Add((track, piece?.Path ?? "", piece != null ? 0 : track.Track.Id, "", 0));
                    }
                    else if (row.Kind == ProjectRowKind.Group && this._project.IsTracksLang(row.InputId))
                    {
                        // Un audio sfuso convertito ha il suo pezzo; le altre tracce sfuse entrano dal loro file
                        string file = element.MatchOf(row.InputId)?.LangPath ?? "";
                        if (file.Length == 0)
                            return ProjectReason.Of("toolbox.project.trackMissing", track.Kind + " " + track.Language, this._project.InputLabel(row.InputId));
                        piece = element.Pieces.Find(item => item.Kind == ProjectPieceKind.SourceAudio && item.RowId == row.Id &&
                            Path.GetFileNameWithoutExtension(item.Path) == row.Id + "-t" + track.Track.Id);
                        // Un sottotitolo sfuso di testo entra come nel Remux: si legge nella codifica della riga, altrimenti si ferma col motivo
                        ExternalSubtitle subtitle = new ExternalSubtitle { FilePath = file, Codec = ExternalSubtitle.CodecForExtension(Path.GetExtension(file)), Charset = row.Charset };
                        try
                        {
                            subtitle.Validate();
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                        {
                            return ex.Message;
                        }
                        placed.Add((track, piece?.Path ?? file, piece != null ? 0 : track.Track.Id, subtitle.CommandCharset(), row.Delay));
                    }
                    else if (row.InputId == Project.SOURCE_INPUT_ID || this._project.IsTracksLang(row.InputId))
                    {
                        piece = element.Pieces.Find(item => item.Kind == ProjectPieceKind.Translated && item.RowId == row.Id);
                        if (piece == null)
                            return ProjectReason.Of("toolbox.project.trackMissing", track.Kind + " " + row.Language, this._project.InputLabel(row.InputId));
                        ExternalSubtitle subtitle = new ExternalSubtitle
                        {
                            FilePath = piece.Path,
                            Codec = ExternalSubtitle.CodecForExtension(Path.GetExtension(piece.Path)),
                            Charset = piece.Encoding.Length > 0 ? piece.Encoding : ExternalSubtitle.DEFAULT_CHARSET
                        };
                        placed.Add((track, piece.Path, 0, subtitle.CommandCharset(), this._project.Rows.Find(item => item.Id == row.TranslatedRowId)?.Delay ?? 0));
                    }
                    else
                    {
                        // Una traccia di una Lang è nel suo file audio e sottotitoli alla posizione che ne registra l'origine
                        piece = element.Pieces.Find(item => item.Kind == ProjectPieceKind.LangMedia && item.InputId == row.InputId);
                        int index = piece == null ? -1 : row.Kind == ProjectRowKind.Translation ? piece.Tracks.FindIndex(item => item.RowId == row.Id) :
                            piece.Tracks.FindIndex(item => item.RowId.Length == 0 && item.TrackId == track.Track.Id);
                        if (index < 0)
                            return ProjectReason.Of("toolbox.project.trackMissing", track.Kind + " " + track.Language,
                                this._project.InputLabel(row.InputId));
                        placed.Add((track, piece.Path, index, "", 0));
                    }
                }
                chapters = this._project.ChaptersInputId == Project.SOURCE_INPUT_ID ? null :
                    element.Pieces.Find(item => item.Kind == ProjectPieceKind.Chapters && item.InputId == this._project.ChaptersInputId)?.Path ?? "";
            }

            FileProcessingRecord record = new FileProcessingRecord
            {
                SourceFilePath = element.SourcePath,
                SourceFileName = Path.GetFileName(element.SourcePath),
                EpisodeId = element.EpisodeId
            };
            Options options = new Options();
            PipelineOutputManager outputManager = new PipelineOutputManager();
            PipelineRecordMedia media = null;
            try
            {
                media = PipelineRecordMedia.Open(record, options, false, out string error);
                if (error.Length > 0)
                    return error;
                MkvToolsService mkvService = new MkvToolsService(options.MkvMergePath);
                MkvFileInfo sourceInfo = mkvService.GetFileInfo(media.SourcePath);
                if (sourceInfo == null)
                    return ProjectReason.Of("remux.pipeline.sourceTracksReadFailed");
                cancellationToken.ThrowIfCancellationRequested();

                using StagedOutputFile output = new StagedOutputFile(expected.Path);
                MkvmergeCommand command = new MkvmergeCommand(output.TempPath);
                // Il Source per primo, con le sole tracce che tiene e senza capitoli se vengono da una Lang, poi ogni pezzo con le tracce
                // che dà, collocate nell'ordine del file atteso
                Dictionary<string, int> inputs = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (IGrouping<string, (ProjectExpectedTrack Expected, string File, int TrackId, string Charset, int Delay)> file in
                    placed.GroupBy(item => item.File).OrderBy(group => group.Key.Length == 0 ? 0 : 1))
                {
                    List<string> inputOptions = new List<string>();
                    foreach ((string kind, string only, string none) in new[] { ("video", "--video-tracks", "-D"), ("audio", "--audio-tracks", "-A"), ("subtitles", "--subtitle-tracks", "-S") })
                    {
                        List<int> ids = file.Where(item => item.Expected.Kind == kind).Select(item => item.TrackId).ToList();
                        inputOptions.AddRange(ids.Count > 0 ? new[] { only, string.Join(",", ids) } : new[] { none });
                    }
                    foreach ((ProjectExpectedTrack track, string _, int trackId, string charset, int delay) in file)
                    {
                        inputOptions.AddRange(MkvmergeCommand.TrackOptions(trackId, new TrackInfo
                        {
                            Language = track.Language,
                            LanguageIetf = track.Row.Language.Length > 0 ? "" : track.Track.LanguageIetf,
                            Name = track.Row.Name,
                            DefaultTrack = track.Row.Default,
                            ForcedTrack = track.Row.Forced
                        }));
                        if (charset.Length > 0)
                            inputOptions.AddRange(new[] { "--sub-charset", trackId + ":" + charset });
                        if (delay != 0)
                            inputOptions.AddRange(new[] { "--sync", trackId + ":" + delay.ToString(CultureInfo.InvariantCulture) });
                    }
                    // Dai pezzi e dai file sfusi entrano solo le tracce: capitoli e tag globali restano quelli del Source. Le tracce di una
                    // Lang di video tengono i loro tag come nel mux del file Lang; un pezzo scritto da ffmpeg e un file sfuso no
                    if (file.Key.Length > 0)
                        inputOptions.AddRange(this._project.Langs.Exists(lang => lang.Id == file.First().Expected.Row.InputId && !lang.Tracks) ? new[] { "--no-chapters", "--no-global-tags" } :
                            new[] { "--no-chapters", "--no-global-tags", "--no-track-tags" });
                    else if (chapters != null)
                        inputOptions.Add("--no-chapters");
                    inputs[file.Key] = command.AddInput(file.Key.Length > 0 ? file.Key : media.SourcePath, inputOptions.ToArray());
                }

                for (int i = 0; i < placed.Count; i++)
                    command.Place(i, inputs[placed[i].File], placed[i].TrackId);
                if (!string.IsNullOrEmpty(chapters))
                    command.AddGlobalOptions("--chapters", chapters);
                // Il titolo è quello del Source, anche se un file Lang porta il suo
                command.AddGlobalOptions("--title", sourceInfo.ContainerTitle ?? "");
                command.AddTrackOrder();
                List<string> arguments = command.ToArguments();
                record.MergeCommand = mkvService.FormatMergeCommand(arguments);
                outputManager.RunMergeAndRecord(record, arguments, options, mkvService);
                if (record.Status != FileStatus.Done)
                    return ProjectReason.OfError(record);
                MkvFileInfo written = mkvService.GetFileInfo(output.TempPath);
                if (written == null || written.Tracks.Count != placed.Count)
                    return ProjectReason.Of("toolbox.project.assemblyMismatch");
                cancellationToken.ThrowIfCancellationRequested();

                if (reencode)
                {
                    string ffmpegPath = new ToolPathResolverService(AppSettingsService.Instance.ConfigFolder).ResolveFfmpegPath(true, true);
                    if (string.IsNullOrEmpty(ffmpegPath))
                        return ProjectReason.Of("toolbox.project.ffmpegUnavailable");
                    options.EncodingProfileName = profileName;
                    outputManager.RunEncodingAndRecord(record, output.TempPath, options, ffmpegPath, null);
                    if (record.Status != FileStatus.Done)
                        return ProjectReason.OfError(record);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                outputManager.PublishOutput(record, output, expected.Path, options);
                return ProjectReason.None;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return ex.Message;
            }
            finally
            {
                media?.Dispose();
            }
        }

        #endregion
    }
}
