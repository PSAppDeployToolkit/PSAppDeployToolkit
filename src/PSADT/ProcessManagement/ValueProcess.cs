using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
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
        internal static ValueProcess Open(int processId)
        {
            return Open(processId, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
        }

        /// <summary>
        /// Opens the process with the given identifier for waiting on it to end.
        /// </summary>
        /// <remarks>Some processes refuse a wait while still allowing a limited query, and this asks for both, so it
        /// fails for one of those where <see cref="Open(int)"/> would not.</remarks>
        /// <param name="processId">The identifier of the process to open.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="processId"/> is not a valid identifier.</exception>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not wait on that process.</exception>
        internal static ValueProcess OpenToWait(int processId)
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
        internal static ValueProcess OpenToEnd(int processId)
        {
            return Open(processId, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);
        }

        /// <summary>
        /// Determines whether this is the same process as another.
        /// </summary>
        /// <param name="other">The process to compare against, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are the same process; otherwise, <see langword="false"/>.</returns>
        public bool Equals([NotNullWhen(true)] ValueProcess? other)
        {
            return ReferenceEquals(this, other) || (other is not null && ProcessIdValue == other.ProcessIdValue && CreationTimeValue == other.CreationTimeValue);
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
            return HashCode.Combine(ProcessIdValue, CreationTimeValue);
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
                return ProcessIdValue == process.Id && CreationTimeValue == process.StartTime.ToFileTime();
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
        private static ValueProcess Open(int processId, PROCESS_ACCESS_RIGHTS access)
        {
            // The handle is the process object's once it has been handed over, and disposing of that closes it. Until
            // then it is this method's to close, which is what the finally is for: nulling it out is the handover.
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
            SafeProcessHandle? hProcess = NativeMethods.OpenProcess(access, bInheritHandle: false, (uint)processId);
            try
            {
                ValueProcess process = FromHandle(hProcess); hProcess = null;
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
        /// <returns>The process, which the caller must dispose of.</returns>
        private static ValueProcess FromHandle(SafeProcessHandle hProcess)
        {
            ValueProcess process = new((int)NativeMethods.GetProcessId(hProcess), ProcessUtilities.GetCreationTime(hProcess));
            try
            {
                _ = SetProcessHandleMethod.Invoke(process, [hProcess]);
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
        private ValueProcess(int processId, long creationTime)
        {
            ProcessIdValue = processId;
            CreationTimeValue = creationTime;
        }

        /// <summary>
        /// The identifier of the process, kept so that this still knows it once disposed of.
        /// </summary>
        private readonly int ProcessIdValue;

        /// <summary>
        /// When the process started, as a file time, kept for the same reason.
        /// </summary>
        private readonly long CreationTimeValue;

        /// <summary>
        /// The method that gives a <see cref="Process"/> a handle to stand for.
        /// </summary>
        /// <remarks>The constructors that take one are private, and the only accessible one leaves the object
        /// standing for nothing, so this is the one way to build a <see cref="Process"/> around a handle this code
        /// opened itself. Everything the base class answers follows from the handle, including the identifier.</remarks>
        [SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "This is unfortunately deliberate as the CLR does not provide a way to associate a Process object with an existing handle.")]
        private static readonly MethodInfo SetProcessHandleMethod = typeof(Process).GetMethod("SetProcessHandle", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Failed to get the Process.SetProcessHandle method.");
    }
}
