#-----------------------------------------------------------------------------
#
# MARK: Block-ADTAppExecution
#
#-----------------------------------------------------------------------------

function Block-ADTAppExecution
{
    <#
    .SYNOPSIS
        Block the execution of an application(s).

    .DESCRIPTION
        The `Block-ADTAppExecution` function is called when you pass the `-BlockExecution` parameter to the `Show-ADTInstallationWelcome` function. It does the following:

        1) Checks for an existing scheduled task from a previous failed installation attempt where apps were blocked and if found, calls the `Unblock-ADTAppExecution` function to remove that block first.
        2) Stores the message to show in the machine's volatile client/server registry key, so the block ends at the next reboot.
        3) Creates a scheduled task to remove the block at startup in case the script is terminated uncleanly. The task runs the toolkit's own unblocking code, encoded on its command line.
        4) Sets the "Image File Execution Options" `Debugger` value for the specified process(s) to the client/server launcher. A `Debugger` value already there is replaced, and unblocking doesn't restore it.
        5) When a blocked application is started, the launcher displays a custom message to the user to indicate that execution of the application has been blocked while the installation is in progress. The text of this message can be customized in the `strings.psd1` file.

    .PARAMETER Processes
        Name of the process or processes separated by commas. A name holding a wildcard blocks only the processes it matches that are running when the block is set, as Windows blocks a program by its exact name.

    .PARAMETER WindowLocation
        The location of the dialog on the screen.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not generate any output.

    .EXAMPLE
        Block-ADTAppExecution -Processes ('winword','excel')

        This example blocks the execution of Microsoft Word and Excel.

    .NOTES
        An active ADT session is required to use this function.

        It is used when the `-BlockExecution` parameter is specified with the `Show-ADTInstallationWelcome` function to block applications.

        This function supports the `-WhatIf` and `-Confirm` parameters for testing changes before applying them.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Block-ADTAppExecution

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Block-ADTAppExecution.ps1
    #>

    [CmdletBinding(SupportsShouldProcess = $true)]
    param
    (
        [Parameter(Mandatory = $true, HelpMessage = 'Specify process names, separated by commas.')]
        [Alias('ProcessName')]
        [ValidateNotNullOrEmpty()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [PSADT.ProcessManagement.ProcessDefinition[]]$Processes,

        [Parameter(Mandatory = $false, HelpMessage = 'The location of the dialog on the screen.')]
        [ValidateNotNullOrEmpty()]
        [PSADT.UserInterface.DialogPosition]$WindowLocation
    )

    begin
    {
        # Confirm we've got an active session before proceeding.
        try
        {
            $adtSession = Get-ADTSession
        }
        catch
        {
            $PSCmdlet.ThrowTerminatingError($_)
        }

        # Initialise function.
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
        $adtEnv = Get-ADTEnvironmentTable
        $adtConfig = Get-ADTConfig

        # Initialise the string table.
        $sessionState = if ($adtSession)
        {
            $adtSession.DeployAppScriptSessionState
        }
        if ($null -eq $sessionState)
        {
            $sessionState = $PSCmdlet.SessionState
        }
        $adtStrings = Get-ADTStringTable -SessionState $sessionState
    }

    process
    {
        # Bypass if no Admin rights.
        if (!$adtEnv.IsAdmin)
        {
            Write-ADTLogEntry -Message "Bypassing Function [$($MyInvocation.MyCommand.Name)], because [User: $($adtEnv.ProcessNTAccount)] is not admin."
            return
        }
        Write-ADTLogEntry -Message "Preparing to block execution of the following processes: ['$([System.String]::Join("', '", $Processes.Name))']."

        try
        {
            try
            {
                # Clean up any previous state that might be lingering.
                # Escape the task name to match it literally.
                $taskName = $adtEnv.InvalidScheduledTaskNameCharsRegExPattern.Replace("$($adtEnv.appDeployToolkitName)_$($adtSession.InstallName)_BlockedApps", [System.String]::Empty)
                if (($task = Get-ScheduledTask -TaskName ([System.Management.Automation.WildcardPattern]::Escape($taskName)) -ErrorAction Ignore) -and $PSCmdlet.ShouldProcess("Scheduled Task [$taskName]", 'Clean up previous block'))
                {
                    Write-ADTLogEntry -Message "Scheduled task [$taskName] already exists, running [Unblock-ADTAppExecution] to clean up previous state."
                    Unblock-ADTAppExecution -Tasks $task
                }

                # Configure the appropriate permissions for the client/server process.
                if (!(Test-ADTClientServerActive))
                {
                    if (!($runAsActiveUser = Get-ADTClientServerUser))
                    {
                        Write-ADTLogEntry -Message "There is no active logged on user. Verifying client/server access permissions using [BUILTIN\Users]."
                        $usersSid = [System.Security.Principal.SecurityIdentifier]::new([System.Security.Principal.WellKnownSidType]::BuiltinUsersSid, $null)
                        $usersNtAccount = $usersSid.Translate([System.Security.Principal.NTAccount]); $usersSessionId = [System.UInt32]::MaxValue
                        Set-ADTClientServerFilePermissions -User ([PSADT.Foundation.RunAsActiveUser]::new($usersNtAccount, $usersSid, $usersSessionId, $false))
                    }
                    else
                    {
                        Set-ADTClientServerFilePermissions -User $runAsActiveUser
                    }
                }

                # Build out hashtable of parameters needed to construct the dialog.
                $dialogOptions = @{
                    AppTitle = $adtSession.InstallTitle
                    Subtitle = $adtStrings.BlockExecutionText.Subtitle.($adtSession.DeploymentType.ToString())
                    AppIconImage = $adtConfig.Assets.Logo
                    AppIconDarkImage = $adtConfig.Assets.LogoDark
                    AppBannerImage = $adtConfig.Assets.Banner
                    AppTaskbarIconImage = $adtConfig.Assets.TaskbarIcon
                    DialogTopMost = $true
                    Language = Get-ADTStringLanguage
                    MinimizeWindows = $false
                    DialogExpiryDuration = [System.TimeSpan]::FromSeconds($adtConfig.UI.DefaultTimeout)
                    MessageText = $adtStrings.BlockExecutionText.Message.($adtSession.DeploymentType.ToString())
                    ButtonRightText = [PSADT.UserInterface.BlockExecution]::ButtonText
                    Icon = [PSADT.UserInterface.DialogSystemIcon]::Warning
                }
                if (!$PSBoundParameters.ContainsKey('WindowLocation'))
                {
                    $dialogOptions.Add('DialogPosition', ([PSADT.UserInterface.DialogPosition]::BottomRight, [PSADT.UserInterface.DialogPosition]::Center)[$adtConfig.UI.DialogStyle -eq 'Fluent'])
                }
                else
                {
                    $dialogOptions.Add('DialogPosition', $WindowLocation)
                }
                if ($null -ne $adtConfig.UI.FluentAccentColor)
                {
                    $dialogOptions.Add('FluentAccentColor', $adtConfig.UI.FluentAccentColor)
                }
                if ($null -ne $adtConfig.UI.FluentAccentColorDark)
                {
                    $dialogOptions.Add('FluentAccentColorDark', $adtConfig.UI.FluentAccentColorDark)
                }
                if ($null -ne $adtConfig.UI.FluentAccentColorExact)
                {
                    $dialogOptions.Add('FluentAccentColorExact', [System.Boolean]$adtConfig.UI.FluentAccentColorExact)
                }
                $dialogOptions = New-ADTDialogOptionsObject -Type ([PSADT.UserInterface.DialogOptions.CustomDialogOptions]) -Data $dialogOptions

                # Set up dictionary that we'll serialise and store in the registry as it's too long to pass on the command line.
                $blockExecArgs = [System.Collections.Generic.Dictionary[System.String, System.String]]::new()
                $blockExecArgs.Add('Options', [PSADT.ClientServer.DataSerialization]::SerializeToString($dialogOptions))
                $blockExecArgs.Add('DialogType', [PSADT.UserInterface.DialogType]::CustomDialog.ToString())
                $blockExecArgs.Add('DialogStyle', $adtConfig.UI.DialogStyle)

                # Store the block's command in the registry, past IFEO's 255-character limit.
                # The key is volatile, ending the block at the next reboot.
                $blockExecRegPath = [PSADT.Foundation.ClientServerUtilities]::MachineDataRegistryPath; $blockExecRegName = [PSADT.UserInterface.BlockExecution]::RegistryKeyName
                $blockExecDbgPath = "`"$([PSADT.Foundation.ClientServerUtilities]::ClientLauncherCompatiblePath)`" /ShowModalDialog -BlockExecution True"

                # If the IFEO path is > 255 characters, warn about it and bomb out.
                if ($blockExecDbgPath.Length -gt 255)
                {
                    Write-ADTLogEntry -Message "The generated block execution command of [$blockExecDbgPath] exceeds the maximum allowable length of 255 characters; unable to block execution." -Severity Warning
                    return
                }
                # The client reads the command from the 64-bit view, whatever this host's bitness.
                Write-ADTLogEntry -Message "Storing the block execution command in [$blockExecRegPath]."
                if ($PSCmdlet.ShouldProcess("$blockExecRegPath\$blockExecRegName", 'Set registry value'))
                {
                    $machineKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
                    try
                    {
                        # The stable parent is made first, apart from the volatile key.
                        $machineKey.CreateSubKey(([PSADT.Foundation.ClientServerUtilities]::MachineRegistryPath -replace '^HKEY_LOCAL_MACHINE\\')).Dispose()
                        $blockExecRegKey = $machineKey.CreateSubKey(($blockExecRegPath -replace '^HKEY_LOCAL_MACHINE\\'), [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Microsoft.Win32.RegistryOptions]::Volatile)
                        try
                        {
                            $blockExecRegKey.SetValue($blockExecRegName, [PSADT.ClientServer.DataSerialization]::SerializeToString([System.Collections.ObjectModel.ReadOnlyDictionary[System.String, System.String]]$blockExecArgs), [Microsoft.Win32.RegistryValueKind]::String)
                        }
                        finally
                        {
                            $blockExecRegKey.Dispose()
                        }
                    }
                    finally
                    {
                        $machineKey.Dispose()
                    }
                }

                # Create a scheduled task to run on startup to call this script and clean up blocked applications in case the installation is interrupted, e.g. user shuts down during installation"
                Write-ADTLogEntry -Message 'Creating scheduled task to cleanup blocked applications in case the installation is interrupted.'
                if (!$PSCmdlet.ShouldProcess("Scheduled Task [$taskName]", 'Create'))
                {
                    return
                }
                $nstParams = @{
                    Principal = New-ScheduledTaskPrincipal -Id Author -UserId S-1-5-18
                    Trigger = New-ScheduledTaskTrigger -AtStartup
                    Action = New-ScheduledTaskAction -Execute (Get-ADTPowerShellProcessPath) -Argument "-NonInteractive -NoProfile -NoLogo -WindowStyle Hidden -EncodedCommand $(Out-ADTPowerShellEncodedCommand -Command "& {$((Get-ADTCommand -Name Unblock-ADTAppExecutionInternal).ScriptBlock)} -TaskName '$([System.Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($taskName))'")"
                    Settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -DontStopOnIdleEnd -ExecutionTimeLimit ([System.TimeSpan]::FromHours(1))
                }
                $null = New-ScheduledTask @nstParams | Register-ScheduledTask -TaskName $taskName

                # A wildcard name blocks each running process it matches, one IFEO key apiece.
                $processNames = [System.Collections.Generic.HashSet[System.String]]::new([System.StringComparer]::OrdinalIgnoreCase)
                foreach ($definition in $Processes)
                {
                    if (!$definition.Name.Contains('*'))
                    {
                        $null = $processNames.Add($definition.Name)
                        continue
                    }
                    Write-ADTLogEntry -Message "The process name [$($definition.Name)] holds a wildcard, so only the processes it matches that are running now can be blocked." -Severity Warning
                    $runningProcesses = Get-ADTRunningProcesses -ProcessDefinition $definition
                    try
                    {
                        foreach ($runningProcess in $runningProcesses)
                        {
                            $processName = if ([PSADT.FileSystem.FileSystemUtilities]::IsPathFullyQualified($definition.Name))
                            {
                                $runningProcess.FileName.FullName
                            }
                            else
                            {
                                [System.IO.Path]::GetFileNameWithoutExtension($runningProcess.FileName.Name)
                            }
                            $null = $processNames.Add($processName)
                        }
                    }
                    finally
                    {
                        $runningProcesses | & { process { $_.Dispose() } }
                    }
                }

                # Enumerate each process and set the debugger value to block application execution.
                foreach ($process in $processNames)
                {
                    Write-ADTLogEntry -Message "Setting the Image File Execution Option registry key to block execution of [$process]."
                    if (!$PSCmdlet.ShouldProcess("Process [$process]", 'Block execution'))
                    {
                        continue
                    }
                    if ([PSADT.FileSystem.FileSystemUtilities]::IsPathFullyQualified($process))
                    {
                        # Each path gets a filter subkey of its own, named for the path.
                        $sha256 = [System.Security.Cryptography.SHA256]::Create()
                        try
                        {
                            $filterName = "PSAppDeployToolkit_$([System.BitConverter]::ToString($sha256.ComputeHash([System.Text.Encoding]::Unicode.GetBytes($process.ToUpperInvariant()))).Replace('-', [System.String]::Empty))"
                        }
                        finally
                        {
                            $sha256.Dispose()
                        }
                        $basePath = "HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$($process -replace '^.+\\')"
                        [Microsoft.Win32.Registry]::SetValue("$basePath\$filterName", 'Debugger', $blockExecDbgPath, [Microsoft.Win32.RegistryValueKind]::String)
                        [Microsoft.Win32.Registry]::SetValue("$basePath\$filterName", 'FilterFullPath', $process, [Microsoft.Win32.RegistryValueKind]::String)
                        [Microsoft.Win32.Registry]::SetValue($basePath, 'UseFilter', $true, [Microsoft.Win32.RegistryValueKind]::DWord)
                    }
                    else
                    {
                        [Microsoft.Win32.Registry]::SetValue("HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$process.exe", 'Debugger', $blockExecDbgPath, [Microsoft.Win32.RegistryValueKind]::String)
                    }
                }

                # Add callback to remove all blocked app executions during the shutdown of the final session.
                Add-ADTModuleCallback -Hookpoint OnFinish -Callback (Get-ADTCommand -Name Unblock-ADTAppExecution)
            }
            catch
            {
                Write-Error -ErrorRecord $_
            }
        }
        catch
        {
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_
        }
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
