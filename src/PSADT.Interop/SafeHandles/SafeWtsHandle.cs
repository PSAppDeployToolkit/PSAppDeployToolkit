using Windows.Win32;

namespace PSADT.Interop.SafeHandles
{
    /// <summary>
    /// Represents a safe handle for memory allocated by Windows Terminal Services (WTS) APIs, ensuring that the memory
    /// is released reliably.
    /// </summary>
    /// <remarks>This handle automatically releases the associated WTS memory when disposed or finalized,
    /// helping to prevent memory leaks when working with unmanaged resources returned by WTS API calls.</remarks>
    /// <param name="handle">The native pointer to the WTS-allocated memory to be managed by the handle.</param>
    /// <param name="length">The length, in bytes, of the memory region referenced by the handle.</param>
    /// <param name="ownsHandle">true to indicate that the handle is responsible for releasing the memory; otherwise, false.</param>
    internal sealed class SafeWtsHandle(nint handle, int length, bool ownsHandle) : SafeMemoryHandle<SafeWtsHandle>(handle, length, ownsHandle)
    {
        /// <summary>
        /// Releases the handle to the unmanaged WTS memory resource.
        /// </summary>
        /// <remarks>This method overrides the base implementation to ensure that the associated unmanaged
        /// memory is properly freed. If the handle is already set to its default value, no action is taken.</remarks>
        /// <returns>Always returns <see langword="true"/>, indicating that the handle has been released.</returns>
        protected override bool ReleaseHandle()
        {
            if (handle == default)
            {
                return true;
            }
            unsafe
            {
                PInvoke.WTSFreeMemory(NativeMethods.ToPointer(handle));
            }
            handle = default;
            return true;
        }
    }
}
