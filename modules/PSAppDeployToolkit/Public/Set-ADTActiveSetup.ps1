#-----------------------------------------------------------------------------
#
# MARK: Set-ADTActiveSetup
#
#-----------------------------------------------------------------------------

function Set-ADTActiveSetup
{
    <#
    .SYNOPSIS
        Creates an Active Setup entry in the registry to execute a file for each user upon login.

    .DESCRIPTION
        Active Setup allows handling of per-user registry/file changes upon login.

        A registry key is created in the HKLM registry hive which gets replicated to the HKCU hive when a user logs in.

        If the "Version" value of the Active Setup entry in HKLM is higher than the version value in HKCU, the file referenced in "StubPath" is executed.

        This function:

        - Creates registry entries in: `HKLM:\SOFTWARE\Microsoft\Active Setup\Installed Components\$($adtSession.InstallName)`.
        - Creates StubPath value depending on the file extension of the `-StubExePath` parameter.
        - Stamps a default Version of `yyMM,ddHH,mmss` from the time in UTC, to permit re-installs on the same day and still trigger Active Setup after Version increase. A default that would not rise above the Version already registered takes that Version with its last part raised by one instead.
        - Copies/overwrites the StubPath file to `-StubExePath` destination path if file exists in 'Files' subdirectory of script directory.
        - Executes the StubPath file for the current user based on the value of the `-NoExecuteForCurrentUser` parameter (no need to logout/login to trigger Active Setup).

    .PARAMETER StubExePath
        Use this parameter to specify the destination path of the file that will be executed upon user login.

        Note: Place the file you want users to execute in the '\Files' subdirectory of the script directory and the toolkit will install it to the path specified in this parameter.

    .PARAMETER ArgumentList
        Arguments to pass to the file being executed.

    .PARAMETER Wow6432Node
        Specify this switch to use Active Setup entry under WOW6432Node on a 64-bit OS.

    .PARAMETER ExecutionPolicy
        Specifies the ExecutionPolicy to set when `-StubExePath` is a PowerShell script.

    .PARAMETER Version
        Optional. Specify version for Active setup entry. Due to a Windows Active Setup/registry limitation, the entry is not triggered if the Version value contains a sequence of more than 8 digits without separators. Use separators such as commas in the version string (for example, `1,0,20240101`) to break up long digit sequences and work around this limitation.

        Note: Do not use this parameter if it is not necessary. PSADT will handle this parameter automatically using the time of the installation, in UTC, as the version number.

    .PARAMETER Locale
        Optional. Arbitrary string used to specify the installation language of the file being executed. Not replicated to HKCU.

    .PARAMETER PurgeActiveSetupKey
        Remove Active Setup entry from HKLM registry hive. Will also load each logon user's HKCU registry hive to remove Active Setup entry. Function returns after purging.

    .PARAMETER DisableActiveSetup
        Disables the Active Setup entry so that the StubPath file will not be executed. This also enables `-NoExecuteForCurrentUser`.

    .PARAMETER NoExecuteForCurrentUser
        Specifies whether the `-StubExePath` value should be executed for the current user. Since this user is already logged in, the user won't have the application started without logging out and logging back in.

    .PARAMETER PassThru
        Returns a ProcessResult from the execution of the ActiveSetup configuration for the current user if `-PassThru` is provided.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        By default, this function returns no output.

    .OUTPUTS
        PSADT.ProcessManagement.ProcessResult

        This function returns a ProcessResult from the execution of the ActiveSetup configuration for the current user if `-PassThru` is provided.

    .EXAMPLE
        Set-ADTActiveSetup -StubExePath 'C:\Users\Public\Company\ProgramUserConfig.vbs' -ArgumentList '/Silent' -Description 'Program User Config' -Key 'ProgramUserConfig' -Locale 'en'

    .EXAMPLE
        Set-ADTActiveSetup -StubExePath "$envWinDir\regedit.exe" -ArgumentList "/S", "%SystemDrive%\Program Files (x86)\PS App Deploy\PSAppDeployHKCUSettings.reg" -Description 'PS App Deploy Config' -Key 'PS_App_Deploy_Config'

    .EXAMPLE
        Set-ADTActiveSetup -Key 'ProgramUserConfig' -PurgeActiveSetupKey

        Delete "ProgramUserConfig" active setup entry from all registry hives.

    .NOTES
        An active ADT session is NOT required to use this function.

        Original code borrowed from: Denis St-Pierre (Ottawa, Canada), Todd MacNaught (Ottawa, Canada)

        This function supports the `-WhatIf` and `-Confirm` parameters for testing changes before applying them.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Set-ADTActiveSetup

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Set-ADTActiveSetup.ps1
    #>

    [CmdletBinding(SupportsShouldProcess = $true, DefaultParameterSetName = 'Create')]
    [OutputType([PSADT.ProcessManagement.ProcessResult])]
    param
    (
        [Parameter(Mandatory = $true, ParameterSetName = 'Create')]
        [Parameter(Mandatory = $true, ParameterSetName = 'CreateNoExecute')]
        [PSAppDeployToolkit.Attributes.ValidateExtension('.exe', '.vbs', '.cmd', '.bat', '.ps1', '.js')]
        [System.String]$StubExePath,

        [Parameter(Mandatory = $false, ParameterSetName = 'Create')]
        [Parameter(Mandatory = $false, ParameterSetName = 'CreateNoExecute')]
        [Alias('Arguments')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String[]]$ArgumentList,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$Wow6432Node,

        [Parameter(Mandatory = $false, ParameterSetName = 'Create')]
        [Parameter(Mandatory = $false, ParameterSetName = 'CreateNoExecute')]
        [ValidateNotNullOrEmpty()]
        [PSDefaultValue(Help = '(Get-ExecutionPolicy)')]
        [Microsoft.PowerShell.ExecutionPolicy]$ExecutionPolicy,

        [Parameter(Mandatory = $false, ParameterSetName = 'Create')]
        [Parameter(Mandatory = $false, ParameterSetName = 'CreateNoExecute')]
        [ValidateScript({
                if ([System.String]::IsNullOrWhiteSpace($_))
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName Version -ProvidedValue $_ -ExceptionMessage 'The specified input was null or an empty string.'))
                }
                if ($_ -notmatch '^\d+(?:(?:([.,])\d+)(?:\1\d+)*)?$')
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName Version -ProvidedValue $_ -ExceptionMessage 'The specified input should consist of numbers and dots/commas to separate version segments.'))
                }
                if ([System.Text.RegularExpressions.Regex]::Matches($_, '\.|,').Count -gt 3)
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName Version -ProvidedValue $_ -ExceptionMessage 'The specified input can only have a maximum of four octets.'))
                }
                if ($_ -split '[.,]' | & { process { if (![System.Int32]::TryParse($_, [ref]$null)) { return $_ } } })
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName Version -ProvidedValue $_ -ExceptionMessage 'Each octet of the specified input can be at most 2147483647.'))
                }
                return !!$_
            })]
        [System.String]$Version,

        [Parameter(Mandatory = $false, ParameterSetName = 'Create')]
        [Parameter(Mandatory = $false, ParameterSetName = 'CreateNoExecute')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Locale,

        [Parameter(Mandatory = $false, ParameterSetName = 'Create')]
        [Parameter(Mandatory = $false, ParameterSetName = 'CreateNoExecute')]
        [System.Management.Automation.SwitchParameter]$DisableActiveSetup,

        [Parameter(Mandatory = $true, ParameterSetName = 'Purge')]
        [System.Management.Automation.SwitchParameter]$PurgeActiveSetupKey,

        [Parameter(Mandatory = $true, ParameterSetName = 'CreateNoExecute')]
        [System.Management.Automation.SwitchParameter]$NoExecuteForCurrentUser,

        [Parameter(Mandatory = $false, ParameterSetName = 'Create')]
        [System.Management.Automation.SwitchParameter]$PassThru
    )

    dynamicparam
    {
        # Attempt to get the most recent ADTSession object.
        $adtSession = if (Test-ADTSessionActive)
        {
            Get-ADTSession
        }

        # Define parameter dictionary for returning at the end.
        $paramDictionary = [System.Management.Automation.RuntimeDefinedParameterDictionary]::new()

        # Add in parameters we need as mandatory when there's no active ADTSession.
        $paramDictionary.Add('Key', [System.Management.Automation.RuntimeDefinedParameter]::new(
                'Key', [System.String], $(
                    [System.Management.Automation.ParameterAttribute]@{ Mandatory = !$adtSession; HelpMessage = 'Name of the registry key for the Active Setup entry. Defaults to active session InstallName.' }
                    [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpaceAttribute]::new()
                )
            ))
        $paramDictionary.Add('Description', [System.Management.Automation.RuntimeDefinedParameter]::new(
                'Description', [System.String], $(
                    [System.Management.Automation.ParameterAttribute]@{ Mandatory = !$adtSession; HelpMessage = 'Description for the Active Setup. Users will see "Setting up personalized settings for: $Description" at logon. Defaults to active session InstallName.'; ParameterSetName = 'Create' }
                    [System.Management.Automation.ParameterAttribute]@{ Mandatory = !$adtSession; HelpMessage = 'Description for the Active Setup. Users will see "Setting up personalized settings for: $Description" at logon. Defaults to active session InstallName.'; ParameterSetName = 'CreateNoExecute' }
                    [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpaceAttribute]::new()
                )
            ))

        # Return the populated dictionary.
        return $paramDictionary
    }

    begin
    {
        # Set defaults for when there's an active ADTSession and overriding values haven't been specified.
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
        $Description = if ($PSCmdlet.ParameterSetName.Equals('Create') -or $PSCmdlet.ParameterSetName.Equals('CreateNoExecute'))
        {
            if (!$PSBoundParameters.ContainsKey('Description'))
            {
                if ($null -eq $adtSession)
                {
                    $naerParams = @{
                        Exception = [System.InvalidProgramException]::new("An active DeploymentSession was not found when one was expected.")
                        Category = [System.Management.Automation.ErrorCategory]::InvalidOperation
                        ErrorId = 'ADTSessionUnexpectedNull'
                        RecommendedAction = "Please report this to the PSAppDeployToolkit team for further review."
                    }
                    $PSCmdlet.ThrowTerminatingError((New-ADTErrorRecord @naerParams))
                }
                $adtSession.InstallName
            }
            else
            {
                $PSBoundParameters.Description
            }
        }
        $Key = if (!$PSBoundParameters.ContainsKey('Key'))
        {
            if ($null -eq $adtSession)
            {
                $naerParams = @{
                    Exception = [System.InvalidProgramException]::new("An active DeploymentSession was not found when one was expected.")
                    Category = [System.Management.Automation.ErrorCategory]::InvalidOperation
                    ErrorId = 'ADTSessionUnexpectedNull'
                    RecommendedAction = "Please report this to the PSAppDeployToolkit team for further review."
                }
                $PSCmdlet.ThrowTerminatingError((New-ADTErrorRecord @naerParams))
            }
            $adtSession.InstallName
        }
        else
        {
            $PSBoundParameters.Key
        }
        if (!$PSBoundParameters.ContainsKey('Version'))
        {
            $Version = [System.DateTime]::UtcNow.ToString('yyMM,ddHH,mmss', [System.Globalization.CultureInfo]::InvariantCulture)
        }

        # Define initial variables.
        $ActiveSetupFileName = [System.IO.Path]::GetFileName($StubExePath)
        $runAsActiveUser = Get-ADTClientServerUser
        $CUStubExePath = $null
        $CUArguments = $null
        $StubExeExt = [System.IO.Path]::GetExtension($StubExePath)
        $StubPath = $null

        # Define internal function to test current ActiveSetup stuff.
        function Test-ADTActiveSetup
        {
            [CmdletBinding()]
            [OutputType([System.Boolean])]
            param
            (
                [Parameter(Mandatory = $true)]
                [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
                [System.String]$HKLMKey,

                [Parameter(Mandatory = $true)]
                [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
                [System.String]$HKCUKey,

                [Parameter(Mandatory = $false)]
                [ValidateNotNullOrEmpty()]
                [System.Security.Principal.SecurityIdentifier]$SID
            )

            # Internal worker for parsing the version number out.
            function Get-ADTActiveSetupVersion
            {
                [CmdletBinding()]
                [OutputType([System.Version])]
                param
                (
                    [Parameter(Mandatory = $true)]
                    [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
                    [System.String]$InputObject
                )

                # Sanitise the input string.
                return $InputObject.GetEnumerator() | & {
                    begin
                    {
                        # Open a buffer to store each individual character in the string.
                        $chars = [System.Collections.Generic.List[System.Char]]::new()
                    }
                    process
                    {
                        # Only digits or dots/commas are valid.
                        if ([System.Char]::IsDigit($_) -or ($_ -eq '.'))
                        {
                            $chars.Add($_)
                        }
                        elseif ($_ -eq ',')
                        {
                            $chars.Add('.')
                        }
                    }
                    end
                    {
                        # Return null if we've got nothing.
                        if ($chars.Count -eq 0)
                        {
                            return
                        }

                        # Return null if we've got no digits to work with.
                        if (!($chars | & { process { if ([System.Char]::IsDigit($_)) { return $_ } } } | Select-Object -First 1))
                        {
                            return
                        }

                        # Strip any leading and consecutive delimiters.
                        [System.Collections.Generic.List[System.Char]]$chars = [System.Char[]]($chars.GetEnumerator() | & {
                                begin
                                {
                                    $chars = [System.Collections.Generic.List[System.Char]]::new()
                                    $skip = $true
                                }
                                process
                                {
                                    if (!$skip -or [System.Char]::IsDigit($_))
                                    {
                                        if ([System.Char]::IsDigit($_) -or !$chars.Count -or ($chars[-1] -ne '.'))
                                        {
                                            $chars.Add($_)
                                        }
                                        $skip = $false
                                    }
                                }
                                end
                                {
                                    return $chars
                                }
                            })

                        # Return null if we've got more than four octets (not a valid version).
                        if (($delimiters = ($chars.GetEnumerator() | & { process { if ($_ -match '^\.$') { return $_ } } } | Measure-Object).Count) -gt 3)
                        {
                            return
                        }

                        # If we've got no delimiters at all, add .0 onto the end so we've got a valid version number.
                        if ($delimiters -eq 0)
                        {
                            $chars.AddRange([System.Char[]]('.', '0'))
                        }

                        # If we've got a delimiter but for some reason it's the last entry, just tack on a 0 and move on.
                        if ($chars[-1] -match '^\.$')
                        {
                            $chars.Add('0')
                        }

                        # Finally, pad out the version to a full four octets.
                        if (($padding = 3 - ($chars.GetEnumerator() | & { process { if ($_ -match '^\.$') { return $_ } } } | Measure-Object).Count) -gt 0)
                        {
                            for ($i = 0; $i -lt $padding; $i++)
                            {
                                $chars.AddRange([System.Char[]]('.', '0'))
                            }
                        }

                        # Return the version, or nothing when an octet is too large for one.
                        $version = $null
                        if ([System.Version]::TryParse([System.String]::Join([System.Management.Automation.Language.NullString]::Value, $chars), [ref]$version))
                        {
                            return $version
                        }
                    }
                }
            }

            # Set up initial variables.
            $HKCUProps = if ($SID)
            {
                Get-ADTRegistryKey -LiteralPath $HKCUKey -SID $SID
            }
            else
            {
                Get-ADTRegistryKey -LiteralPath $HKCUKey
            }
            $HKLMProps = Get-ADTRegistryKey -LiteralPath $HKLMKey
            $HKCUVer = $HKCUProps | Select-Object -ExpandProperty Version -ErrorAction Ignore
            $HKLMVer = $HKLMProps | Select-Object -ExpandProperty Version -ErrorAction Ignore
            $HKLMInst = $HKLMProps | Select-Object -ExpandProperty IsInstalled -ErrorAction Ignore

            # HKLM entry not present. Nothing to run.
            if (!$HKLMProps)
            {
                Write-ADTLogEntry -Message 'HKLM active setup entry is not present.'
                return $false
            }

            # HKLM entry present, but disabled. Nothing to run.
            if ($HKLMInst -eq 0)
            {
                Write-ADTLogEntry -Message 'HKLM active setup entry is present, but it is disabled (IsInstalled set to 0).'
                return $false
            }

            # HKLM entry present and HKCU entry is not. Run the StubPath.
            if (!$HKCUProps)
            {
                Write-ADTLogEntry -Message 'HKLM active setup entry is present. HKCU active setup entry is not present.'
                return $true
            }

            # Both entries present. HKLM entry does not have Version property. Nothing to run.
            if (!$HKLMVer)
            {
                Write-ADTLogEntry -Message 'HKLM and HKCU active setup entries are present. HKLM Version property is missing.'
                return $false
            }

            # Both entries present. HKLM entry has Version property, but HKCU entry does not. Run the StubPath.
            if (!$HKCUVer)
            {
                Write-ADTLogEntry -Message 'HKLM and HKCU active setup entries are present. HKCU Version property is missing.'
                return $true
            }

            # After cleanup, the HKLM Version property is empty. Considering it missing. HKCU is present so nothing to run.
            if (!($HKLMValidVer = Get-ADTActiveSetupVersion -InputObject $HKLMVer))
            {
                Write-ADTLogEntry -Message 'HKLM and HKCU active setup entries are present. HKLM Version property is invalid.'
                return $false
            }

            # After cleanup, the HKCU Version property is empty while HKLM Version property is not. Run the StubPath.
            if (!($HKCUValidVer = Get-ADTActiveSetupVersion -InputObject $HKCUVer))
            {
                Write-ADTLogEntry -Message 'HKLM and HKCU active setup entries are present. HKCU Version property is invalid.'
                return $true
            }

            # Both entries present, with a Version property. Compare the Versions.
            if ($HKLMValidVer -gt $HKCUValidVer)
            {
                # HKLM is greater, run the StubPath.
                Write-ADTLogEntry -Message "HKLM and HKCU active setup entries are present. Both contain Version properties, and the HKLM Version is greater."
                return $true
            }
            else
            {
                # The HKCU version is equal or higher than HKLM version, Nothing to run.
                Write-ADTLogEntry -Message 'HKLM and HKCU active setup entries are present. Both contain Version properties. However, they are either the same or the HKCU Version property is higher.'
                return $false
            }
        }

        # Define internal function to set the required ActiveSetup registry keys.
        function Set-ADTActiveSetupRegistryEntry
        {
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'This is an internal worker function that requires no end user confirmation.')]
            [CmdletBinding()]
            param
            (
                [Parameter(Mandatory = $true)]
                [ValidateScript({
                        if ($_ -notmatch 'Microsoft\.PowerShell\.Core\\Registry::(HKEY_LOCAL_MACHINE|HKEY_CURRENT_USER)\\SOFTWARE\\(Wow6432Node\\)?Microsoft\\Active Setup\\Installed Components\\')
                        {
                            $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName RegPath -ProvidedValue $_ -ExceptionMessage "The provided RegPath is not a valid ActiveSetup registry path."))
                        }
                        return $true
                    })]
                [System.String]$RegPath,

                [Parameter(Mandatory = $false)]
                [ValidateNotNullOrEmpty()]
                [System.Security.Principal.SecurityIdentifier]$SID,

                [Parameter(Mandatory = $false)]
                [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
                [System.String]$Version,

                [Parameter(Mandatory = $false)]
                [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
                [System.String]$Locale,

                [Parameter(Mandatory = $false)]
                [System.Management.Automation.SwitchParameter]$DisableActiveSetup
            )

            $srkParams = if ($SID) { @{ SID = $SID } } else { @{} }
            Set-ADTRegistryKey -LiteralPath $RegPath -Name '(Default)' -Value $Description @srkParams
            Set-ADTRegistryKey -LiteralPath $RegPath -Name 'Version' -Value $Version.Replace('.', ',') @srkParams
            Set-ADTRegistryKey -LiteralPath $RegPath -Name 'StubPath' -Value $StubPath -Type ExpandString @srkParams
            if (![System.String]::IsNullOrWhiteSpace($Locale))
            {
                Set-ADTRegistryKey -LiteralPath $RegPath -Name 'Locale' -Value $Locale @srkParams
            }

            # Only Add IsInstalled to HKLM.
            if ($RegPath.Contains('HKEY_LOCAL_MACHINE'))
            {
                Set-ADTRegistryKey -LiteralPath $RegPath -Name 'IsInstalled' -Value ([System.UInt32]!$DisableActiveSetup) -Type 'DWord' @srkParams
            }
        }
    }

    process
    {
        # The catch below reads this, even on an early failure.
        $processResult = $null
        $output = try
        {
            try
            {
                # Set up the relevant keys, factoring in bitness and architecture.
                if ($Wow6432Node -and [System.Environment]::Is64BitOperatingSystem)
                {
                    $HKLMRegKey = "Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Microsoft\Active Setup\Installed Components\$Key"
                    $HKCURegKey = "Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\Software\Wow6432Node\Microsoft\Active Setup\Installed Components\$Key"
                }
                else
                {
                    $HKLMRegKey = "Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Active Setup\Installed Components\$Key"
                    $HKCURegKey = "Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\Software\Microsoft\Active Setup\Installed Components\$Key"
                }

                # Delete Active Setup registry entry from the HKLM hive and for all logon user registry hives on the system.
                if ($PurgeActiveSetupKey)
                {
                    # HKLM first.
                    if (!$PSCmdlet.ShouldProcess("Active Setup Key [$Key]", 'Remove'))
                    {
                        return
                    }
                    Write-ADTLogEntry -Message "Removing Active Setup entry [$HKLMRegKey]."
                    Remove-ADTRegistryKey -Key $HKLMRegKey -Recurse

                    # All remaining users thereafter.
                    if (!($userProfiles = Get-ADTUserProfiles -ExcludeDefaultUser))
                    {
                        Write-ADTLogEntry -Message "No user profiles were found to remove Active Setup entry [$HKCURegKey] from."
                        return
                    }
                    Write-ADTLogEntry -Message "Removing Active Setup entry [$HKCURegKey] for all logged on user registry hives on the system."
                    Invoke-ADTAllUsersRegistryAction -UserProfiles $userProfiles -ScriptBlock {
                        if (Get-ADTRegistryKey -LiteralPath $HKCURegKey -SID $_.SID)
                        {
                            Remove-ADTRegistryKey -Key $HKCURegKey -SID $_.SID -Recurse
                        }
                    }
                    return
                }

                # Copy file to $StubExePath from the 'Files' subdirectory of the script directory (if it exists there).
                $stubCopied = $false
                if ($adtSession -and $adtSession.DirFiles)
                {
                    $StubExeFile = (Join-Path -Path $adtSession.DirFiles -ChildPath $ActiveSetupFileName).Trim()
                    if (Test-Path -LiteralPath $StubExeFile -PathType Leaf)
                    {
                        # This will overwrite the StubPath file if $StubExePath already exists on target.
                        Copy-ADTFile -LiteralPath $StubExeFile -Destination ([PSADT.Utilities.EnvironmentUtilities]::ExpandEnvironmentVariables($StubExePath)) -ErrorAction Stop
                        $stubCopied = $true
                    }
                }

                # Check if the $StubExePath file exists, unless -WhatIf only pretended to copy it.
                # A path naming any variable is left for each user's own expansion.
                if (!$stubCopied -and ($StubExePath -notmatch '%[^%]+%') -and !(Test-Path -LiteralPath $StubExePath -PathType Leaf))
                {
                    $naerParams = @{
                        Exception = [System.IO.FileNotFoundException]::new("Active Setup StubPath file [$ActiveSetupFileName] is missing.", $ActiveSetupFileName)
                        Category = [System.Management.Automation.ErrorCategory]::ObjectNotFound
                        ErrorId = 'ActiveSetupFileNotFound'
                        TargetObject = $ActiveSetupFileName
                        RecommendedAction = "Please confirm the provided value and try again."
                    }
                    throw (New-ADTErrorRecord @naerParams)
                }

                # Define Active Setup StubPath according to file extension of $StubExePath.
                $Arguments = if (($null -ne $ArgumentList) -and ($ArgumentList.Length -gt 0))
                {
                    if ($ArgumentList.Length -gt 1)
                    {
                        [PSADT.ProcessManagement.CommandLineUtilities]::ArgumentListToCommandLine($ArgumentList)
                    }
                    else
                    {
                        $ArgumentList[0]
                    }
                }
                switch ($StubExeExt)
                {
                    '.exe'
                    {
                        $CUStubExePath = $StubExePath
                        $CUArguments = $Arguments
                        $StubPath = if ([System.String]::IsNullOrWhiteSpace($Arguments))
                        {
                            "`"$CUStubExePath`""
                        }
                        else
                        {
                            "`"$CUStubExePath`" $CUArguments"
                        }
                        break
                    }
                    { $_ -in '.js', '.vbs' }
                    {
                        $CUStubExePath = "$([System.Environment]::SystemDirectory)\wscript.exe"
                        $CUArguments = if ([System.String]::IsNullOrWhiteSpace($Arguments))
                        {
                            "//nologo `"$StubExePath`""
                        }
                        else
                        {
                            "//nologo `"$StubExePath`" $Arguments"
                        }
                        $StubPath = "`"$CUStubExePath`" $CUArguments"
                        break
                    }
                    { $_ -in '.cmd', '.bat' }
                    {
                        # cmd.exe strips the outer quotes and runs the quoted path as it is.
                        $CUStubExePath = "$([System.Environment]::SystemDirectory)\cmd.exe"
                        $CUArguments = if ([System.String]::IsNullOrWhiteSpace($Arguments))
                        {
                            "/C `"`"$StubExePath`"`""
                        }
                        else
                        {
                            "/C `"`"$StubExePath`" $Arguments`""
                        }
                        $StubPath = "`"$CUStubExePath`" $CUArguments"
                        break
                    }
                    '.ps1'
                    {
                        $CUStubExePath = Get-ADTPowerShellProcessPath
                        $CUArguments = if ([System.String]::IsNullOrWhiteSpace($Arguments))
                        {
                            "$(if ($PSBoundParameters.ContainsKey('ExecutionPolicy')) { "-ExecutionPolicy $ExecutionPolicy " })-NoProfile -NoLogo -WindowStyle Hidden -File `"$StubExePath`""
                        }
                        else
                        {
                            "$(if ($PSBoundParameters.ContainsKey('ExecutionPolicy')) { "-ExecutionPolicy $ExecutionPolicy " })-NoProfile -NoLogo -WindowStyle Hidden -File `"$StubExePath`" $Arguments"
                        }
                        $StubPath = "`"$CUStubExePath`" $CUArguments"
                        break
                    }
                }

                # A default stamp has to rise above the one already registered.
                if (!$PSBoundParameters.ContainsKey('Version'))
                {
                    $registered = Get-ADTRegistryKey -LiteralPath $HKLMRegKey | Select-Object -ExpandProperty Version -ErrorAction Ignore
                    $registeredVersion = $null
                    if ($registered -and [System.Version]::TryParse(($registered -replace ',', '.'), [ref]$registeredVersion) -and ($registeredVersion -ge [System.Version]($Version -replace ',', '.')))
                    {
                        # Its last part goes up by one, keeping its width.
                        $parts = $registered -split '[,.]'
                        $parts[-1] = ([System.Int64]$parts[-1] + 1).ToString([System.Globalization.CultureInfo]::InvariantCulture).PadLeft($parts[-1].Length, '0')
                        $Version = $parts -join ','
                    }
                }

                # Define common parameters split for Set-ADTActiveSetupRegistryEntry.
                $sasreParams = @{
                    Version = $Version
                    DisableActiveSetup = $DisableActiveSetup
                }
                if ($PSBoundParameters.ContainsKey('Locale'))
                {
                    $sasreParams.Add('Locale', $Locale)
                }

                # Create the Active Setup entry in the registry.
                if (!$PSCmdlet.ShouldProcess("Active Setup Key [$Key]", 'Create'))
                {
                    return
                }
                Write-ADTLogEntry -Message "Adding Active Setup Key for local machine: [$HKLMRegKey]."
                Set-ADTActiveSetupRegistryEntry @sasreParams -RegPath $HKLMRegKey

                # Execute the StubPath file for the current user as long as not in Session 0.
                if ($NoExecuteForCurrentUser)
                {
                    return
                }

                if ([PSADT.AccountManagement.AccountUtilities]::CallerSid.IsWellKnown([System.Security.Principal.WellKnownSidType]::LocalSystemSid))
                {
                    if (!$runAsActiveUser)
                    {
                        Write-ADTLogEntry -Message 'Session 0 detected: No logged in users detected. Active Setup StubPath file will execute when users first log into their account.'
                        return
                    }

                    # Skip if Active Setup reg key is present and Version is equal or higher
                    if (!(Test-ADTActiveSetup -HKLMKey $HKLMRegKey -HKCUKey $HKCURegKey -SID $runAsActiveUser.SID))
                    {
                        Write-ADTLogEntry -Message "Session 0 detected: Skipping executing Active Setup StubPath file for currently logged in user [$($runAsActiveUser.NTAccount)]." -Severity Warning
                        return
                    }

                    Write-ADTLogEntry -Message "Session 0 detected: Executing Active Setup StubPath file for currently logged in user [$($runAsActiveUser.NTAccount)]."
                    $processResult = if ($CUArguments)
                    {
                        Start-ADTProcessAsUser -FilePath $CUStubExePath -ArgumentList $CUArguments -ExpandEnvironmentVariables -CreateNoWindow -PassThru:$PassThru
                    }
                    else
                    {
                        Start-ADTProcessAsUser -FilePath $CUStubExePath -ExpandEnvironmentVariables -CreateNoWindow -PassThru:$PassThru
                    }

                    Write-ADTLogEntry -Message "Adding Active Setup Key for the current user: [$HKCURegKey]."
                    Set-ADTActiveSetupRegistryEntry @sasreParams -RegPath $HKCURegKey -SID $runAsActiveUser.SID
                }
                else
                {
                    # Skip if Active Setup reg key is present and Version is equal or higher
                    if (!(Test-ADTActiveSetup -HKLMKey $HKLMRegKey -HKCUKey $HKCURegKey))
                    {
                        Write-ADTLogEntry -Message 'Skipping executing Active Setup StubPath file for current user.' -Severity Warning
                        return
                    }

                    Write-ADTLogEntry -Message 'Executing Active Setup StubPath file for the current user.'
                    $processResult = if ($CUArguments)
                    {
                        if ($StubExeExt -eq '.ps1')
                        {
                            $CUArguments = $CUArguments.Replace("-WindowStyle Hidden ", [System.Management.Automation.Language.NullString]::Value)
                        }
                        Start-ADTProcess -FilePath $CUStubExePath -UseUnelevatedToken -ExpandEnvironmentVariables -CreateNoWindow -PassThru:$PassThru -ArgumentList $CUArguments
                    }
                    else
                    {
                        Start-ADTProcess -FilePath $CUStubExePath -UseUnelevatedToken -ExpandEnvironmentVariables -CreateNoWindow -PassThru:$PassThru
                    }

                    Write-ADTLogEntry -Message "Adding Active Setup Key for the current user: [$HKCURegKey]."
                    Set-ADTActiveSetupRegistryEntry @sasreParams -RegPath $HKCURegKey
                }

                # Return the process result, present only under -PassThru.
                if ($processResult)
                {
                    $processResult
                }
            }
            catch
            {
                # Release a result the caller will now never receive.
                if ($processResult)
                {
                    $processResult.Dispose()
                }
                Write-Error -ErrorRecord $_
            }
        }
        catch
        {
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage "Failed to set Active Setup registry entry."
        }

        # Write the result after the catches to let downstream failures through.
        $output
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
