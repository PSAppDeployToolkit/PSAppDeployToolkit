using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.Foundation;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using PSADT.ProcessManagement;
using PSADT.Security;
using PSADT.Utilities;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.RemoteDesktop;
using Windows.Win32.System.Rpc;

namespace PSADT.TerminalServices
{
    /// <summary>
    /// A class to hold all information for a given WTS session.
    /// </summary>
    public sealed record class SessionInfo
    {
        /// <summary>
        /// Retrieves a read-only collection containing information about all active sessions on the current server.
        /// </summary>
        /// <remarks>This method enumerates all sessions available on the current server and returns their
        /// associated information. The returned collection is immutable and reflects the state of sessions at the time
        /// of the call. Subsequent changes to session state are not reflected in the returned list. A session that logs
        /// off while it is being read is left out.</remarks>
        /// <returns>A read-only list of <see cref="SessionInfo"/> objects, each representing the details of an active session.
        /// The list is empty if no active sessions are found.</returns>
        public static async ValueTask<IReadOnlyList<SessionInfo>> GetAsync()
        {
            return new ReadOnlyCollection<SessionInfo>(await GetAllAsync().ToListAsync(default).ConfigureAwait(false));
        }

        /// <summary>
        /// Retrieves information about a Terminal Services session with the specified session identifier.
        /// </summary>
        /// <param name="sessionId">The identifier of the session to retrieve information for.</param>
        /// <returns>A <see cref="SessionInfo"/> object containing details about the session if found; otherwise, <see
        /// langword="null"/>, as for a session that logs off while it is being read.</returns>
        public static ValueTask<SessionInfo?> GetAsync(uint sessionId)
        {
            return GetAllAsync(sessionId).FirstOrDefaultAsync(default);
        }

        /// <summary>
        /// Enumerates all active Windows Terminal Services (WTS) sessions and materializes the required data for each
        /// session.
        /// </summary>
        /// <remarks>This method queries various session attributes, including user identity, session
        /// state, client protocol, and idle time. Administrative privileges may be required to retrieve certain
        /// information, such as idle time for sessions other than the current user. A session that does not represent a
        /// valid user is passed over, as is one that logs off while it is being read.</remarks>
        /// <param name="sessionId">Optional session identifier to filter the results. If null, all sessions are returned.</param>
        /// <returns>An enumerable sequence of managed session snapshots created from the native session buffer.</returns>
        private static async IAsyncEnumerable<SessionInfo> GetAllAsync(uint? sessionId = null)
        {
            // Internal helpers for retrieving session information values.
            static string? GetString(uint sessionId, WTS_INFO_CLASS infoClass)
            {
                _ = NativeMethods.WTSQuerySessionInformation(sessionId, infoClass, out SafeWtsHandle pBuffer);
                using (pBuffer)
                {
                    return pBuffer.ReadNullTerminatedString();
                }
            }
            static T GetValue<T>(uint sessionId, WTS_INFO_CLASS infoClass) where T : unmanaged
            {
                _ = NativeMethods.WTSQuerySessionInformation(sessionId, infoClass, out SafeWtsHandle pBuffer);
                using (pBuffer)
                {
                    return pBuffer.AsReadOnlyStructure<T>();
                }
            }

            // Enumerate the sessions and process each session in the returned buffer.
            _ = NativeMethods.WTSEnumerateSessionsEx(out SafeWtsExHandle pSessionInfo);
            using (pSessionInfo)
            {
                bool pSessionInfoAddRef = false;
                try
                {
                    pSessionInfo.DangerousAddRef(ref pSessionInfoAddRef);
                    nint pSessionInfoPtr = pSessionInfo.DangerousGetHandle();
                    int objLength = Unsafe.SizeOf<WTS_SESSION_INFO_1W>();
                    int objCount = pSessionInfo.Length / objLength;
                    for (int i = 0; i < objCount; i++)
                    {
                        // Read the session's entry before anything is awaited.
                        ref readonly WTS_SESSION_INFO_1W wtsSessionInfo = ref pSessionInfoPtr.AsReadOnlyStructure<WTS_SESSION_INFO_1W>(objLength * i);
                        if (sessionId?.Equals(wtsSessionInfo.SessionId) is false || wtsSessionInfo.pUserName.ToString() is not string userName || string.IsNullOrWhiteSpace(userName))
                        {
                            continue;
                        }
                        uint wtsSessionId = wtsSessionInfo.SessionId;
                        Windows.Win32.System.RemoteDesktop.WTS_CONNECTSTATE_CLASS connectState = wtsSessionInfo.State;
                        string domainName = wtsSessionInfo.pDomainName.ToString();
                        string? pWinStationName = wtsSessionInfo.pSessionName.ToString();

                        // Set up an NTAccount object for the user first and foremost.
                        NTAccount ntAccount = new(domainName, userName);

                        // Set up the remaining session information values.
                        bool isCurrentSession = wtsSessionId == AccountUtilities.CallerSessionId;
                        bool isConsoleSession = wtsSessionId == PInvoke.WTSGetActiveConsoleSessionId();
                        bool isActiveUserSession = connectState is Windows.Win32.System.RemoteDesktop.WTS_CONNECTSTATE_CLASS.WTSActive;
                        bool isValidUserSession = isActiveUserSession || connectState is Windows.Win32.System.RemoteDesktop.WTS_CONNECTSTATE_CLASS.WTSDisconnected;
                        if (string.IsNullOrWhiteSpace(pWinStationName))
                        {
                            pWinStationName = null;
                        }

                        // Query the user's token and the session's details, passing over a session that has since logged off.
                        SecurityIdentifier sid; bool? isLocalAdmin = null;
                        ushort clientProtocolType; string? clientName; string? clientDirectory; uint? clientBuildNumber;
                        TimeSpan? idleTime; DateTime logonTime; DateTime? disconnectTime = null;
                        try
                        {
                            // Get the SID and whether the user is administrative.
                            if (ntAccount != AccountUtilities.CallerUsername)
                            {
                                using SafeAccessTokenHandle? hPrimaryToken = await TokenManager.TryGetUserPrimaryTokenAsync(wtsSessionId, ElevatedTokenType.HighestAvailable).ConfigureAwait(false);
                                if (hPrimaryToken is not null)
                                {
                                    sid = TokenUtilities.GetTokenSid(hPrimaryToken); isLocalAdmin = TokenUtilities.IsTokenAdministrative(hPrimaryToken);
                                }
                                else
                                {
                                    sid = (SecurityIdentifier)ntAccount.Translate(typeof(SecurityIdentifier));
                                }
                            }
                            else
                            {
                                sid = AccountUtilities.CallerSid; isLocalAdmin = AccountUtilities.CallerIsAdmin || CallerLinkedTokenIsAdministrative();
                            }

                            // Get the client and extended information.
                            clientProtocolType = GetValue<ushort>(wtsSessionId, WTS_INFO_CLASS.WTSClientProtocolType);
                            clientName = GetString(wtsSessionId, WTS_INFO_CLASS.WTSClientName);
                            clientDirectory = GetString(wtsSessionId, WTS_INFO_CLASS.WTSClientDirectory);
                            clientBuildNumber = (clientName is not null) ? GetValue<uint>(wtsSessionId, WTS_INFO_CLASS.WTSClientBuildNumber) : null;
                            _ = NativeMethods.WTSQuerySessionInformation(wtsSessionId, WTS_INFO_CLASS.WTSSessionInfoEx, out SafeWtsHandle pBuffer);
                            using (pBuffer)
                            {
                                ref readonly WTSINFOEXW wtsInfoEx = ref pBuffer.AsReadOnlyStructure<WTSINFOEXW>();
                                ref readonly WTSINFOEX_LEVEL1_W sessionInfo = ref wtsInfoEx.Data.WTSInfoExLevel1;
                                if (sessionInfo.DisconnectTime != 0 && !isActiveUserSession)
                                {
                                    disconnectTime = DateTime.FromFileTime(sessionInfo.DisconnectTime);
                                }
                                idleTime = DateTime.UtcNow - DateTime.FromFileTimeUtc(sessionInfo.LastInputTime);
                                logonTime = DateTime.FromFileTime(sessionInfo.LogonTime);
                            }
                        }
                        catch (FileNotFoundException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: (int)WIN32_ERROR.ERROR_FILE_NOT_FOUND })
                        {
                            continue;
                        }
                        catch (Win32Exception ex) when (ex.NativeErrorCode is (int)RPC_STATUS.RPC_S_INVALID_TAG)
                        {
                            continue;
                        }

                        // If there's an active console session and we've got the privileges, get the idle time via GetLastInputInfo().
                        if (isConsoleSession)
                        {
                            if (isCurrentSession)
                            {
                                idleTime = DesktopUtilities.GetLastInputTime();
                            }
                            else if (AccountUtilities.CallerIsAdmin && isValidUserSession)
                            {
                                try
                                {
                                    RunAsActiveUser user = new(ntAccount, sid, wtsSessionId, isLocalAdmin); await ClientServerPermissions.RemediateAsync(user).ConfigureAwait(false);
                                    using ProcessResult result = await ClientServerUtilities.StartClientOperationAsync(["/GetLastInputTime"], user).ConfigureAwait(false);
                                    idleTime = new(long.Parse(result.StdOut[0], CultureInfo.InvariantCulture));
                                }
                                catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or Win32Exception or UnauthorizedAccessException or ArgumentOutOfRangeException or FormatException or OverflowException)
                                {
                                    // A client that can't answer leaves the idle time unknown.
                                    idleTime = null;
                                }
                            }
                        }

                        // Instantiate a SessionInfo object and return it to the caller.
                        yield return new(
                            ntAccount,
                            sid,
                            userName,
                            domainName,
                            wtsSessionId,
                            pWinStationName,
                            connectState,
                            isCurrentSession,
                            isConsoleSession,
                            isActiveUserSession,
                            isValidUserSession,
                            pWinStationName is not "Services" and not "RDP-Tcp",
                            clientProtocolType is not 0,
                            isLocalAdmin,
                            logonTime,
                            idleTime,
                            disconnectTime,
                            clientName,
                            (WTS_PROTOCOL_TYPE)clientProtocolType,
                            clientDirectory,
                            clientBuildNumber
                        );
                    }
                }
                finally
                {
                    if (pSessionInfoAddRef)
                    {
                        pSessionInfo.DangerousRelease();
                    }
                }
            }
        }

        /// <summary>
        /// Gets whether the caller's linked token holds the Administrators group.
        /// </summary>
        /// <remarks>Only a filtered token has an elevated one linked to it.</remarks>
        /// <returns><see langword="true"/> if the caller's token is filtered and its linked token is administrative.</returns>
        private static bool CallerLinkedTokenIsAdministrative()
        {
            using SafeAccessTokenHandle hToken = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY);
            if (TokenUtilities.GetTokenInformation<TOKEN_ELEVATION_TYPE>(hToken, TOKEN_INFORMATION_CLASS.TokenElevationType) is not TOKEN_ELEVATION_TYPE.TokenElevationTypeLimited)
            {
                return false;
            }
            using SafeAccessTokenHandle hLinkedToken = TokenManager.GetLinkedToken(hToken);
            return TokenUtilities.IsTokenAdministrative(hLinkedToken);
        }

        /// <summary>
        /// Initializes a new instance of the SessionInfo class with details about a user session, including user
        /// identity, session state, client information, and administrative status.
        /// </summary>
        /// <param name="ntAccount">The NTAccount representing the user associated with the session. Cannot be null.</param>
        /// <param name="sid">The SecurityIdentifier (SID) for the user associated with the session. Cannot be null.</param>
        /// <param name="userName">The user name for the session. Cannot be null or empty.</param>
        /// <param name="domainName">The domain name for the user. Cannot be null or empty.</param>
        /// <param name="sessionId">The unique identifier for the session. Must be greater than zero.</param>
        /// <param name="sessionName">The name of the session, or null if not specified.</param>
        /// <param name="connectState">The current connection state of the session, as defined by the WTS_CONNECTSTATE_CLASS enumeration.</param>
        /// <param name="isCurrentSession">true if this session is the current session; otherwise, false.</param>
        /// <param name="isConsoleSession">true if this session is the console session; otherwise, false.</param>
        /// <param name="isActiveUserSession">true if this session is an active user session; otherwise, false.</param>
        /// <param name="isValidUserSession">true if this session is considered a valid user session; otherwise, false.</param>
        /// <param name="isUserSession">true if this session is a user session; otherwise, false.</param>
        /// <param name="isRdpSession">true if this session is a Remote Desktop Protocol (RDP) session; otherwise, false.</param>
        /// <param name="isLocalAdmin">true if the user is a local administrator; otherwise, false. Can be null if the status is unknown.</param>
        /// <param name="logonTime">The date and time when the user logged on to the session.</param>
        /// <param name="idleTime">The duration for which the session has been idle, or null if not available.</param>
        /// <param name="disconnectTime">The date and time when the session was disconnected, or null if the session is currently connected.</param>
        /// <param name="clientName">The name of the client computer associated with the session, or null if not available.</param>
        /// <param name="clientProtocolType">The protocol type used by the client to connect to the session, as defined by the WTS_PROTOCOL_TYPE
        /// enumeration.</param>
        /// <param name="clientDirectory">The directory path of the client, or null if not available. A path this runtime can't hold
        /// counts as not available.</param>
        /// <param name="clientBuildNumber">The build number of the client, or null if not available.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="userName"/> or <paramref name="domainName"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="userName"/> or <paramref name="domainName"/> is empty or white space, or if
        /// <paramref name="sessionName"/>, <paramref name="clientName"/> or <paramref name="clientDirectory"/> is given but empty or white space.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Minor Code Smell", "S3236:Caller information arguments should not be provided explicitly", Justification = "This is intentional as we're testing a parameter member.")]
        private SessionInfo(
            NTAccount ntAccount,
            SecurityIdentifier sid,
            string userName,
            string domainName,
            uint sessionId,
            string? sessionName,
            Windows.Win32.System.RemoteDesktop.WTS_CONNECTSTATE_CLASS connectState,
            bool isCurrentSession,
            bool isConsoleSession,
            bool isActiveUserSession,
            bool isValidUserSession,
            bool isUserSession,
            bool isRdpSession,
            bool? isLocalAdmin,
            DateTime logonTime,
            TimeSpan? idleTime,
            DateTime? disconnectTime,
            string? clientName,
            WTS_PROTOCOL_TYPE clientProtocolType,
            string? clientDirectory,
            uint? clientBuildNumber)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ntAccount.Value, nameof(ntAccount));
            ArgumentException.ThrowIfNullOrWhiteSpace(userName);
            ArgumentException.ThrowIfNullOrWhiteSpace(domainName);
            if (sessionName is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(sessionName);
            }
            if (clientName is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(clientName);
            }
            if (clientDirectory is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(clientDirectory);
                try
                {
                    ClientDirectoryValue = new FileInfo(clientDirectory).FullName;
                }
                catch (ArgumentException)
                {
                    // The client picks this path, and .NET Framework refuses some characters.
                }
                catch (NotSupportedException)
                {
                    // .NET Framework refuses a colon past the drive.
                }
                catch (PathTooLongException)
                {
                    // .NET Framework refuses a path past its length limit.
                }
            }
            NTAccount = ntAccount;
            SID = sid;
            UserName = userName;
            DomainName = domainName;
            SessionId = sessionId;
            SessionName = sessionName;
            ConnectState = (Interop.WTS_CONNECTSTATE_CLASS)connectState;
            IsCurrentSession = isCurrentSession;
            IsConsoleSession = isConsoleSession;
            IsActiveUserSession = isActiveUserSession;
            IsValidUserSession = isValidUserSession;
            IsUserSession = isUserSession;
            IsRdpSession = isRdpSession;
            IsLocalAdmin = isLocalAdmin;
            LogonTime = logonTime;
            IdleTime = idleTime;
            DisconnectTime = disconnectTime;
            ClientName = clientName;
            ClientProtocolType = clientProtocolType;
            ClientBuildNumber = clientBuildNumber;
        }

        /// <summary>
        /// Converts the current instance to a <see cref="RunAsActiveUser"/> object.
        /// </summary>
        /// <returns>A new <see cref="RunAsActiveUser"/> instance initialized with the current object.</returns>
        public RunAsActiveUser ToRunAsActiveUser()
        {
            return new(this);
        }

        /// <summary>
        /// The NTAccount for the session's user.
        /// </summary>
        public NTAccount NTAccount { get; }

        /// <summary>
        /// The SID for the session's user.
        /// </summary>
        public SecurityIdentifier SID { get; }

        /// <summary>
        /// The username for the session's user.
        /// </summary>
        public string UserName { get; }

        /// <summary>
        /// The domain name for the session's user.
        /// </summary>
        public string DomainName { get; }

        /// <summary>
        /// The Id of the session.
        /// </summary>
        public uint SessionId { get; }

        /// <summary>
        /// The session name for the session.
        /// </summary>
        public string? SessionName { get; }

        /// <summary>
        /// The connection state of the session.
        /// </summary>
        public Interop.WTS_CONNECTSTATE_CLASS ConnectState { get; }

        /// <summary>
        /// Whether the session is the current session of the caller.
        /// </summary>
        public bool IsCurrentSession { get; }

        /// <summary>
        /// Whether the session is a console session.
        /// </summary>
        public bool IsConsoleSession { get; }

        /// <summary>
        /// Whether the session is active or not.
        /// </summary>
        public bool IsActiveUserSession { get; }

        /// <summary>
        /// Whether the session's token can be used to create a process.
        /// </summary>
        public bool IsValidUserSession { get; }

        /// <summary>
        /// Whether the session is that of a user.
        /// </summary>
        public bool IsUserSession { get; }

        /// <summary>
        /// Whether the session is remote or local.
        /// </summary>
        public bool IsRdpSession { get; }

        /// <summary>
        /// Whether the user of the session is a local administrator.
        /// </summary>
        public bool? IsLocalAdmin { get; }

        /// <summary>
        /// The logon time of the session.
        /// </summary>
        public DateTime LogonTime { get; }

        /// <summary>
        /// How long the session has been idle for.
        /// </summary>
        public TimeSpan? IdleTime { get; }

        /// <summary>
        /// The last disconnection time of the session.
        /// </summary>
        public DateTime? DisconnectTime { get; }

        /// <summary>
        /// The name of the terminal server (workstation).
        /// </summary>
        public string? ClientName { get; }

        /// <summary>
        /// The protocol type of the session (console, RDP, etc).
        /// </summary>
        public WTS_PROTOCOL_TYPE ClientProtocolType { get; }

        /// <summary>
        /// The directory service providing the session.
        /// </summary>
        /// <remarks>Recorded as a path and rebuilt on each read. A <see cref="FileInfo"/> does not override
        /// equality, so holding one directly would make this record compare by reference and two descriptions of
        /// the same session would never match.</remarks>
        public FileInfo? ClientDirectory => ClientDirectoryValue is string clientDirectory ? new(clientDirectory) : null;

        /// <summary>
        /// The Windows NT build number of the client.
        /// </summary>
        public uint? ClientBuildNumber { get; }

        /// <summary>
        /// Returns a string that provides a detailed, multi-line summary of the current user session, including
        /// account, session, and client information.
        /// </summary>
        /// <remarks>This method is useful for logging or debugging purposes, as it provides a
        /// comprehensive overview of the session's attributes in a human-readable format.</remarks>
        /// <returns>A formatted string containing the values of key session properties, each on a separate line. The string
        /// includes NTAccount, SID, UserName, DomainName, SessionId, SessionName, ConnectState, IsCurrentSession,
        /// IsConsoleSession, IsActiveUserSession, IsValidUserSession, IsUserSession, IsRdpSession, IsLocalAdmin,
        /// LogonTime, IdleTime, DisconnectTime, ClientName, ClientProtocolType, ClientDirectory, and ClientBuildNumber.</returns>
        public override string ToString()
        {
            return string.Create(CultureInfo.InvariantCulture, $"NTAccount           : {NTAccount}{Environment.NewLine}SID                 : {SID}{Environment.NewLine}UserName            : {UserName}{Environment.NewLine}DomainName          : {DomainName}{Environment.NewLine}SessionId           : {SessionId}{Environment.NewLine}SessionName         : {SessionName}{Environment.NewLine}ConnectState        : {ConnectState}{Environment.NewLine}IsCurrentSession    : {IsCurrentSession}{Environment.NewLine}IsConsoleSession    : {IsConsoleSession}{Environment.NewLine}IsActiveUserSession : {IsActiveUserSession}{Environment.NewLine}IsValidUserSession  : {IsValidUserSession}{Environment.NewLine}IsUserSession       : {IsUserSession}{Environment.NewLine}IsRdpSession        : {IsRdpSession}{Environment.NewLine}IsLocalAdmin        : {IsLocalAdmin}{Environment.NewLine}LogonTime           : {LogonTime}{Environment.NewLine}IdleTime            : {IdleTime}{Environment.NewLine}DisconnectTime      : {DisconnectTime}{Environment.NewLine}ClientName          : {ClientName}{Environment.NewLine}ClientProtocolType  : {ClientProtocolType}{Environment.NewLine}ClientDirectory     : {ClientDirectory}{Environment.NewLine}ClientBuildNumber   : {ClientBuildNumber}");
        }

        /// <summary>
        /// The path recorded for <see cref="ClientDirectory"/>.
        /// </summary>
        private readonly string? ClientDirectoryValue;
    }
}
