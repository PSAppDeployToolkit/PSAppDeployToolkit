#-----------------------------------------------------------------------------
#
# MARK: Module Constants
#
#-----------------------------------------------------------------------------

# Anchored on $PSScriptRoot because .NET file APIs resolve a relative path against the process working
# directory, which the Set-Location some test files perform does not move.
New-Variable -Name ModuleRoot -Option Constant -Value ([System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, '..', '..', '..', 'PSAppDeployToolkit')))
New-Variable -Name ModuleManifest -Option Constant -Value ([System.IO.Path]::Combine($Script:ModuleRoot, 'PSAppDeployToolkit.psd1'))

# The current user's uninstall key, which Get-ADTApplication searches alongside the two machine ones, so
# tests can write entries without elevation. Held in both forms, as reg.exe needs the unqualified one.
New-Variable -Name ADTTestApplicationRoot -Option Constant -Value 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
New-Variable -Name ADTTestApplicationRootNative -Option Constant -Value 'HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
New-Variable -Name ADTTestApplicationPrefix -Option Constant -Value 'ADTTestApplication'
New-Variable -Name ADTTestVariablePrefix -Option Constant -Value 'ADTTestVariable'

# Each name carries its run's process and start time.
$currentProcess = [System.Diagnostics.Process]::GetCurrentProcess()
try
{
    New-Variable -Name ADTTestApplicationRunPrefix -Option Constant -Value ('{0}_{1}_{2:x}_' -f $Script:ADTTestApplicationPrefix, $PID, $currentProcess.StartTime.ToFileTimeUtc())
    New-Variable -Name ADTTestVariableRunPrefix -Option Constant -Value ('{0}_{1}_{2:x}_' -f $Script:ADTTestVariablePrefix, $PID, $currentProcess.StartTime.ToFileTimeUtc())
}
finally
{
    $currentProcess.Dispose()
    Remove-Variable -Name currentProcess
}


#-----------------------------------------------------------------------------
#
# MARK: Import-ADTModuleUnderTest
#
#-----------------------------------------------------------------------------

function Import-ADTModuleUnderTest
{
    <#
    .SYNOPSIS
        Ensures the PSAppDeployToolkit module under test is loaded in the current runspace.

    .DESCRIPTION
        The `Import-ADTModuleUnderTest` function imports the module only when it is not already loaded, because a forced reload costs roughly six seconds and Pester runs every test file in the one runspace.

        Call it from both `BeforeDiscovery` and `BeforeAll` in any file whose discovery enumerates something from the module, as discovery runs before `BeforeAll` does.

    .PARAMETER Force
        Removes and reimports the module even when it is already loaded. Use this only in files that mutate the module's internal `$Module` state, so the next file starts from a clean module.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Import-ADTModuleUnderTest

        Imports the module if it is not already loaded, and does nothing otherwise.

    .EXAMPLE
        Import-ADTModuleUnderTest -Force

        Removes any loaded copy of the module and reimports it.
    #>

    [CmdletBinding()]
    param
    (
        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$Force
    )

    # A module loaded from somewhere else entirely is not the one under test, so treat that as a miss.
    $loaded = Get-Module -Name PSAppDeployToolkit
    if (!$Force -and $loaded -and $loaded.ModuleBase.Equals($Script:ModuleRoot, [System.StringComparison]::OrdinalIgnoreCase))
    {
        return
    }

    if ($loaded)
    {
        # A test that mocks Exit-ADTInvocation never reaches the Close-ADTClientServerInstance inside it, so
        # the client is left running and holds a handle on the module's own binaries. Closed here, because a
        # forced reload is where module state is meant to be discarded.
        & $loaded { if (Test-ADTClientServerActive) { Close-ADTClientServerInstance -InformationAction SilentlyContinue -ErrorAction Stop } }
        Remove-Module -ModuleInfo $loaded -Force
    }

    # -Global because Import-Module called from inside a module otherwise imports into that module's own
    # session state, leaving the module invisible to the test file that asked for it.
    Import-Module -Name $Script:ModuleManifest -Force -Global
}


#-----------------------------------------------------------------------------
#
# MARK: Test-ADTCallerElevated
#
#-----------------------------------------------------------------------------

function Test-ADTCallerElevated
{
    <#
    .SYNOPSIS
        Tests whether the current session is running elevated.

    .DESCRIPTION
        The `Test-ADTCallerElevated` function reports whether the caller holds the built-in Administrator role, so that tests requiring elevation can be skipped rather than failed on a session that does not.

        Gate with `-Skip:` on the result of this function rather than with `#Requires -RunAsAdministrator`, which fails the container instead of skipping it and therefore fails the build.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.Boolean

        Returns $true when the caller is elevated, otherwise $false.

    .EXAMPLE
        Test-ADTCallerElevated

        Returns $true when the current session is elevated.
    #>

    [CmdletBinding()]
    [OutputType([System.Boolean])]
    param
    (
    )

    # Deliberately not the module's own Test-ADTCallerIsAdmin. That function is itself under test, and
    # gating tests on the code they cover would let a regression in it silently skip its own coverage.
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    try
    {
        return [System.Security.Principal.WindowsPrincipal]::new($identity).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
    }
    finally
    {
        $identity.Dispose()
    }
}


#-----------------------------------------------------------------------------
#
# MARK: Get-ADTCallerSid
#
#-----------------------------------------------------------------------------

function Get-ADTCallerSid
{
    <#
    .SYNOPSIS
        Gets the SID of the account the tests are running as.

    .DESCRIPTION
        The `Get-ADTCallerSid` function returns the security identifier of the caller, without leaving the identity it was read from open. `WindowsIdentity` holds a token handle and is disposable, which a test asking for a SID inline has no way of honouring.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.Security.Principal.SecurityIdentifier

        Returns the caller's SID.

    .EXAMPLE
        Get-ADTCallerSid

        Returns the SID of the account running the tests.
    #>

    [CmdletBinding()]
    [OutputType([System.Security.Principal.SecurityIdentifier])]
    param
    (
    )

    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    try
    {
        return $identity.User
    }
    finally
    {
        $identity.Dispose()
    }
}


#-----------------------------------------------------------------------------
#
# MARK: Get-ADTCallerAccountName
#
#-----------------------------------------------------------------------------

function Get-ADTCallerAccountName
{
    <#
    .SYNOPSIS
        Gets the unqualified name of the account the tests are running as.

    .DESCRIPTION
        The `Get-ADTCallerAccountName` function returns the account name without its domain, resolved from the caller's own token. Not `$env:USERNAME`, which is not the same thing for every account: a process running as LocalSystem carries the machine account in that variable where its token names it SYSTEM.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.String

        Returns the caller's account name, without a domain.

    .EXAMPLE
        Get-ADTCallerAccountName

        Returns the name of the account running the tests.
    #>

    [CmdletBinding()]
    [OutputType([System.String])]
    param
    (
    )

    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    try
    {
        return $identity.Name.Split('\')[-1]
    }
    finally
    {
        $identity.Dispose()
    }
}


#-----------------------------------------------------------------------------
#
# MARK: Get-ADTCallerProcessPath
#
#-----------------------------------------------------------------------------

function Get-ADTCallerProcessPath
{
    <#
    .SYNOPSIS
        Gets the path to the executable hosting the tests.

    .DESCRIPTION
        The `Get-ADTCallerProcessPath` function returns the file name of the current process's main module, without leaving the `Process` it was read from open. `Process` is disposable, which a test reading the path inline has no way of honouring.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.String

        Returns the full path to the host executable.

    .EXAMPLE
        Get-ADTCallerProcessPath

        Returns the path of the executable running the tests.
    #>

    [CmdletBinding()]
    [OutputType([System.String])]
    param
    (
    )

    $process = [System.Diagnostics.Process]::GetCurrentProcess()
    try
    {
        return $process.MainModule.FileName
    }
    finally
    {
        $process.Dispose()
    }
}


#-----------------------------------------------------------------------------
#
# MARK: Test-ADTCallerOwnsItsSession
#
#-----------------------------------------------------------------------------

function Test-ADTCallerOwnsItsSession
{
    <#
    .SYNOPSIS
        Tests whether the caller is the user signed into the session it runs in.

    .DESCRIPTION
        The `Test-ADTCallerOwnsItsSession` function compares the logon SID of the session's window station with the caller's own. A caller started through runas has a logon of its own, as does LocalSystem. It reads neither through the module. The module's own session tests can be gated on it.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.Boolean

        Returns `$true` if the caller's logon is the one the session belongs to.

    .EXAMPLE
        Test-ADTCallerOwnsItsSession

        Returns `$false` when the tests run through runas as somebody other than the signed-in user.
    #>

    [CmdletBinding()]
    [OutputType([System.Boolean])]
    param
    (
    )

    # Written for the C# 5 compiler that Add-Type uses in Windows PowerShell.
    # Only the first call compiles it.
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace PSADT.Pester
{
    public static class SessionLogon
    {
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcessWindowStation();

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool GetUserObjectInformationW(IntPtr hObj, int nIndex, byte[] pvInfo, int nLength, out int lpnLengthNeeded);

        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr TokenHandle, int TokenInformationClass, IntPtr TokenInformation, int TokenInformationLength, out int ReturnLength);

        public static SecurityIdentifier GetWindowStationLogonSid()
        {
            // UOI_USER_SID gives the logon of the user signed into the session.
            IntPtr station = GetProcessWindowStation();
            int length;
            GetUserObjectInformationW(station, 4, null, 0, out length);
            if (length == 0)
            {
                return null;
            }
            byte[] buffer = new byte[length];
            return GetUserObjectInformationW(station, 4, buffer, length, out length) ? new SecurityIdentifier(buffer, 0) : null;
        }

        public static SecurityIdentifier GetCallerLogonSid()
        {
            // TokenLogonSid gives TOKEN_GROUPS, a count and then the logon SID.
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                int length;
                GetTokenInformation(identity.Token, 28, IntPtr.Zero, 0, out length);
                if (length == 0)
                {
                    return null;
                }
                IntPtr buffer = Marshal.AllocHGlobal(length);
                try
                {
                    return GetTokenInformation(identity.Token, 28, buffer, length, out length) && Marshal.ReadInt32(buffer) > 0
                        ? new SecurityIdentifier(Marshal.ReadIntPtr(buffer, IntPtr.Size))
                        : null;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
    }
}
'@

    # Both are read natively. WindowsIdentity's groups leave the logon SID out.
    $sessionLogon = [PSADT.Pester.SessionLogon]::GetWindowStationLogonSid()
    return ($null -ne $sessionLogon) -and $sessionLogon.Equals([PSADT.Pester.SessionLogon]::GetCallerLogonSid())
}


#-----------------------------------------------------------------------------
#
# MARK: Resolve-ADTParameterName
#
#-----------------------------------------------------------------------------

function Resolve-ADTParameterName
{
    <#
    .SYNOPSIS
        Resolves a parameter name or alias to the name the command declares it under.

    .DESCRIPTION
        The `Resolve-ADTParameterName` function maps whichever spelling a caller would use at the command line onto the declared name, so that the rest of these helpers can match on one form. Names, aliases and the unambiguous abbreviations of either are all accepted, as they all are on the command line. Anything else throws, so that a parameter named wrongly in a test fails as the mistake it is rather than quietly changing what the test asks.
    #>

    [CmdletBinding()]
    [OutputType([System.String])]
    param
    (
        [Parameter(Mandatory = $true)]
        [System.Management.Automation.CommandInfo]$Command,

        [Parameter(Mandatory = $true)]
        [System.String]$Name
    )

    # An exact name or alias first, since either beats an abbreviation that could reach further.
    if ($Command.Parameters.ContainsKey($Name))
    {
        return $Command.Parameters.$Name.Name
    }
    foreach ($parameter in $Command.Parameters.Values)
    {
        if ($parameter.Aliases -contains $Name)
        {
            return $parameter.Name
        }
    }

    # Then an abbreviation, which the binder takes as long as only one parameter answers to it.
    $abbreviated = [System.Collections.Generic.List[System.String]]::new()
    foreach ($parameter in $Command.Parameters.Values)
    {
        foreach ($spelling in @($parameter.Name) + @($parameter.Aliases))
        {
            if ($spelling.StartsWith($Name, [System.StringComparison]::OrdinalIgnoreCase))
            {
                $abbreviated.Add($parameter.Name)
                break
            }
        }
    }
    if ($abbreviated.Count -eq 1)
    {
        return $abbreviated[0]
    }
    throw "The command [$($Command.Name)] has no parameter answering to [$Name]$(if ($abbreviated.Count) { ", which is ambiguous between ['$([System.String]::Join("', '", $abbreviated))']" })."
}


#-----------------------------------------------------------------------------
#
# MARK: Test-ADTMandatoryParameter
#
#-----------------------------------------------------------------------------

function Test-ADTMandatoryParameter
{
    <#
    .SYNOPSIS
        Tests whether a command declares a parameter as mandatory.

    .DESCRIPTION
        The `Test-ADTMandatoryParameter` function reports whether every parameter set that declares the named parameter declares it as mandatory.

        Ask this rather than calling the command and leaving the parameter out. A host able to prompt does exactly that when a mandatory parameter is missing, so a test written the other way round hangs the run waiting on input instead of failing, and only passes at all in a host that cannot prompt. `build.ps1` runs in a console that can.

    .PARAMETER Command
        The command to examine. Pass `Get-Command` output, obtaining it from inside `InModuleScope` for a command the module does not export.

    .PARAMETER Parameter
        The name of the parameter to examine.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.Boolean

        Returns $true when every parameter set declaring the parameter declares it as mandatory, otherwise $false.

    .EXAMPLE
        Test-ADTMandatoryParameter -Command (Get-Command Register-ADTDll) -Parameter FilePath

        Returns $true, since a library to register has to be named.
    #>

    [CmdletBinding()]
    [OutputType([System.Boolean])]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [System.Management.Automation.CommandInfo]$Command,

        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [System.String]$Parameter
    )

    # One ParameterAttribute per parameter set the parameter appears in, so all of them have to agree.
    $declarations = $Command.Parameters.(Resolve-ADTParameterName -Command $Command -Name $Parameter).Attributes.Where({ $_ -is [System.Management.Automation.ParameterAttribute] })
    return !!$declarations -and !$declarations.Where({ !$_.Mandatory })
}


#-----------------------------------------------------------------------------
#
# MARK: Test-ADTParameterSetSatisfied
#
#-----------------------------------------------------------------------------

function Test-ADTParameterSetSatisfied
{
    <#
    .SYNOPSIS
        Tests whether naming a given set of parameters is enough to resolve a call to one of a command's parameter sets.

    .DESCRIPTION
        The `Test-ADTParameterSetSatisfied` function reports whether any one of a command's parameter sets both accepts every parameter named and has every one of its own mandatory parameters among them. That is what PowerShell asks when it resolves a call, so a $false answer means the call cannot proceed as written.

        Ask this rather than making the call and seeing it refused. A host able to prompt asks for whatever mandatory parameter is still missing instead of failing, so a test written the other way round hangs the run waiting on input, and only passes at all in a host that cannot prompt. `build.ps1` runs in a console that can.

        Use this where the claim is about the shape of a call - that nothing satisfies it, or that two parameters do not go together. Use `Test-ADTMandatoryParameter` where the claim is about one parameter being required.

    .PARAMETER Command
        The command to examine. Pass `Get-Command` output, obtaining it from inside `InModuleScope` for a command the module does not export.

    .PARAMETER Parameter
        The names of the parameters the call names. Omit for a call that names none.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.Boolean

        Returns $true when some parameter set is satisfied by exactly these parameters, otherwise $false.

    .EXAMPLE
        Test-ADTParameterSetSatisfied -Command (Get-Command Dismount-ADTWimFile)

        Returns $false, since either the mount path or the image path has to be named.

    .EXAMPLE
        Test-ADTParameterSetSatisfied -Command (Get-Command Send-ADTKeys) -Parameter WindowTitle

        Returns $false, since naming a window still leaves the keys to send unnamed.
    #>

    [CmdletBinding()]
    [OutputType([System.Boolean])]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [System.Management.Automation.CommandInfo]$Command,

        [Parameter(Mandatory = $false)]
        [ValidateNotNullOrEmpty()]
        [System.String[]]$Parameter = @()
    )

    # Resolved up front so that the matching below compares one spelling against another, and so that a
    # parameter named wrongly in a test fails as the mistake it is rather than disqualifying every set and
    # reading as a call that cannot resolve.
    $named = $Parameter | & { process { Resolve-ADTParameterName -Command $Command -Name $_ } }

    foreach ($parameterSet in $Command.ParameterSets)
    {
        # Both halves of what the binder asks: the set has to accept everything named, and everything it
        # insists on has to be named.
        $accepted = !$named.Where({ $parameterSet.Parameters.Name -notcontains $_ })
        $supplied = !$parameterSet.Parameters.Where({ $_.IsMandatory }).Where({ $named -notcontains $_.Name })
        if ($accepted -and $supplied)
        {
            return $true
        }
    }
    return $false
}


#-----------------------------------------------------------------------------
#
# MARK: Initialize-ADTTestModule
#
#-----------------------------------------------------------------------------

function Initialize-ADTTestModule
{
    <#
    .SYNOPSIS
        Initialises the module under test with its log output redirected.

    .DESCRIPTION
        The `Initialize-ADTTestModule` function initialises the module and repoints its log, temp and cache directories at a location of the caller's choosing, so that opening a session writes under `TestDrive` rather than anywhere on the machine.

        Each path is set in both its ordinary and its no-admin-rights form, because the module picks between them on whether the caller is elevated, and a test should not write somewhere different depending on how it was run.

        Host logging is turned off as well, so a session's banner does not interleave itself through the test output. A test that needs to see that output can turn it back on for itself.

        The logging settings the tests expect are set to the module's defaults. Machine policy would otherwise change them.

        Call `Import-ADTModuleUnderTest -Force` afterwards to discard the state this leaves behind.

    .PARAMETER Path
        The directory to write logs, temporary files and cached content into, normally `TestDrive`.

    .PARAMETER RegistryPath
        The registry key to write under, normally something below `TestRegistry`. Supply this in any test that reaches something persisting to the registry, such as deferral history, which otherwise writes to the machine's real toolkit key.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Initialize-ADTTestModule -Path $TestDrive

        Initialises the module and keeps everything a session writes on the test's own drive.
    #>

    [CmdletBinding()]
    param
    (
        [Parameter(Mandatory = $true)]
        [System.String]$Path,

        [Parameter(Mandatory = $false)]
        [System.String]$RegistryPath
    )

    Initialize-ADTModule -InformationAction SilentlyContinue -ErrorAction Stop

    & (Get-Module -Name PSAppDeployToolkit) {
        $config = Get-ADTConfig -ErrorAction Stop
        $toolkit = $config.Toolkit
        foreach ($setting in 'LogPath', 'LogPathNoAdminRights', 'TempPath', 'TempPathNoAdminRights', 'CachePath', 'CachePathNoAdminRights')
        {
            $toolkit.$setting = [System.IO.Path]::Combine($args[0], $setting.Replace('NoAdminRights', [System.String]::Empty))
        }
        $toolkit.LogWriteToHost = $false

        # These are the module's defaults, whatever machine policy says.
        $toolkit.CompressLogs = $toolkit.LogDebugMessage = $false
        $toolkit.LogToSubfolder = $toolkit.LogToHierarchy = $toolkit.PathsBasedOnSystemContext = $false
        $toolkit.LogStyle = 'CMTrace'
        $config.MSI.LogPath = $config.MSI.LogPathNoAdminRights = $null

        if (![System.String]::IsNullOrWhiteSpace($args[1]))
        {
            $toolkit.RegPath = $toolkit.RegPathNoAdminRights = $args[1]
        }
    } $Path $RegistryPath
}


#-----------------------------------------------------------------------------
#
# MARK: Close-ADTTestSessions
#
#-----------------------------------------------------------------------------

function Close-ADTTestSessions
{
    <#
    .SYNOPSIS
        Closes every deployment session a test left open, failing rather than hanging if one will not close.

    .DESCRIPTION
        The `Close-ADTTestSessions` function closes the active session until none is left, as a test's teardown needs to. A close that never takes its session off the stack would otherwise go round forever, stalling the run where it should fail a test, so after ten closes it gives up and throws.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Close-ADTTestSessions

        Closes every session still open.
    #>

    [CmdletBinding()]
    param
    (
    )

    for ($closes = 0; Test-ADTSessionActive; $closes++)
    {
        if ($closes -ge 10)
        {
            throw 'Sessions were still open after ten closes.'
        }
        Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
    }
}


#-----------------------------------------------------------------------------
#
# MARK: New-ADTTestApplicationName
#
#-----------------------------------------------------------------------------

function New-ADTTestApplicationName
{
    <#
    .SYNOPSIS
        Invents a name for an application entry no machine could already carry.

    .DESCRIPTION
        The `New-ADTTestApplicationName` function returns a display name suffixed with a GUID, so that an entry written under it can never collide with, or be mistaken for, software installed on the machine, and a search for it can only find what the test itself created.

        Pass the result to `New-ADTTestApplicationEntry` to write the entry, and to `Get-ADTTestUninstallCommand` to build an uninstall program that removes it.

    .PARAMETER Suffix
        Text to append after the generated name, for a test needing the name to match something. Supply `Security Update` to have the entry read as a Microsoft update, for instance.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.String

        Returns the invented display name.

    .EXAMPLE
        New-ADTTestApplicationName

        Returns a name such as `ADTTestApplication_4242_1dc5f0e9a3b2c10_5f2b1c9e4a7d4f0e8b3c6a1d2e5f8091`.
    #>

    [CmdletBinding()]
    [OutputType([System.String])]
    param
    (
        [Parameter(Mandatory = $false)]
        [System.String]$Suffix
    )

    # The prefix is what the cleanup matches on, so it has to be the leading text and never vary. A GUID in
    # 'N' form is hex, so appending one cannot introduce anything the update and hotfix filter looks for.
    $suffixText = if ($PSBoundParameters.ContainsKey('Suffix'))
    {
        " $Suffix"
    }
    return "$script:ADTTestApplicationRunPrefix$([System.Guid]::NewGuid().ToString('N'))$suffixText"
}


#-----------------------------------------------------------------------------
#
# MARK: New-ADTTestApplicationEntry
#
#-----------------------------------------------------------------------------

function New-ADTTestApplicationEntry
{
    <#
    .SYNOPSIS
        Writes an installed application entry for a test to find.

    .DESCRIPTION
        The `New-ADTTestApplicationEntry` function writes an uninstall entry under the current user's own hive, which `Get-ADTApplication` searches alongside the two machine ones. Writing there is what lets a test exercise finding and removing an application without elevation and without touching anything outside the user running it.

        `DisplayName` is always written, as it is what the search keys off. Everything else is up to the caller, with integers written as DWORDs to match the real flags.

        Clean up with `Remove-ADTTestApplicationEntries`, which every test file writing entries should call from an `AfterEach`.

    .PARAMETER Name
        The entry's name, from `New-ADTTestApplicationName`. Used as both the key name and the display name.

    .PARAMETER Values
        The registry values to write alongside the display name, such as `QuietUninstallString` or `SystemComponent`.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = Get-ADTTestUninstallCommand -Name $name }

        Writes an entry whose uninstall program removes the entry itself.
    #>

    [CmdletBinding()]
    param
    (
        [Parameter(Mandatory = $true)]
        [System.String]$Name,

        [Parameter(Mandatory = $false)]
        [System.Collections.Hashtable]$Values = @{}
    )

    $null = New-Item -Path "$script:ADTTestApplicationRoot\$Name" -Force
    $null = New-ItemProperty -LiteralPath "$script:ADTTestApplicationRoot\$Name" -Name DisplayName -Value $Name -PropertyType String -Force
    foreach ($value in $Values.GetEnumerator())
    {
        $null = New-ItemProperty -LiteralPath "$script:ADTTestApplicationRoot\$Name" -Name $value.Key -Value $value.Value -PropertyType $(if ($value.Value -is [System.Int32]) { 'DWord' } else { 'String' }) -Force
    }
}


#-----------------------------------------------------------------------------
#
# MARK: Get-ADTTestUninstallCommand
#
#-----------------------------------------------------------------------------

function Get-ADTTestUninstallCommand
{
    <#
    .SYNOPSIS
        Builds an uninstall program that removes the entry naming it.

    .DESCRIPTION
        The `Get-ADTTestUninstallCommand` function returns a command line suitable for an entry's `UninstallString` or `QuietUninstallString`, which removes the entry it was written to. That is what an uninstaller does, and it is what lets a test assert a real removal rather than a mocked one while leaving nothing behind.

        `reg.exe` is asked to do the removal as it is on every machine and needs nothing set up.

    .PARAMETER Name
        The entry to remove, from `New-ADTTestApplicationName`.

    .PARAMETER Unqualified
        Name the program without saying where it lives, for a test covering resolution against the search path. A command line written to the registry is not obliged to spell out the path, and most do not.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.String

        Returns the command line.

    .EXAMPLE
        Get-ADTTestUninstallCommand -Name $name

        Returns a command line that removes the entry called $name.
    #>

    [CmdletBinding()]
    [OutputType([System.String])]
    param
    (
        [Parameter(Mandatory = $true)]
        [System.String]$Name,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$Unqualified
    )

    return "$(if ($Unqualified) { 'cmd.exe' } else { [System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'cmd.exe') }) /c reg.exe delete `"$script:ADTTestApplicationRootNative\$Name`" /f"
}


#-----------------------------------------------------------------------------
#
# MARK: Get-ADTTestApplicationKeyPath
#
#-----------------------------------------------------------------------------

function Get-ADTTestApplicationKeyPath
{
    <#
    .SYNOPSIS
        Returns the registry path of a test's application entry.

    .DESCRIPTION
        The `Get-ADTTestApplicationKeyPath` function gives back the path the entry is written to, so that a test needing to name that key, such as one supplying its own arguments to an uninstall program, does not restate the uninstall key itself.

    .PARAMETER Name
        The entry to name, from `New-ADTTestApplicationName`.

    .PARAMETER Native
        Return the path in the form `reg.exe` understands, rather than the drive-qualified form the registry provider takes.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.String

        Returns the entry's registry path.

    .EXAMPLE
        Get-ADTTestApplicationKeyPath -Name $name -Native

        Returns a path such as `HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ADTTestApplication...`.
    #>

    [CmdletBinding()]
    [OutputType([System.String])]
    param
    (
        [Parameter(Mandatory = $true)]
        [System.String]$Name,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$Native
    )

    return "$(if ($Native) { $script:ADTTestApplicationRootNative } else { $script:ADTTestApplicationRoot })\$Name"
}


#-----------------------------------------------------------------------------
#
# MARK: Test-ADTTestApplicationEntry
#
#-----------------------------------------------------------------------------

function Test-ADTTestApplicationEntry
{
    <#
    .SYNOPSIS
        Tests whether a test's application entry is still there.

    .DESCRIPTION
        The `Test-ADTTestApplicationEntry` function reports whether the entry is present, which is how a test asserts that a removal happened, or that something declined to remove it.

    .PARAMETER Name
        The entry to look for, from `New-ADTTestApplicationName`.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.Boolean

        Returns $true while the entry is present, otherwise $false.

    .EXAMPLE
        Test-ADTTestApplicationEntry -Name $name

        Returns $false once the entry has been removed.
    #>

    [CmdletBinding()]
    [OutputType([System.Boolean])]
    param
    (
        [Parameter(Mandatory = $true)]
        [System.String]$Name
    )

    return Test-Path -LiteralPath "$script:ADTTestApplicationRoot\$Name"
}


#-----------------------------------------------------------------------------
#
# MARK: Remove-ADTTestApplicationEntries
#
#-----------------------------------------------------------------------------

function Remove-ADTTestApplicationEntries
{
    <#
    .SYNOPSIS
        Removes every application entry this run's tests have written, and any an ended run left behind.

    .DESCRIPTION
        The `Remove-ADTTestApplicationEntries` function removes the entries by the prefix they all carry, rather than by names a test recorded, so that a test which fell over before it could clean up still leaves nothing on the machine.

        Each name also carries the process that wrote it and when that process started. Another run's entries are left alone while that process is still running, so runs going at once do not delete each other's entries part way through a test.

        Call it from an `AfterEach` in every test file writing entries, and from `AfterAll` as well.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Remove-ADTTestApplicationEntries

        Removes every entry written by any test in the run.
    #>

    [CmdletBinding()]
    param
    (
    )

    $runPattern = [System.Text.RegularExpressions.Regex]::new("^$([System.Text.RegularExpressions.Regex]::Escape($script:ADTTestApplicationPrefix))_(\d+)_([0-9a-f]+)_")
    foreach ($entry in @(Get-ChildItem -LiteralPath $script:ADTTestApplicationRoot -ErrorAction Ignore))
    {
        $name = $entry.PSChildName
        if (!$name.StartsWith($script:ADTTestApplicationPrefix))
        {
            continue
        }

        # Another run's entry stays while the process that wrote it is still running.
        if (!$name.StartsWith($script:ADTTestApplicationRunPrefix) -and ($run = $runPattern.Match($name)).Success -and (Test-ADTTestRunActive -Run $run))
        {
            continue
        }
        Remove-Item -LiteralPath $entry.PSPath -Recurse -Force
    }
}


#-----------------------------------------------------------------------------
#
# MARK: New-ADTTestVariableName
#
#-----------------------------------------------------------------------------

function New-ADTTestVariableName
{
    <#
    .SYNOPSIS
        Invents a name for an environment variable a test sets.

    .DESCRIPTION
        The `New-ADTTestVariableName` function returns a name carrying this run's process and start time and ending in a GUID, so `Remove-ADTTestVariables` can sweep away any user-scope variable a test left behind.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.String

        Returns the invented name.

    .EXAMPLE
        New-ADTTestVariableName

        Returns a name such as `ADTTestVariable_4242_1dc5f0e9a3b2c10_5f2b1c9e4a7d4f0e8b3c6a1d2e5f8091`.
    #>

    [CmdletBinding()]
    [OutputType([System.String])]
    param
    (
    )

    return "$script:ADTTestVariableRunPrefix$([System.Guid]::NewGuid().ToString('N'))"
}


#-----------------------------------------------------------------------------
#
# MARK: Remove-ADTTestVariables
#
#-----------------------------------------------------------------------------

function Remove-ADTTestVariables
{
    <#
    .SYNOPSIS
        Removes every user-scope environment variable this run's tests set, and any an ended run left behind.

    .DESCRIPTION
        The `Remove-ADTTestVariables` function removes the variables by the prefix their names carry, so a test which fell over before it could clean up leaves nothing behind. Another run's variables stay while the process that set them is still running. Variables named the older way, `ADTTest` and a GUID with no run, go too.

        The values are taken straight out of the user's environment key, without the broadcast that announces a change.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Remove-ADTTestVariables

        Removes every user-scope variable set by any test in the run.
    #>

    [CmdletBinding()]
    param
    (
    )

    $runPattern = [System.Text.RegularExpressions.Regex]::new("^$([System.Text.RegularExpressions.Regex]::Escape($script:ADTTestVariablePrefix))_(\d+)_([0-9a-f]+)_")
    $environment = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
    if (!$environment)
    {
        return
    }
    try
    {
        foreach ($name in [PSADT.Utilities.RegistryUtilities]::GetValueNames($environment))
        {
            if ($name -cmatch '^ADTTest[0-9a-f]{32}$')
            {
                $environment.DeleteValue($name, $false)
                continue
            }
            if (!$name.StartsWith($script:ADTTestVariablePrefix))
            {
                continue
            }

            # Another run's variable stays while the process that set it is still running.
            if (!$name.StartsWith($script:ADTTestVariableRunPrefix) -and ($run = $runPattern.Match($name)).Success -and (Test-ADTTestRunActive -Run $run))
            {
                continue
            }
            $environment.DeleteValue($name, $false)
        }
    }
    finally
    {
        $environment.Dispose()
    }
}


#-----------------------------------------------------------------------------
#
# MARK: Test-ADTTestRunActive
#
#-----------------------------------------------------------------------------

function Test-ADTTestRunActive
{
    <#
    .SYNOPSIS
        Tests whether the run a name was made in is still going.

    .DESCRIPTION
        The `Test-ADTTestRunActive` function reads the process and start time a run's prefix carries, and answers true while that process is still running.

    .PARAMETER Run
        The match of a run's prefix, holding the process ID and then its start time as hex.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.Boolean

        Returns whether the run is still going.

    .EXAMPLE
        Test-ADTTestRunActive -Run $runPattern.Match($name)

        Returns whether the run that made the name is still going.
    #>

    [CmdletBinding()]
    [OutputType([System.Boolean])]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateNotNull()]
        [System.Text.RegularExpressions.Match]$Run
    )

    $writer = Get-Process -Id $Run.Groups[1].Value -ErrorAction Ignore
    if (!$writer)
    {
        return $false
    }
    try
    {
        # A start time this run can't read comes back as null.
        $startTime = $writer.StartTime
        return ($null -eq $startTime) -or ($startTime.ToFileTimeUtc() -eq [System.Convert]::ToInt64($Run.Groups[2].Value, 16))
    }
    finally
    {
        $writer.Dispose()
    }
}


#-----------------------------------------------------------------------------
#
# MARK: Assert-ADTTestBoolean
#
#-----------------------------------------------------------------------------

function Assert-ADTTestBoolean
{
    <#
    .SYNOPSIS
        Asserts that a command answered with exactly one Boolean of the given value.

    .DESCRIPTION
        The `Assert-ADTTestBoolean` function fails unless exactly one object came down the pipeline, and it is a Boolean equal to `-Expected`. Pester's `-BeTrue` and `-BeFalse` also pass a truthy or falsy object of any type, several objects, or none at all.

    .PARAMETER Expected
        The value the answer should have.

    .PARAMETER InputObject
        An object the command wrote.

    .INPUTS
        System.Object

        You can pipe the command's output to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Test-ADTSessionActive | Assert-ADTTestBoolean -Expected $false

        Fails unless the command answered with one `$false`.
    #>

    [CmdletBinding()]
    param
    (
        [Parameter(Mandatory = $true)]
        [System.Boolean]$Expected,

        [Parameter(Mandatory = $false, ValueFromPipeline = $true)]
        [AllowNull()]
        [System.Object]$InputObject
    )

    begin
    {
        $answers = [System.Collections.Generic.List[System.Object]]::new()
    }

    process
    {
        $answers.Add($InputObject)
    }

    end
    {
        $answers.Count | Should -Be 1 -Because 'the command should answer once'
        $answers[0] | Should -BeOfType ([System.Boolean])
        $answers[0] | Should -Be $Expected
    }
}


#-----------------------------------------------------------------------------
#
# MARK: Start-ADTTestSuspendedProcess
#
#-----------------------------------------------------------------------------

function Start-ADTTestSuspendedProcess
{
    <#
    .SYNOPSIS
        Creates a process from a real image without ever letting it run.

    .DESCRIPTION
        The `Start-ADTTestSuspendedProcess` function creates a process suspended, with the given arguments on its command line, and never resumes it. The kernel describes it as it would any other process, so it stands in for one a function looks for by name or command line, with nothing renamed and nothing run.

        Dispose of what this returns to terminate the process. It is also ended once this PowerShell process has gone, however it went, as each one is put in a job that ends what it holds once its only handle closes.

        Its `CountOtherHandles()` method counts the handles this PowerShell process holds to the process besides its own, which shows whether a function under test has closed the ones it opened.

    .PARAMETER FilePath
        The image to create the process from.

    .PARAMETER ArgumentList
        The arguments to put on its command line, after the quoted image path. Without them, the command line is the quoted image path alone.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        PSADT.Pester.SuspendedProcess

        Returns the process, which is terminated once disposed of.

    .EXAMPLE
        Start-ADTTestSuspendedProcess -FilePath "$env:SystemRoot\System32\msiexec.exe" -ArgumentList '/i Pester.msi'

        Creates an msiexec whose command line says it is installing Pester.msi.
    #>

    [CmdletBinding()]
    [OutputType('PSADT.Pester.SuspendedProcess')]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [System.String]$FilePath,

        [Parameter(Mandatory = $false)]
        [ValidateNotNullOrEmpty()]
        [System.String]$ArgumentList
    )

    Add-ADTTestNativeType
    return [PSADT.Pester.SuspendedProcess]::Start($FilePath, $ArgumentList)
}


#-----------------------------------------------------------------------------
#
# MARK: Add-ADTTestHelperProcess
#
#-----------------------------------------------------------------------------

function Add-ADTTestHelperProcess
{
    <#
    .SYNOPSIS
        Ends a process a test started once this PowerShell process has gone, however it went.

    .DESCRIPTION
        The `Add-ADTTestHelperProcess` function puts the process in the job that `Start-ADTTestSuspendedProcess` puts its processes in, which ends what it holds once its only handle, held for the life of this PowerShell process, closes. Whatever the process starts from then on goes in the job too.

        Call it straight after starting the process, so that the process is in the job before it can start anything of its own.

    .PARAMETER Process
        The process to put in the job, as returned by `Start-Process -PassThru` or `[System.Diagnostics.Process]::Start()`.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Add-ADTTestHelperProcess -Process (Start-Process -FilePath "$env:SystemRoot\System32\notepad.exe" -PassThru)

        Starts Notepad, which ends once this PowerShell process has gone.
    #>

    [CmdletBinding()]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateNotNull()]
        [System.Diagnostics.Process]$Process
    )

    Add-ADTTestNativeType
    [PSADT.Pester.HelperProcessJob]::Add($Process.Handle)
}


#-----------------------------------------------------------------------------
#
# MARK: Enter-ADTTestLock
#
#-----------------------------------------------------------------------------

function Enter-ADTTestLock
{
    <#
    .SYNOPSIS
        Waits for a lock that test runs going at once take turns over, and takes it.

    .DESCRIPTION
        The `Enter-ADTTestLock` function takes the named mutex that runs going at once use to keep off something they share, such as the machine's fonts or the client/server operation reports.

        A lock that a killed run left held is taken as it stands. A run that holds it past the timeout fails this one with a message naming the lock.

        Give the lock back with `Exit-ADTTestLock` from the same thread, as a mutex belongs to the thread that took it.

    .PARAMETER Name
        The lock's name, starting with `Global\` so that runs in other sessions take turns too.

    .PARAMETER Timeout
        How long to wait for another run to let the lock go. The default is five minutes.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.Threading.Mutex

        The taken lock, for `Exit-ADTTestLock`.

    .EXAMPLE
        $lock = Enter-ADTTestLock -Name 'Global\PSADT.Tests.Fonts'

        Waits for the font lock and takes it.
    #>

    [CmdletBinding()]
    [OutputType([System.Threading.Mutex])]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [System.String]$Name,

        [Parameter(Mandatory = $false)]
        [System.TimeSpan]$Timeout = [System.TimeSpan]::FromMinutes(5)
    )

    $lock = [System.Threading.Mutex]::new($false, $Name)
    $taken = $false
    try
    {
        try
        {
            $taken = $lock.WaitOne($Timeout)
        }
        catch [System.Threading.AbandonedMutexException]
        {
            # A run that was killed left it held, and it is now this one's.
            $taken = $true
        }
        if (!$taken)
        {
            throw [System.TimeoutException]::new("Another test run held the lock [$Name] for more than $Timeout.")
        }
        return $lock
    }
    finally
    {
        if (!$taken)
        {
            $lock.Dispose()
        }
    }
}


#-----------------------------------------------------------------------------
#
# MARK: Exit-ADTTestLock
#
#-----------------------------------------------------------------------------

function Exit-ADTTestLock
{
    <#
    .SYNOPSIS
        Gives back a lock taken with `Enter-ADTTestLock`.

    .DESCRIPTION
        The `Exit-ADTTestLock` function lets the lock go for the next run and disposes of it. Call it from the thread that took the lock.

    .PARAMETER Lock
        The lock `Enter-ADTTestLock` returned.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Exit-ADTTestLock -Lock $lock

        Lets the lock go for the next run.
    #>

    [CmdletBinding()]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateNotNull()]
        [System.Threading.Mutex]$Lock
    )

    try
    {
        $Lock.ReleaseMutex()
    }
    finally
    {
        $Lock.Dispose()
    }
}


#-----------------------------------------------------------------------------
#
# MARK: Enter-ADTTestTimeZone
#
#-----------------------------------------------------------------------------

function Enter-ADTTestTimeZone
{
    <#
    .SYNOPSIS
        Moves this process's cached local time zone ten hours ahead of universal time.

    .DESCRIPTION
        The `Enter-ADTTestTimeZone` function replaces the local time zone this process has cached, as clearing the cache does once the machine's zone has changed. Only this process is affected, and the machine's settings are left alone.

        A local time ten hours ahead tells a local measurement from a universal one, which a machine on universal time can't. The zone keeps no daylight saving, so its offset never moves.

        `[System.DateTime]::Now` still follows the machine's own zone, which Windows answers directly. Only conversions use this one, such as parsing a time ending in `Z` or calling `ToUniversalTime()`.

        Put the machine's own zone back with `Exit-ADTTestTimeZone`, in a `finally` block.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Enter-ADTTestTimeZone

        Moves the local zone ten hours ahead of universal time.
    #>

    [CmdletBinding()]
    param
    (
    )

    # The field holding the zone is named differently on .NET Framework.
    $cachedData = [System.TimeZoneInfo].GetField('s_cachedData', [System.Reflection.BindingFlags]'Static, NonPublic').GetValue($null)
    $localTimeZone = $cachedData.GetType().GetField('_localTimeZone', [System.Reflection.BindingFlags]'Instance, NonPublic')
    if (!$localTimeZone)
    {
        $localTimeZone = $cachedData.GetType().GetField('m_localTimeZone', [System.Reflection.BindingFlags]'Instance, NonPublic')
    }
    if (!$localTimeZone)
    {
        throw 'The cached local time zone could not be found.'
    }
    $localTimeZone.SetValue($cachedData, [System.TimeZoneInfo]::CreateCustomTimeZone('PSADT.Tests.AheadOfUtc', [System.TimeSpan]::FromHours(10), 'PSADT.Tests.AheadOfUtc', 'PSADT.Tests.AheadOfUtc'))
}


#-----------------------------------------------------------------------------
#
# MARK: Exit-ADTTestTimeZone
#
#-----------------------------------------------------------------------------

function Exit-ADTTestTimeZone
{
    <#
    .SYNOPSIS
        Puts back the machine's own time zone after `Enter-ADTTestTimeZone`.

    .DESCRIPTION
        The `Exit-ADTTestTimeZone` function clears this process's cached time zones, which makes it read the machine's own zone again.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Exit-ADTTestTimeZone

        Puts the machine's own zone back.
    #>

    [CmdletBinding()]
    param
    (
    )

    [System.TimeZoneInfo]::ClearCachedData()
}


#-----------------------------------------------------------------------------
#
# MARK: Add-ADTTestNativeType
#
#-----------------------------------------------------------------------------

function Add-ADTTestNativeType
{
    <#
    .SYNOPSIS
        Compiles the native types behind the process helpers.

    .DESCRIPTION
        The `Add-ADTTestNativeType` function compiles the job and the suspended process that `Start-ADTTestSuspendedProcess` and `Add-ADTTestHelperProcess` are built on.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Add-ADTTestNativeType

        Compiles the types, unless this PowerShell process already has.
    #>

    [CmdletBinding()]
    param
    (
    )

    # Written for the C# 5 compiler that Add-Type uses in Windows PowerShell.
    # Only the first call compiles it.
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace PSADT.Pester
{
    public static class HelperProcessJob
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int JobObjectInformationClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInformation, int cbJobObjectInformationLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private static readonly object jobLock = new object();

        private static IntPtr job;

        public static void Add(IntPtr hProcess)
        {
            if (!AssignProcessToJobObject(GetJob(), hProcess))
            {
                throw new Win32Exception();
            }
        }

        // A job that ends its processes when its only handle closes.
        // This process holds that handle until it exits.
        private static IntPtr GetJob()
        {
            lock (jobLock)
            {
                if (job == IntPtr.Zero)
                {
                    IntPtr created = CreateJobObjectW(IntPtr.Zero, null);
                    if (created == IntPtr.Zero)
                    {
                        throw new Win32Exception();
                    }
                    JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    limits.BasicLimitInformation.LimitFlags = 0x00002000;
                    if (!SetInformationJobObject(created, 9, ref limits, Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION))))
                    {
                        Win32Exception failure = new Win32Exception();
                        CloseHandle(created);
                        throw failure;
                    }
                    job = created;
                }
                return job;
            }
        }
    }

    public sealed class SuspendedProcess : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct STARTUPINFO
        {
            public int cb;
            public IntPtr lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public uint dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessW(string lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr ProcessHandle, int ProcessInformationClass, byte[] ProcessInformation, int ProcessInformationLength, out int ReturnLength);

        [DllImport("ntdll.dll")]
        private static extern int RtlNtStatusToDosError(int Status);

        [DllImport("kernelbase.dll")]
        private static extern bool CompareObjectHandles(IntPtr hFirstObjectHandle, IntPtr hSecondObjectHandle);

        private PROCESS_INFORMATION processInformation;

        private SuspendedProcess(PROCESS_INFORMATION processInformation)
        {
            this.processInformation = processInformation;
        }

        public uint Id
        {
            get { return processInformation.dwProcessId; }
        }

        public static SuspendedProcess Start(string filePath, string arguments)
        {
            STARTUPINFO startupInfo = new STARTUPINFO();
            startupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            PROCESS_INFORMATION processInformation;
            if (!CreateProcessW(filePath, new StringBuilder("\"" + filePath + "\"" + (string.IsNullOrEmpty(arguments) ? string.Empty : " " + arguments)), IntPtr.Zero, IntPtr.Zero, false, 0x00000004, IntPtr.Zero, null, ref startupInfo, out processInformation))
            {
                throw new Win32Exception();
            }
            SuspendedProcess process = new SuspendedProcess(processInformation);
            try
            {
                HelperProcessJob.Add(processInformation.hProcess);
            }
            catch
            {
                process.Dispose();
                throw;
            }
            return process;
        }

        // Counts the handles this PowerShell process holds to the process, besides this one's own.
        // They come from a snapshot of the handle table.
        public int CountOtherHandles()
        {
            if (processInformation.hProcess == IntPtr.Zero)
            {
                throw new ObjectDisposedException(GetType().FullName);
            }

            // Sized by a query given only the header, with room for handles opened before the second.
            int headerSize = 2 * IntPtr.Size;
            int length;
            int status = NtQueryInformationProcess(new IntPtr(-1), 51, new byte[headerSize], headerSize, out length);
            if (status != unchecked((int)0xC0000004))
            {
                throw new Win32Exception(RtlNtStatusToDosError(status));
            }
            byte[] snapshot = new byte[length * 5 / 4];
            status = NtQueryInformationProcess(new IntPtr(-1), 51, snapshot, snapshot.Length, out length);
            if (status < 0)
            {
                throw new Win32Exception(RtlNtStatusToDosError(status));
            }

            // Each entry starts with its handle, followed by two pointer-sized counts and four ULONGs.
            long handleCount = IntPtr.Size == 8 ? BitConverter.ToInt64(snapshot, 0) : BitConverter.ToInt32(snapshot, 0);
            int entrySize = (3 * IntPtr.Size) + 16;
            int others = 0;
            for (long i = 0; i < handleCount; i++)
            {
                int offset = headerSize + (int)(i * entrySize);
                IntPtr handle = IntPtr.Size == 8 ? new IntPtr(BitConverter.ToInt64(snapshot, offset)) : new IntPtr(BitConverter.ToInt32(snapshot, offset));
                if (handle != processInformation.hProcess && CompareObjectHandles(handle, processInformation.hProcess))
                {
                    others++;
                }
            }
            return others;
        }

        public void Dispose()
        {
            if (processInformation.hProcess == IntPtr.Zero)
            {
                return;
            }
            TerminateProcess(processInformation.hProcess, 1);
            WaitForSingleObject(processInformation.hProcess, 30000);
            CloseHandle(processInformation.hThread);
            CloseHandle(processInformation.hProcess);
            processInformation = new PROCESS_INFORMATION();
        }
    }
}
'@
}


#-----------------------------------------------------------------------------
#
# MARK: Module Exports
#
#-----------------------------------------------------------------------------

Export-ModuleMember -Function Import-ADTModuleUnderTest, Test-ADTCallerElevated, Get-ADTCallerSid, Get-ADTCallerAccountName, Get-ADTCallerProcessPath, Test-ADTCallerOwnsItsSession, Test-ADTMandatoryParameter, Test-ADTParameterSetSatisfied, Initialize-ADTTestModule, Close-ADTTestSessions, Get-ADTTestApplicationKeyPath, New-ADTTestApplicationName, New-ADTTestApplicationEntry, Get-ADTTestUninstallCommand, Test-ADTTestApplicationEntry, Remove-ADTTestApplicationEntries, New-ADTTestVariableName, Remove-ADTTestVariables, Assert-ADTTestBoolean, Start-ADTTestSuspendedProcess, Add-ADTTestHelperProcess, Enter-ADTTestLock, Exit-ADTTestLock, Enter-ADTTestTimeZone, Exit-ADTTestTimeZone
