#-----------------------------------------------------------------------------
#
# MARK: Start-ADTMsiProcessAsUser
#
#-----------------------------------------------------------------------------

function Start-ADTMsiProcessAsUser
{
    <#
    .SYNOPSIS
        Executes msiexec.exe to perform actions such as install, uninstall, patch, repair, or active setup for MSI and MSP files or MSI product codes.

    .DESCRIPTION
        The `Start-ADTMsiProcessAsUser` function utilizes msiexec.exe to handle various operations on MSI and MSP files, as well as MSI product codes. The operations include installation, uninstallation, patching, repair, and setting up active configurations.

        If the `-Action` parameter is set to `Install` and the MSI is already installed, the function will terminate without performing any actions.

        The function automatically sets default arguments for msiexec based on preferences defined in the `config.psd1` file. Additionally, it generates a log file name and creates a verbose log for all msiexec operations, ensuring detailed tracking.

        The MSI or MSP file is expected to reside in the "Files" subdirectory of the App Deploy Toolkit, with transform files expected to be in the same directory as the MSI file.

    .PARAMETER Action
        Specifies the action to be performed.

        The valid values for this parameter are:
        - `Install`: Installs a MSI. When this action is selected, the `-ProductCode` parameter cannot be used.
        - `Uninstall`: Uninstalls an MSI.
        - `Patch`: Patches a MSI by applying the MSP patch files specified to the `-Patches` parameter.
        - `Repair`: Repairs a MSI using the repair mode specified in the `-RepairMode` parameter.
        - `ActiveSetup`: Performs a partial repair of a MSI, repairing missing files, user-specific registry entries, and shortcuts. Equivalent to: `msiexec.exe /i /fups`

    .PARAMETER FilePath
        The file path to the MSI/MSP file. If the specified FilePath is just a file name, the function will look within `$adtSession.DirFiles` for the specified file, so long as a session is active.

    .PARAMETER ProductCode
        The product code of the installed MSI.

    .PARAMETER InstalledApplication
        The InstalledApplication object of the installed MSI.

    .PARAMETER ArgumentList
        Overrides the default MSI arguments specified in the `config.psd1` file.

    .PARAMETER AdditionalArgumentList
        Adds additional arguments to the default MSI arguments specified in the `config.psd1` file.

    .PARAMETER SecureArgumentList
        Hides all arguments passed to the MSI or MSP file from the toolkit log file.

    .PARAMETER WorkingDirectory
        Overrides the default working directory. The default working directory is the folder holding the MSI or MSP file. Given a product code or an installed application, the default is left to `Start-ADTProcess`.

    .PARAMETER Transforms
        The name(s) of the transform file(s) to be applied to the MSI. The transform files should be in the same directory as the MSI file.

    .PARAMETER Patches
        The name(s) of the patch (MSP) file(s) to be applied to the MSI for the `Install` action. The patch files should be in the same directory as the MSI file.

    .PARAMETER Username
        A username to invoke the process as. Only supported while running as the SYSTEM account.

    .PARAMETER UseLinkedAdminToken
        Use a user's linked administrative token while running the process under their context.

    .PARAMETER UseHighestAvailableToken
        Use a user's linked administrative token if it's available while running the process under their context.

    .PARAMETER InheritEnvironmentVariables
        Specifies whether the process running as a user should inherit the SYSTEM account's environment variables.

    .PARAMETER ExpandEnvironmentVariables
        Specifies whether to expand any Windows/DOS-style environment variables in the specified `-FilePath`, `-ArgumentList`, and `-AdditionalArgumentList` parameters.

        The package is found and read with `-FilePath` expanded in the current process. The launch gets it as written and expands it in the user's environment.

    .PARAMETER DenyUserTermination
        Specifies that users cannot terminate the process started in their context.

        Note: This will not prevent the user from terminating the process if they are a member of the built-in Administrators group.

    .PARAMETER LoggingOptions
        Overrides the default logging options specified in the `config.psd1` file.

    .PARAMETER LogFileName
        Overrides the default log file name. The default log file name is generated from the MSI file name. If the value of `-LogFileName` does not end in a common log file extension (.log, .logx, .txt, or .out), '.log' will be automatically appended.

        For uninstallations, by default the product code is resolved to the DisplayName and version of the application.

    .PARAMETER RepairMode
        Specifies the how the MSI will be repaired. The default value for this parameter is `Reinstall`.

        Valid values for this parameter are:
        - `Repair`: Repairs the MSI using the command `msiexec.exe /f`. Note: Repairing an MSI using this mode can trigger unsuppressable reboots.
        - `Reinstall`: Reinstalls the MSI using the command `msiexec.exe /i` and appending `REINSTALL=ALL REINSTALLMODE=omus` to the default MSI InstallParams/SilentParams, configured in the `config.psd1` file.

    .PARAMETER RepairFromSource
        Specifies whether we should repair from source. Also rewrites local cache.

    .PARAMETER SkipMSIAlreadyInstalledCheck
        Skips the check to determine if the MSI is already installed on the system.

    .PARAMETER IncludeUpdatesAndHotfixes
        Include matches against updates and hotfixes in results.

    .PARAMETER SuccessExitCodes
        List of exit codes to be considered successful. Defaults to values set during ADTSession initialization, otherwise: 0

    .PARAMETER RebootExitCodes
        List of exit codes to indicate a reboot is required. Defaults to values set during ADTSession initialization, otherwise: 1641, 3010

    .PARAMETER IgnoreExitCodes
        List the exit codes to ignore or `*` to ignore all exit codes. Where possible, please use `-SuccessExitCodes` and/or `-RebootExitCodes` instead, or `-ErrorAction SilentlyContinue` as this parameter is deprecated and will be removed in PSAppDeployToolkit 4.3.0.

    .PARAMETER PriorityClass
        Specifies priority class for the process. Options: `Idle`, `Normal`, `High`, `AboveNormal`, `BelowNormal`, `RealTime`.

    .PARAMETER ExitOnProcessFailure
        Automatically closes the active deployment session via `Close-ADTSession` in the event the process exits with a non-success or non-ignored exit code. The session closes with that exit code, whatever `-ErrorAction` is.

    .PARAMETER ContinueWhenNoUserLoggedOn
        When specified, if no user is logged on, the condition is logged and the function returns without throwing an exception.

    .PARAMETER NoDesktopRefresh
        If specified, doesn't refresh the desktop and environment after successful MSI installation.

    .PARAMETER NoWait
        Immediately continue after executing the process.

    .PARAMETER PassThru
        If `-NoWait` is not specified, returns an object with ExitCode, StdOut, and StdErr output from the process. If `-NoWait` is specified, returns a task that can be awaited. Note that a failed execution will only return an object if either `-ErrorAction` is set to `SilentlyContinue`/`Ignore`, or if `-SuccessExitCodes` is used.

    .INPUTS
        System.String

        You can pipe the path to an MSI or MSP file to this function.

        System.Guid

        You can pipe a product code to this function.

        PSADT.AppManagement.InstalledApplication

        You can pipe an installed application, as `Get-ADTApplication` returns, to this function.

    .OUTPUTS
        None

        By default, this function returns no output.

    .OUTPUTS
        PSADT.ProcessManagement.ProcessResult

        Returns an object with the results of the installation if `-PassThru` is specified.
        - Process
        - LaunchInfo
        - CommandLine
        - ExitCode
        - StdOut
        - StdErr
        - Interleaved

    .OUTPUTS
        PSADT.ProcessManagement.ProcessHandle

        Returns an object with the handle of the installation process if `-PassThru` and `-NoWait` are specified.
        - Process
        - LaunchInfo
        - CommandLine
        - Task

    .EXAMPLE
        Start-ADTMsiProcessAsUser -Action 'Install' -FilePath 'Adobe_FlashPlayer_11.2.202.233_x64_EN.msi'

        Install an MSI.

    .EXAMPLE
        Start-ADTMsiProcessAsUser -Action 'Install' -FilePath 'Adobe_FlashPlayer_11.2.202.233_x64_EN.msi' -Transforms 'Adobe_FlashPlayer_11.2.202.233_x64_EN_01.mst' -ArgumentList '/QN'

        Install an MSI, applying a transform and overriding the default MSI toolkit parameters.

    .EXAMPLE
        $ExecuteMSIResult = Start-ADTMsiProcessAsUser -Action 'Install' -FilePath 'Adobe_FlashPlayer_11.2.202.233_x64_EN.msi' -PassThru

        Install an MSI and stores the result of the execution into a variable by using the -PassThru option.

    .EXAMPLE
        Start-ADTMsiProcessAsUser -Action 'Uninstall' -ProductCode '{26923b43-4d38-484f-9b9e-de460746276c}'

        Uninstall an MSI using a product code.

    .EXAMPLE
        Start-ADTMsiProcessAsUser -Action 'Patch' -FilePath 'Adobe_Reader_11.0.3_EN.msp'

        Install an MSP.

    .NOTES
        An active ADT session is NOT required to use this function.

        This function supports the `-WhatIf` and `-Confirm` parameters for testing changes before applying them.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Start-ADTMsiProcessAsUser

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Start-ADTMsiProcessAsUser.ps1
    #>

    [CmdletBinding(SupportsShouldProcess = $true)]
    [OutputType([PSADT.ProcessManagement.ProcessResult])]
    [OutputType([PSADT.ProcessManagement.ProcessHandle])]
    param
    (
        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSDefaultValue(Help = '$RunAsActiveUser.UserName')]
        [System.Security.Principal.NTAccount]$Username,

        [Parameter(Mandatory = $false)]
        [ValidateSet('Install', 'Uninstall', 'Patch', 'Repair', 'ActiveSetup')]
        [System.String]$Action = 'Install',

        [Parameter(Mandatory = $true, ParameterSetName = 'FilePath', ValueFromPipeline = $true, HelpMessage = 'Please supply the path to the MSI/MSP file to process.')]
        [Parameter(Mandatory = $true, ParameterSetName = 'FilePath_NoWait', ValueFromPipeline = $true, HelpMessage = 'Please supply the path to the MSI/MSP file to process.')]
        [PSAppDeployToolkit.Attributes.ValidateExtension('.msi', '.msp')]
        [System.String]$FilePath,

        [Parameter(Mandatory = $true, ParameterSetName = 'ProductCode', ValueFromPipeline = $true, HelpMessage = 'Please supply the Product Code to process.')]
        [Parameter(Mandatory = $true, ParameterSetName = 'ProductCode_NoWait', ValueFromPipeline = $true, HelpMessage = 'Please supply the Product Code to process.')]
        [ValidateNotNullOrEmpty()]
        [System.Guid]$ProductCode,

        [Parameter(Mandatory = $true, ParameterSetName = 'InstalledApplication', ValueFromPipeline = $true, HelpMessage = 'Please supply the InstalledApplication object to process.')]
        [Parameter(Mandatory = $true, ParameterSetName = 'InstalledApplication_NoWait', ValueFromPipeline = $true, HelpMessage = 'Please supply the InstalledApplication object to process.')]
        [ValidateNotNullOrEmpty()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [PSADT.AppManagement.InstalledApplication]$InstalledApplication,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSDefaultValue(Help = 'Install (Normal): (Get-ADTConfig).MSI.InstallParams; Install (Silent): (Get-ADTConfig).MSI.SilentParams; Uninstall (Normal): (Get-ADTConfig).MSI.UninstallParams; Uninstall (Silent): (Get-ADTConfig).MSI.SilentParams')]
        [System.String[]]$ArgumentList,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String[]]$AdditionalArgumentList,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$SecureArgumentList,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$WorkingDirectory,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [System.String[]]$Transforms,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [System.String[]]$Patches,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$UseLinkedAdminToken,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$UseHighestAvailableToken,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$InheritEnvironmentVariables,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$ExpandEnvironmentVariables,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$DenyUserTermination,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$LoggingOptions,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$LogFileName,

        [Parameter(Mandatory = $false)]
        [ValidateSet('Repair', 'Reinstall')]
        [System.String]$RepairMode,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$RepairFromSource,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$SkipMSIAlreadyInstalledCheck,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$IncludeUpdatesAndHotfixes,

        [Parameter(Mandatory = $false, ParameterSetName = 'FilePath')]
        [Parameter(Mandatory = $false, ParameterSetName = 'ProductCode')]
        [Parameter(Mandatory = $false, ParameterSetName = 'InstalledApplication')]
        [ValidateNotNullOrEmpty()]
        [System.Int32[]]$SuccessExitCodes,

        [Parameter(Mandatory = $false, ParameterSetName = 'FilePath')]
        [Parameter(Mandatory = $false, ParameterSetName = 'ProductCode')]
        [Parameter(Mandatory = $false, ParameterSetName = 'InstalledApplication')]
        [ValidateNotNullOrEmpty()]
        [System.Int32[]]$RebootExitCodes,

        [Parameter(Mandatory = $false, ParameterSetName = 'FilePath')]
        [Parameter(Mandatory = $false, ParameterSetName = 'ProductCode')]
        [Parameter(Mandatory = $false, ParameterSetName = 'InstalledApplication')]
        [System.Obsolete("Please use '-ErrorAction SilentlyContinue' instead as this will be removed in PSAppDeployToolkit 4.3.0.")]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String[]]$IgnoreExitCodes,

        [Parameter(Mandatory = $false)]
        [ValidateNotNullOrEmpty()]
        [System.Diagnostics.ProcessPriorityClass]$PriorityClass,

        [Parameter(Mandatory = $false, ParameterSetName = 'FilePath')]
        [Parameter(Mandatory = $false, ParameterSetName = 'ProductCode')]
        [Parameter(Mandatory = $false, ParameterSetName = 'InstalledApplication')]
        [System.Management.Automation.SwitchParameter]$ExitOnProcessFailure,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$ContinueWhenNoUserLoggedOn,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$NoDesktopRefresh,

        [Parameter(Mandatory = $true, ParameterSetName = 'FilePath_NoWait')]
        [Parameter(Mandatory = $true, ParameterSetName = 'ProductCode_NoWait')]
        [Parameter(Mandatory = $true, ParameterSetName = 'InstalledApplication_NoWait')]
        [System.Management.Automation.SwitchParameter]$NoWait,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$PassThru
    )

    begin
    {
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
    }

    process
    {
        # Update a copy of the parameters for each piped item. This will return false if it failed and -ContinueWhenNoUserLoggedOn is passed.
        $sampParams = [System.Collections.Generic.Dictionary[System.String, System.Object]]::new($PSBoundParameters, [System.StringComparer]::OrdinalIgnoreCase)
        if (!(Update-ADTProcessAsUserBoundParameters -Cmdlet $PSCmdlet -BoundParameters $sampParams) -or !$sampParams.ContainsKey('RunAsActiveUser'))
        {
            return
        }

        # Just farm it out to Start-ADTMsiProcess as it can do it all.
        $target = if ($FilePath)
        {
            "MSI/MSP [$FilePath] as user [$($sampParams.RunAsActiveUser.NTAccount)]"
        }
        elseif ($ProductCode)
        {
            "MSI ProductCode [$ProductCode] as user [$($sampParams.RunAsActiveUser.NTAccount)]"
        }
        else
        {
            "MSI as user [$($sampParams.RunAsActiveUser.NTAccount)]"
        }
        if (!$PSCmdlet.ShouldProcess($target, $Action))
        {
            return
        }
        $output = try
        {
            if (($result = Start-ADTMsiProcess @sampParams) -and $PassThru)
            {
                $result
            }
        }
        catch
        {
            $PSCmdlet.ThrowTerminatingError($_)
        }

        # Return the result after the catch to let downstream failures through.
        return $output
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
