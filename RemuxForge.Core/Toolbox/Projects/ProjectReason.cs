using RemuxForge.Core.Localization;
using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Reason of a wait or an error of an episode step: a text resource with its arguments, shown in the language of the moment, or the
    /// message of a tool or an error, which has no translation and is shown as it came
    /// </summary>
    public sealed class ProjectReason : IEquatable<ProjectReason>
    {
        #region Costanti

        /// <summary>
        /// No reason
        /// </summary>
        public static readonly ProjectReason None = new ProjectReason("", new List<string>(), "");

        #endregion

        #region Costruttore

        /// <summary>
        /// Reason from its parts
        /// </summary>
        /// <param name="key">Text resource, empty for a message</param>
        /// <param name="args">Arguments of the resource</param>
        /// <param name="text">Message, empty for a resource</param>
        public ProjectReason(string key, IReadOnlyList<string> args, string text)
        {
            this.Key = key ?? "";
            this.Args = args ?? new List<string>();
            this.Text = text ?? "";
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Reason from a text resource
        /// </summary>
        /// <param name="key">Text resource</param>
        /// <param name="args">Arguments of the resource</param>
        /// <returns>Reason</returns>
        public static ProjectReason Of(string key, params object[] args)
        {
            return new ProjectReason(key, args.Select(arg => Convert.ToString(arg, CultureInfo.InvariantCulture) ?? "").ToList(), "");
        }

        /// <summary>
        /// Reason from the error of a pipeline record: its text resource when it has one, otherwise its message
        /// </summary>
        /// <param name="record">Record in error</param>
        /// <returns>Reason</returns>
        public static ProjectReason OfError(FileProcessingRecord record)
        {
            return record.ErrorKey.Length > 0 ? new ProjectReason(record.ErrorKey, record.ErrorArgs, "") : record.ErrorMessage ?? "";
        }

        /// <summary>
        /// Reason from the message of a tool or an error
        /// </summary>
        /// <param name="text">Message</param>
        public static implicit operator ProjectReason(string text)
        {
            return new ProjectReason("", new List<string>(), text);
        }

        /// <inheritdoc />
        public bool Equals(ProjectReason other)
        {
            return other != null && this.Key == other.Key && this.Text == other.Text && this.Args.SequenceEqual(other.Args);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return this.Equals(obj as ProjectReason);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            return HashCode.Combine(this.Key, this.Text, this.Args.Count);
        }

        /// <summary>
        /// Reason in the language of the moment
        /// </summary>
        /// <returns>Text</returns>
        public override string ToString()
        {
            return this.Key.Length > 0 ? AppText.F(this.Key, this.Args.ToArray<object>()).Trim() : this.Text;
        }

        #endregion

        #region Proprietà

        /// <summary>
        /// Text resource, empty for a message
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// Arguments of the resource
        /// </summary>
        public IReadOnlyList<string> Args { get; }

        /// <summary>
        /// Message of a tool or an error, empty for a resource
        /// </summary>
        public string Text { get; }

        /// <summary>
        /// True without a reason
        /// </summary>
        public bool IsEmpty
        {
            get { return this.Key.Length == 0 && this.Text.Length == 0; }
        }

        #endregion
    }
}
