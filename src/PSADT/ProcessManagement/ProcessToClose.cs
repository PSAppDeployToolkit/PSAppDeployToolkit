using System;
using System.IO;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Represents a process that needs to be closed.
    /// </summary>
    public sealed record class ProcessToClose
    {
        /// <summary>
        /// Initializes a new instance of the ProcessToClose class using the specified running process information.
        /// </summary>
        /// <param name="runningProcessInfo">The running process information used to initialize the process name, path, and description. Cannot be null.
        /// Its name can be blank, as an image named ".exe" gives, but its description can't.</param>
        /// <exception cref="ArgumentNullException">Thrown if the process name or path in <paramref name="runningProcessInfo"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if the description in <paramref name="runningProcessInfo"/> is null, empty or white space.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Minor Code Smell", "S3236:Caller information arguments should not be provided explicitly", Justification = "This is intentional as we're testing a parameter member.")]
        internal ProcessToClose(RunningProcessInfo runningProcessInfo)
        {
            ArgumentNullException.ThrowIfNull(runningProcessInfo.Process.ProcessName, nameof(runningProcessInfo));
            ArgumentException.ThrowIfNullOrWhiteSpace(runningProcessInfo.Description, nameof(runningProcessInfo));
            ArgumentNullException.ThrowIfNull(runningProcessInfo.FileName, nameof(runningProcessInfo));
            Name = runningProcessInfo.Process.ProcessName;
            PathValue = runningProcessInfo.FileName.FullName;
            Description = runningProcessInfo.Description;
        }

        /// <summary>
        /// Gets the name of the process.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets the path of the process.
        /// </summary>
        /// <remarks>Recorded as a path and rebuilt on each read. A <see cref="FileInfo"/> does not override
        /// equality, so holding one directly would make this record compare by reference and two descriptions of
        /// the same process would never match.</remarks>
        public FileInfo Path => new(PathValue);

        /// <summary>
        /// Gets the description of the process.
        /// </summary>
        public string Description { get; }

        /// <summary>
        /// The path recorded for <see cref="Path"/>.
        /// </summary>
        private readonly string PathValue;
    }
}
