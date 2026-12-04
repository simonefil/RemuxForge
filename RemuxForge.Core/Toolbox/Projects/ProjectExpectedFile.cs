using RemuxForge.Core.Infrastructure;
using RemuxForge.Core.Metadata;
using RemuxForge.Core.Models;
using RemuxForge.Core.Pipeline;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Traccia attesa nel file di un episodio: la riga della tabella del risultato che la porta e la traccia letta da cui nasce
    /// </summary>
    /// <param name="Row">Riga della tabella del risultato</param>
    /// <param name="Kind">Tipo: video, audio o subtitles</param>
    /// <param name="Track">Traccia letta da cui nasce</param>
    public sealed record ProjectExpectedTrack(ProjectResultRow Row, string Kind, TrackInfo Track);

    /// <summary>
    /// File che il Project creerà per un episodio incluso: percorso nella destinazione e tracce nell'ordine della tabella del risultato,
    /// con nome e flag della riga. Di ogni riga entrano le tracce del suo gruppo presenti nei file dell'episodio
    /// </summary>
    public sealed class ProjectExpectedFile
    {
        #region Costruttore

        /// <summary>
        /// Costruttore
        /// </summary>
        /// <param name="element">Episodio</param>
        /// <param name="path">Percorso del file nella destinazione</param>
        /// <param name="tracks">Tracce attese</param>
        private ProjectExpectedFile(ProjectElement element, string path, List<ProjectExpectedTrack> tracks)
        {
            this.Element = element;
            this.Path = path;
            this.Tracks = tracks;
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// File attesi degli episodi inclusi, nell'ordine degli episodi; vuoto senza un inventario completo
        /// </summary>
        /// <param name="project">Project</param>
        /// <param name="inventory">Inventario degli episodi inclusi</param>
        /// <returns>File attesi</returns>
        public static List<ProjectExpectedFile> Build(Project project, ProjectInventory inventory)
        {
            List<ProjectExpectedFile> files = new List<ProjectExpectedFile>();
            if (inventory == null || !inventory.Complete)
                return files;

            foreach (ProjectElement element in project.Elements.Where(item => item.Included))
            {
                List<ProjectExpectedTrack> tracks = new List<ProjectExpectedTrack>();
                foreach (ProjectResultRow row in project.Rows.Where(item => item.Kept))
                {
                    if (row.Kind == ProjectRowKind.Video)
                    {
                        if (inventory.SourceVideos.TryGetValue(element.Id, out TrackInfo video))
                            tracks.Add(new ProjectExpectedTrack(row, "video", video));
                        continue;
                    }

                    ProjectResultRow groupRow = row.Kind == ProjectRowKind.Translation ? project.Rows.Find(item => item.Id == row.TranslatedRowId) : row;
                    ProjectTrackGroup group = groupRow != null ? inventory.GroupOf(groupRow) : null;
                    if (group == null)
                        continue;
                    // Una riga «traduci» dà un solo tradotto, dal primo sottotitolo del gruppo d'origine nei file dell'episodio
                    IEnumerable<TrackInfo> members = group.Group.Members.Where(member => member.PairKey == element.Id).Select(member => member.Track);
                    tracks.AddRange((row.Kind == ProjectRowKind.Translation ? members.Take(1) : members.OrderBy(track => track.Id))
                        .Select(track => new ProjectExpectedTrack(row, group.Group.Type, track)));
                }

                string path = new PipelineOutputManager().ComputeFinalOutputPath(element.SourcePath, new Options
                {
                    SourceFolder = project.SourcePath,
                    DestinationFolder = project.DestinationFolder
                });
                files.Add(new ProjectExpectedFile(element, path, tracks));
            }

            return files;
        }

        /// <summary>
        /// Record della card Metadata del file atteso: campi del file e, per traccia, tipo, posizione, formato, lingua, nome e flag della
        /// riga. Il formato dell'audio convertito è quello della conversione, la lingua del tradotto è quella d'arrivo
        /// </summary>
        /// <returns>Record con le informazioni attese come lette e originali</returns>
        public MkvMetadataRecord ToMetadataRecord()
        {
            MkvMetadataFileInfo info = new MkvMetadataFileInfo
            {
                FilePath = this.Path,
                FileName = System.IO.Path.GetFileName(this.Path),
                FileStem = System.IO.Path.GetFileNameWithoutExtension(this.Path),
                FileExtension = System.IO.Path.GetExtension(this.Path)
            };
            info.Fields["file_path"] = info.FilePath;
            info.Fields["file_name"] = info.FileName;
            info.Fields["file_stem"] = info.FileStem;
            info.Fields["file_extension"] = info.FileExtension;
            info.Fields["file_size"] = "0";
            info.Fields["file_folder"] = System.IO.Path.GetDirectoryName(info.FilePath) ?? "";
            info.Fields["file_relative_folder"] = "";

            Dictionary<string, int> indexes = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < this.Tracks.Count; i++)
            {
                ProjectExpectedTrack expected = this.Tracks[i];
                int index = indexes.GetValueOrDefault(expected.Kind) + 1;
                indexes[expected.Kind] = index;
                string prefix = expected.Kind == "subtitles" ? "subtitle" : expected.Kind;
                string language = expected.Row.Kind == ProjectRowKind.Translation ? expected.Row.Language : expected.Track.Language ?? "";
                MkvMetadataTrackInfo track = new MkvMetadataTrackInfo
                {
                    TrackKind = expected.Kind,
                    StreamOrder = i,
                    TypeIndex = index,
                    TrackSelector = "track:" + expected.Kind[0] + index.ToString(CultureInfo.InvariantCulture),
                    TrackId = i,
                    Format = expected.Row.Conversion != null ? Utils.FormatAudioFormat(expected.Row.Conversion.Format) : expected.Track.Codec ?? "",
                    CodecId = expected.Row.Conversion != null ? "" : expected.Track.CodecId ?? "",
                    Title = expected.Row.Name,
                    Language = language
                };
                track.Fields[prefix + "_title"] = track.Title;
                track.Fields[prefix + "_language"] = track.Language;
                track.Fields[prefix + "_type"] = track.TrackKind;
                track.Fields[prefix + "_stream_order"] = track.StreamOrder.ToString(CultureInfo.InvariantCulture);
                track.Fields[prefix + "_index"] = track.TypeIndex.ToString(CultureInfo.InvariantCulture);
                track.Fields[prefix + "_selector"] = track.TrackSelector;
                track.Fields[prefix + "_id"] = track.TrackId.ToString(CultureInfo.InvariantCulture);
                track.Fields[prefix + "_format"] = track.Format;
                track.Fields[prefix + "_codec_id"] = track.CodecId;
                track.Fields[prefix + "_default"] = expected.Row.Default ? "1" : "0";
                track.Fields[prefix + "_forced"] = expected.Row.Forced ? "1" : "0";
                if (expected.Kind == "audio" && expected.Track.Channels > 0)
                    track.Fields["audio_channels"] = expected.Track.Channels.ToString(CultureInfo.InvariantCulture);
                info.Tracks.Add(track);
            }

            return new MkvMetadataRecord
            {
                InputFile = this.Path,
                FileInfo = info,
                OriginalFileInfo = MetadataModelCloner.CloneFileInfo(info)
            };
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Episodio
        /// </summary>
        public ProjectElement Element { get; }

        /// <summary>
        /// Percorso del file nella destinazione
        /// </summary>
        public string Path { get; }

        /// <summary>
        /// Tracce attese, nell'ordine della tabella del risultato
        /// </summary>
        public List<ProjectExpectedTrack> Tracks { get; }

        #endregion
    }
}
