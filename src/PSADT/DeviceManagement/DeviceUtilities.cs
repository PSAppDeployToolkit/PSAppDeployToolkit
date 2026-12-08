using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using PSADT.ProcessManagement;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;
using Windows.Win32.System.SystemInformation;

namespace PSADT.DeviceManagement
{
    /// <summary>
    /// Utility methods for the device itself: its microphone, setup state, uptime, domain, memory and restarts.
    /// </summary>
    public static class DeviceUtilities
    {
        /// <summary>
        /// Tests whether the microphone is in use on the current device.
        /// </summary>
        /// <returns><see langword="true"/> if the microphone is currently in use; otherwise, <see langword="false"/>.</returns>
        public static bool IsMicrophoneInUse()
        {
            // Get the default audio capture device (microphone).
            IMMDeviceEnumerator deviceEnumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                // Try to get the default audio endpoint for capture devices. If none exists, return false.
                IMMDevice microphoneDevice;
                try
                {
                    deviceEnumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eConsole, out microphoneDevice);
                }
                catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490))
                {
                    // Windows answers E_NOTFOUND when there's no capture device.
                    return false;
                }

                // Activate the session manager for the capture device and enumerate through each session.
                try
                {
                    Guid iid = typeof(IAudioSessionManager2).GUID;
                    microphoneDevice.Activate(in iid, CLSCTX.CLSCTX_INPROC_SERVER, pActivationParams: null, out object sessionManager);
                    try
                    {
                        IAudioSessionEnumerator sessionEnumerator = ((IAudioSessionManager2)sessionManager).GetSessionEnumerator();
                        try
                        {
                            sessionEnumerator.GetCount(out int sessionCount);
                            for (int i = 0; i < sessionCount; i++)
                            {
                                // Check if the session state is active.
                                sessionEnumerator.GetSession(i, out IAudioSessionControl sessionControl);
                                try
                                {
                                    sessionControl.GetState(out AudioSessionState state);
                                    if (state is AudioSessionState.AudioSessionStateActive)
                                    {
                                        return true;
                                    }
                                }
                                finally
                                {
                                    _ = Marshal.FinalReleaseComObject(sessionControl);
                                }
                            }
                            return false;
                        }
                        finally
                        {
                            _ = Marshal.FinalReleaseComObject(sessionEnumerator);
                        }
                    }
                    finally
                    {
                        _ = Marshal.FinalReleaseComObject(sessionManager);
                    }
                }
                finally
                {
                    _ = Marshal.FinalReleaseComObject(microphoneDevice);
                }
            }
            finally
            {
                _ = Marshal.FinalReleaseComObject(deviceEnumerator);
            }
        }

        /// <summary>
        /// Determines whether the system's Out-Of-Box Experience (OOBE) has been completed.
        /// </summary>
        /// <remarks>This method queries the underlying operating system to check the OOBE status. Ensure
        /// that the system is in a valid state before invoking this method.</remarks>
        /// <returns>Returns <see langword="true"/> if the OOBE process is complete; otherwise, <see langword="false"/>.</returns>
        public static bool IsOOBEComplete()
        {
            _ = NativeMethods.OOBEComplete(out BOOL isOobeComplete);
            return isOobeComplete;
        }

        /// <summary>
        /// Reboots the computer and terminates this process.
        /// </summary>
        /// <param name="shutdownReasonText">An optional string that specifies the reason for the shutdown, which will be logged in the system event log. If <see langword="null"/>, no reason will be logged.</param>
        /// <param name="noForceCloseApps">Whether to omit shutdown.exe's '/f' switch, which is otherwise passed to force running applications closed without forewarning users. When <see langword="true"/>, an application with unsaved work can block the restart.</param>
        /// <exception cref="ArgumentException">Thrown if <paramref name="shutdownReasonText"/> is empty or white space.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the attempt to restart the computer fails or if shutdown.exe returns a non-zero exit code.</exception>
        /// <exception cref="InvalidProgramException">Thrown if the 'Environment.Exit()' method does not terminate the process as expected.</exception>
        [SuppressMessage("Blocker Code Smell", "S1147:Exit methods should not be called", Justification = "This code deliberately short circuits to exit.")]
        [DoesNotReturn]
        internal static async ValueTask RestartComputerAsync(string? shutdownReasonText, bool noForceCloseApps = false)
        {
            List<string> argumentList = noForceCloseApps ? ["/r", "/t", "0"] : ["/r", "/f", "/t", "0"];
            if (shutdownReasonText is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(shutdownReasonText);
                argumentList.AddRange(["/c", shutdownReasonText]);
            }
            using (ProcessResult result = await (ProcessManager.LaunchAsync(new(Path.Join(Environment.SystemDirectory, "shutdown.exe"), argumentList, Environment.SystemDirectory, denyUserTermination: true, createNoWindow: true)) ?? throw new InvalidOperationException("Failed to launch shutdown.exe to restart the computer.")).ConfigureAwait(false))
            {
                if (result.ExitCode is not 0)
                {
                    throw new InvalidOperationException("Failed to restart the computer. Shutdown.exe returned a non-zero exit code.");
                }
                Environment.Exit(result.ExitCode);
            }
            throw new InvalidProgramException("The 'Environment.Exit()' method did not terminate the process as expected.");
        }

        /// <summary>
        /// Retrieves the system uptime.
        /// </summary>
        /// <remarks>The system uptime is calculated based on the number of milliseconds elapsed since the
        /// system was started.</remarks>
        /// <returns>A <see cref="TimeSpan"/> representing the duration for which the system has been running since the last
        /// restart.</returns>
        public static TimeSpan GetSystemUptime()
        {
            return TimeSpan.FromMilliseconds(PInvoke.GetTickCount64());
        }

        /// <summary>
        /// Retrieves the system boot time by calculating the difference between the current time and the system uptime.
        /// </summary>
        /// <remarks>Worked out in UTC and only then made local, so a daylight saving change since boot does not move it.</remarks>
        /// <returns>A <see cref="DateTime"/> representing the date and time when the system was last booted.</returns>
        public static DateTime GetSystemBootTime()
        {
            return (DateTime.UtcNow - GetSystemUptime()).ToLocalTime();
        }

        /// <summary>
        /// Retrieves the current domain join status and associated domain or workgroup name of the local computer.
        /// </summary>
        /// <returns>A <see cref="DomainStatus"/> object containing the join status and the name of the domain or workgroup the
        /// computer is joined to.</returns>
        public static DomainStatus GetDomainStatus()
        {
            _ = NativeMethods.NetGetJoinInformation(out SafeNetApiBufferFreeHandle nameBuffer, out Windows.Win32.NetworkManagement.NetManagement.NETSETUP_JOIN_STATUS bufferType);
            using (nameBuffer)
            {
                return new((NETSETUP_JOIN_STATUS)bufferType, nameBuffer.ToStringUni());
            }
        }

        /// <summary>
        /// Retrieves the total amount of physical memory installed on the system, in bytes.
        /// </summary>
        /// <returns>The total physical memory, in bytes, available on the system.</returns>
        public static ulong GetTotalSystemMemory()
        {
            _ = NativeMethods.GlobalMemoryStatusEx(out MEMORYSTATUSEX lpBuffer);
            return lpBuffer.ullTotalPhys;
        }
    }
}
