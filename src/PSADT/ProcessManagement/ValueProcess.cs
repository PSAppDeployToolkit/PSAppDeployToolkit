using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using PSADT.FileSystem;
using PSADT.Interop;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// A process that holds its own handle, opened with the rights the caller asked for, and that compares by which
    /// process it is rather than by which object it is.
    /// </summary>
    /// <remarks>
    /// A <see cref="Process"/> obtained by identifier holds no handle, which leaves two problems. Windows hands a
    /// process identifier back out as soon as the process holding it has gone, so acting on one later is acting on
    /// whichever process holds it by then; and <see cref="Process.Kill()"/> uses a handle it already holds without
    /// asking whether that handle may do so, so a process opened without the right to end it cannot be ended. Opening
    /// here answers both: the handle pins the identifier for as long as this is held, and it is opened with the rights
    /// the naming of the opening says it will need.
    /// <para>
    /// Equality is by the identifier and the creation time read when it was opened, which together are what identify
    /// a process. Both are kept, so two of these compare the same before and after either is disposed of, where every
    /// member inherited from <see cref="Process"/> stops answering once it has been. Being equal does not make two of
    /// these interchangeable: they are separate handles, opened with possibly different rights and disposed of
    /// separately. The operators are defined so they cannot quietly disagree with <see cref="Equals(ValueProcess)"/>,
    /// though as with any value equality on a reference type they compare references where the compiler sees only the
    /// base type.
    /// </para>
    /// </remarks>
    public sealed class ValueProcess : Process, IEquatable<ValueProcess>
    {
        /// <summary>
        /// Opens the process with the given identifier for reading what it is.
        /// </summary>
        /// <param name="processId">The identifier of the process to open.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="processId"/> is not a valid identifier.</exception>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not open that process.</exception>
        internal static ValueProcess Open(uint processId)
        {
            return Open(processId, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
        }

        /// <summary>
        /// Opens the process with the given identifier for waiting on it to end.
        /// </summary>
        /// <remarks>Some processes refuse a wait while still allowing a limited query, and this asks for both, so it
        /// fails for one of those where <see cref="Open(uint)"/> would not.</remarks>
        /// <param name="processId">The identifier of the process to open.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="processId"/> is not a valid identifier.</exception>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not wait on that process.</exception>
        internal static ValueProcess OpenToWait(uint processId)
        {
            return Open(processId, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
        }

        /// <summary>
        /// Opens the process with the given identifier for ending it, and for waiting on it to go.
        /// </summary>
        /// <remarks>The right to end the process has to be asked for here rather than when it is ended, because
        /// <see cref="Process.Kill()"/> uses the handle this holds without asking whether it may.</remarks>
        /// <param name="processId">The identifier of the process to open.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="processId"/> is not a valid identifier.</exception>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not end that process.</exception>
        internal static ValueProcess OpenToEnd(uint processId)
        {
            return Open(processId, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);
        }

        /// <summary>
        /// Opens the process with the given identifier for ending it, and for waiting on it to go.
        /// </summary>
        /// <remarks>The right to end the process has to be asked for here rather than when it is ended, because
        /// <see cref="Process.Kill()"/> uses the handle this holds without asking whether it may.</remarks>
        /// <param name="processInfo">The information of the process to open.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not end that process.</exception>
        internal static ValueProcess OpenToEnd(SystemProcessInformation processInfo)
        {
            ValueProcess process = Open(processInfo.ProcessId, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);
            if (process.StartTime != processInfo.CreationTime)
            {
                using (process)
                {
                    throw new ArgumentException($"The process with ID [{processInfo.ProcessId.ToString(CultureInfo.InvariantCulture)}] has exited and a different process has started with that ID.", nameof(processInfo));
                }
            }
            return process;
        }

        /// <summary>
        /// Gets the file path of the process's image, which is what the process is.
        /// </summary>
        /// <param name="ntPathLookupTable">An optional lookup table for translating NT paths to Win32 paths. If not provided, a default lookup table will be created.</param>
        /// <returns>The full file system path of the process's executable image.</returns>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        /// <exception cref="AggregateException">Thrown if all available methods for retrieving the process image name fail.</exception>
        public FileInfo GetFilePath(ReadOnlyDictionary<string, string>? ntPathLookupTable = null)
        {
            // We can't get the path for a disposed or exited process.
            ObjectDisposedException.ThrowIf(ProcessDisposed, this);
            if (HasExited)
            {
                throw new InvalidOperationException("The process has exited, so its path cannot be retrieved.");
            }

            // Get the process image name via a waterfall approach.
            ntPathLookupTable ??= FileSystemUtilities.MakeNtPathLookupTable();
            try
            {
                // Attempt to get the ImageName via a kernel API first as it's reliable for native processes.
                return ProcessUtilities.QuerySystemProcessIdInformationImageName((uint)Id, ntPathLookupTable);
            }
            catch (Exception ex1)
            {
                // Continue trying to get the process's image name using the handle-based methods.
                try
                {
                    return ProcessUtilities.GetProcessImageName(SafeHandle, ntPathLookupTable);
                }
                catch (AggregateException ex2)
                {
                    throw new AggregateException($"Failed to retrieve the process image name for process ID [{Id.ToString(CultureInfo.InvariantCulture)}] via all available methods.", (IList<Exception>)[ex1, .. ex2.InnerExceptions]);
                }
                throw;
            }
        }

        /// <summary>
        /// Gets the command line used to start the process, which is what the process was asked to do.
        /// </summary>
        /// <returns>The command line string used to start the process.</returns>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the process refuses this caller its command line, as one that has begun exiting does.</exception>
        /// <exception cref="BadImageFormatException">Thrown if the process has pointed its command line at an address that cannot be read from at all, such as one out of alignment.</exception>
        /// <exception cref="Win32Exception">Thrown if the command line could not be read for any other reason.</exception>
        public string GetCommandLine()
        {
            // We can't get the command line for a disposed or exited process.
            ObjectDisposedException.ThrowIf(ProcessDisposed, this);
            return HasExited
                ? throw new InvalidOperationException("The process has exited, so its command line cannot be retrieved.")
                : ProcessUtilities.GetProcessCommandLine(SafeHandle);
        }

        /// <summary>
        /// Determines whether this is the same process as another.
        /// </summary>
        /// <param name="other">The process to compare against, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are the same process; otherwise, <see langword="false"/>.</returns>
        public bool Equals([NotNullWhen(true)] ValueProcess? other)
        {
            return ReferenceEquals(this, other) || (other is not null && Id == other.Id && StartTime == other.StartTime);
        }

        /// <inheritdoc/>
        /// <remarks>Any <see cref="Process"/> is compared, not only one of these, so that the comparison reads the
        /// same from PowerShell - where <c language="text">-eq</c> reaches equality and never an operator - as it does
        /// from here. That makes this one-sided, since a plain <see cref="Process"/> compares by reference and cannot
        /// be taught otherwise: this finds one of those equal where it would not find this equal to it. For the same
        /// reason the two cannot share a hash, as <see cref="Process"/> hashes by reference, so a hashed container
        /// holding both will not match one against the other however they compare.</remarks>
        public override bool Equals([NotNullWhen(true)] object? obj)
        {
            return IsSameProcess(obj as Process);
        }

        /// <inheritdoc/>
        /// <remarks>Over the identifier and the start time, which is all of what this compares by. A plain
        /// <see cref="Process"/> that <see cref="IsSameProcess(Process)"/> calls this one cannot hash to the same
        /// value, since it hashes by reference.</remarks>
        public override int GetHashCode()
        {
            return HashCode.Combine(Id, StartTime);
        }

        /// <summary>
        /// Determines whether the given process is this process.
        /// </summary>
        /// <remarks>A process says which one it is by its identifier and when it started, and both are read from the
        /// one given here rather than trusted. A process that says nothing - one standing for nothing at all, one this
        /// caller may not ask about, or one on another machine - is answered no, which is the truthful answer: this is
        /// a process that was opened, so it is none of those.
        /// <para>
        /// A process given here that holds no handle of its own can only say when whatever holds its identifier now
        /// started, which while this is undisposed of is this very process, since the handle held here is what stops
        /// the identifier being given away. So for one of those the identifier is the whole of the answer, and an
        /// object left over from before this process started cannot be told from a freshly made one. Nothing in the
        /// framework can tell them apart either, and holding a handle is what a caller does about it.
        /// </para></remarks>
        /// <param name="process">The process to compare against, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the given process is this one; otherwise, <see langword="false"/>.</returns>
        public bool IsSameProcess([NotNullWhen(true)] Process? process)
        {
            // One of these already knows what it is, and says so after it has been disposed of.
            if (process is ValueProcess other)
            {
                return Equals(other);
            }
            if (process is null)
            {
                return false;
            }
            try
            {
                return Id == process.Id && StartTime == process.StartTime;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // A process that will not say which one it is, is not this one as far as anything here can tell.
                return false;
                throw;
            }
        }

        /// <summary>
        /// Determines whether two of these are the same process.
        /// </summary>
        /// <remarks>Defined so that the operator cannot quietly disagree with <see cref="Equals(ValueProcess)"/>,
        /// which it would if it were left comparing references as a reference type's operator does by default.</remarks>
        /// <param name="left">The first process, which may be <see langword="null"/>.</param>
        /// <param name="right">The second process, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are the same process, or both are <see langword="null"/>; otherwise, <see langword="false"/>.</returns>
        public static bool operator ==(ValueProcess? left, ValueProcess? right)
        {
            return left is not null ? left.Equals(right) : right is null;
        }

        /// <summary>
        /// Determines whether two of these are different processes.
        /// </summary>
        /// <param name="left">The first process, which may be <see langword="null"/>.</param>
        /// <param name="right">The second process, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are different processes, or one is <see langword="null"/> and the other is not; otherwise, <see langword="false"/>.</returns>
        public static bool operator !=(ValueProcess? left, ValueProcess? right)
        {
            return !(left == right);
        }

        /// <summary>
        /// Determines whether a process is the same process as one of these.
        /// </summary>
        /// <remarks>Defined in both directions, which the comparison itself cannot be: a plain <see cref="Process"/>
        /// compares by reference whichever side of <see cref="Equals(object)"/> it is on, where the operator is chosen
        /// by what the compiler sees and so can be made to answer the same either way round. It is only the compiler
        /// that sees it: PowerShell reaches equality rather than operators, and so is one-sided there.</remarks>
        /// <param name="left">The process, which may be <see langword="null"/>.</param>
        /// <param name="right">The process to compare against, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are the same process, or both are <see langword="null"/>; otherwise, <see langword="false"/>.</returns>
        public static bool operator ==(ValueProcess? left, Process? right)
        {
            return left is not null ? left.IsSameProcess(right) : right is null;
        }

        /// <summary>
        /// Determines whether a process is a different process to one of these.
        /// </summary>
        /// <param name="left">The process, which may be <see langword="null"/>.</param>
        /// <param name="right">The process to compare against, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are different processes, or one is <see langword="null"/> and the other is not; otherwise, <see langword="false"/>.</returns>
        public static bool operator !=(ValueProcess? left, Process? right)
        {
            return !(left == right);
        }

        /// <summary>
        /// Determines whether one of these is the same process as a process.
        /// </summary>
        /// <param name="left">The process to compare against, which may be <see langword="null"/>.</param>
        /// <param name="right">The process, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are the same process, or both are <see langword="null"/>; otherwise, <see langword="false"/>.</returns>
        public static bool operator ==(Process? left, ValueProcess? right)
        {
            return right is not null ? right.IsSameProcess(left) : left is null;
        }

        /// <summary>
        /// Determines whether a process is a different process to one of these.
        /// </summary>
        /// <param name="left">The process to compare against, which may be <see langword="null"/>.</param>
        /// <param name="right">The process, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are different processes, or one is <see langword="null"/> and the other is not; otherwise, <see langword="false"/>.</returns>
        public static bool operator !=(Process? left, ValueProcess? right)
        {
            return !(left == right);
        }

        /// <summary>
        /// Opens the process with the given identifier with the given rights.
        /// </summary>
        /// <param name="processId">The identifier of the process to open.</param>
        /// <param name="access">The rights to open it with.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        private static ValueProcess Open(uint processId, PROCESS_ACCESS_RIGHTS access)
        {
            // The handle is the process object's once it has been handed over, and disposing of that closes it. Until
            // then it is this method's to close, which is what the finally is for: nulling it out is the handover.
            ArgumentOutOfRangeException.ThrowIfZero(processId);
            SafeProcessHandle? hProcess = NativeMethods.OpenProcess(access, bInheritHandle: false, processId);
            try
            {
                ValueProcess process = FromHandle(hProcess, access, processId, ProcessUtilities.GetCreationTime(hProcess));
                hProcess = null;
                return process;
            }
            finally
            {
                hProcess?.Dispose();
            }
        }

        /// <summary>
        /// Builds a <see cref="ValueProcess"/> around an open process handle.
        /// </summary>
        /// <remarks>What the process is, is read from the handle before the handle is handed over, so that this goes
        /// on saying which process it was for after it has been disposed of, where every member inherited from
        /// <see cref="Process"/> stops answering.</remarks>
        /// <param name="hProcess">The handle to the process, which the returned process takes ownership of.</param>
        /// <param name="access">The rights the process was opened with.</param>
        /// <param name="processId">The identifier of the process.</param>
        /// <param name="creationTime">When the process started, as a file time.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        private static ValueProcess FromHandle(SafeProcessHandle hProcess, PROCESS_ACCESS_RIGHTS access, uint processId, DateTime creationTime)
        {
            ValueProcess process = new(processId, creationTime, access);
            try
            {
                ReflectionCache.ProcessIdField.SetValue(process, (int)processId);
                ReflectionCache.HaveProcessIdField.SetValue(process, value: true);
                _ = ReflectionCache.SetProcessHandleMethod.Invoke(process, [hProcess]);
                return process;
            }
            catch (Exception ex)
            {
                using (process)
                {
                    ExceptionDispatchInfo.Capture(ex).Throw();
                    throw;
                }
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ValueProcess"/> class, which stands for nothing until it is
        /// given a handle.
        /// </summary>
        /// <param name="processId">The identifier of the process.</param>
        /// <param name="creationTime">When the process started, as a file time.</param>
        /// <param name="access">The rights the process was opened with.</param>
        private ValueProcess(uint processId, DateTime creationTime, PROCESS_ACCESS_RIGHTS access)
        {
            Id = (int)processId;
            StartTime = creationTime;
            ProcessAccess = access;
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                ProcessDisposed = true;
            }
        }

        /// <summary>
        /// Gets the identifier of this process, so that this still knows it once disposed of.
        /// </summary>
        public new int Id { get; }

        /// <summary>
        /// Gets when this process started, as a file time, read while its identifier was pinned.
        /// </summary>
        /// <remarks>What a caller holds this up against to tell whether it opened the process it meant to, where it
        /// learned of that process somewhere other than by opening it.</remarks>
        public new DateTime StartTime { get; }

        /// <summary>
        /// Gets whether this process has exited, which can be asked of a process opened with the right to wait on it.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown if the process was not opened with the right to query whether it has exited.</exception>
        public new bool HasExited
        {
            get
            {
                ObjectDisposedException.ThrowIf(ProcessDisposed, this);
                return !ProcessAccess.HasFlag(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE)
                    ? throw new InvalidOperationException("The process was not opened with the right to query whether it has exited.")
                    : NativeMethods.WaitForSingleObject(SafeHandle, 0) is WAIT_EVENT.WAIT_OBJECT_0;
            }
        }

        /// <summary>
        /// Gets the security identifier (SID) of the owner of this process, which can be asked of a process opened with the right to query its information.
        /// </summary>
        public SecurityIdentifier OwnerSid => ProcessUtilities.GetProcessSid(SafeHandle);

        /// <summary>
        /// Gets whether this process has been disposed of, so that this still knows it once disposed of.
        /// </summary>
        private bool ProcessDisposed;

        /// <summary>
        /// Gets the access rights the process was opened with, so that this still knows them once disposed of.
        /// </summary>
        private readonly PROCESS_ACCESS_RIGHTS ProcessAccess;

        /// <summary>
        /// A cache of reflection information used to access private members of the <see cref="Process"/> class.
        /// </summary>
        [SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "This is unfortunately necessary as there is no other way to access these private members.")]
        private static class ReflectionCache
        {
            /// <summary>
            /// Gets the binding flags used to access private members of the <see cref="Process"/> class.
            /// </summary>
            private static readonly BindingFlags BindingFlags = BindingFlags.Instance | BindingFlags.NonPublic;

            /// <summary>
            /// The field that holds the identifier of the process, so that this still knows it once disposed of.
            /// </summary>
            internal static readonly FieldInfo ProcessIdField = typeof(Process).GetField("processId", BindingFlags) ?? typeof(Process).GetField("_processId", BindingFlags) ?? throw new InvalidOperationException("Failed to get the Process.processId field.");

            /// <summary>
            /// Gets the field that indicates whether this process has a valid process identifier, so that this still knows it once disposed of.
            /// </summary>
            internal static readonly FieldInfo HaveProcessIdField = typeof(Process).GetField("haveProcessId", BindingFlags) ?? typeof(Process).GetField("_haveProcessId", BindingFlags) ?? throw new InvalidOperationException("Failed to get the Process.haveProcessId field.");

            /// <summary>
            /// The method that gives a <see cref="Process"/> a handle to stand for.
            /// </summary>
            internal static readonly MethodInfo SetProcessHandleMethod = typeof(Process).GetMethod("SetProcessHandle", BindingFlags) ?? throw new InvalidOperationException("Failed to get the Process.SetProcessHandle method.");
        }
    }
}
