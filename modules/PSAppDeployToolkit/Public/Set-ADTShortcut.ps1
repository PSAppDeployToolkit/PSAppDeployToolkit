#-----------------------------------------------------------------------------
#
# MARK: Set-ADTShortcut
#
#-----------------------------------------------------------------------------

function Set-ADTShortcut
{
    <#
    .SYNOPSIS
        Modifies a .lnk or .url type shortcut.

    .DESCRIPTION
        The `Set-ADTShortcut` function modifies a .lnk or .url shortcut file, with the configured options. Only specify the parameters that you want to change.

    .PARAMETER LiteralPath
        Path to the shortcut to be changed.

    .PARAMETER InputObject
        An existing IShortcutLinkInfo object to modify.

    .PARAMETER TargetPath
        Sets target path or URL that the shortcut launches.

    .PARAMETER Arguments
        Sets the arguments used against the target path.

    .PARAMETER IconLocation
        Sets location of the icon used for the shortcut.

    .PARAMETER IconIndex
        Sets the index of the icon. Executables, DLLs, ICO files with multiple icons need the icon index to be specified. This parameter is an Integer. The first index is 0.

    .PARAMETER Description
        Sets the description of the shortcut as can be seen in the shortcut's properties.

    .PARAMETER WorkingDirectory
        Sets working directory to be used for the target path.

    .PARAMETER WindowStyle
        Sets the shortcut's window style to be minimised, maximised, etc.

    .PARAMETER RunAsAdmin
        Specifies that the command executed by the shortcut should be done so with elevated permissions. Setting this option will prompt the user to elevate when the shortcut is executed.

    .PARAMETER Hotkey
        Sets the hotkey to launch the shortcut, e.g. "CTRL+SHIFT+F".

    .PARAMETER Clear
        Clears one or more shortcut properties. Only clears if the corresponding parameter isn't specified.

    .PARAMETER Force
        Forces creation of the shortcut if one doesn't already exist at the `-LiteralPath` provided.

    .PARAMETER PassThru
        Returns an IShortcutLinkInfo snapshot of the shortcut.

    .INPUTS
        PSADT.ShortcutManagement.IShortcutLinkInfo

        You can pipe an IShortcutLinkInfo object into this function to specify the shortcut to modify.

        When piping an IShortcutLinkInfo object into this function, the only properties modified are the ones explicitly specified via this function's parameters.

    .OUTPUTS
        None

        By default, this function does not return any output.

    .OUTPUTS
        PSADT.ShortcutManagement.IShortcutLinkInfo

        When the `-PassThru` parameter is provided, this function returns an IShortcutLinkInfo object representing the modified shortcut.

    .EXAMPLE
        Set-ADTShortcut -LiteralPath "$envCommonDesktop\Application.lnk" -TargetPath "$envProgramFiles\Application\application.exe"

        Modifies the existing shortcut on the All Users desktop named 'Application' so it targets '$envProgramFiles\Application\application.exe'.

    .EXAMPLE
        Get-ADTShortcut -LiteralPath "$envCommonDesktop\Application.lnk" | Set-ADTShortcut -WindowStyle Maximized

        Modifies the shortcut on the All Users desktop named 'Application' to launch maximized.

    .NOTES
        An active ADT session is NOT required to use this function.

        Url shortcuts support TargetPath, IconLocation, IconIndex, Description and Hotkey. Other parameters are ignored: an internet shortcut has nowhere to keep them.

        This function supports the `-WhatIf` and `-Confirm` parameters for testing changes before applying them.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Set-ADTShortcut

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Set-ADTShortcut.ps1
    #>

    [CmdletBinding(SupportsShouldProcess = $true)]
    [OutputType([PSADT.ShortcutManagement.IShortcutLinkInfo])]
    param
    (
        [Parameter(Mandatory = $true, ValueFromPipelineByPropertyName = $true, Position = 0, ParameterSetName = 'LiteralPath')]
        [PSAppDeployToolkit.Attributes.ValidateExtension('.lnk', '.url')]
        [Alias('Path')]
        [System.String]$LiteralPath,

        [Parameter(Mandatory = $true, ValueFromPipeline = $true, ParameterSetName = 'InputObject')]
        [ValidateNotNull()]
        [PSADT.ShortcutManagement.IShortcutLinkInfo]$InputObject,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$TargetPath,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Arguments,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$IconLocation,

        [Parameter(Mandatory = $false)]
        [ValidateNotNullOrEmpty()]
        [System.Nullable[System.UInt32]]$IconIndex,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Description,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$WorkingDirectory,

        [Parameter(Mandatory = $false)]
        [ValidateNotNullOrEmpty()]
        [PSADT.ShortcutManagement.ShortcutWindowStyle]$WindowStyle,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$RunAsAdmin,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Hotkey,

        [Parameter(Mandatory = $false)]
        [ValidateSet('Arguments', 'IconLocation', 'IconIndex', 'Description', 'WorkingDirectory', 'WindowStyle', 'RunAsAdmin', 'Hotkey')]
        [System.String[]]$Clear,

        [Parameter(Mandatory = $false, ParameterSetName = 'LiteralPath')]
        [System.Management.Automation.SwitchParameter]$Force,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$PassThru
    )

    begin
    {
        # Count the changes asked for, leaving out names and switches.
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
        $boundCount = @($PSBoundParameters.Keys.GetEnumerator() | & { process { if (!$Script:PowerShellCommonParameters.Contains($_) -and ($_ -notin 'LiteralPath', 'InputObject', 'Force', 'PassThru')) { return $_ } } }).Count
        if ($boundCount -eq 0)
        {
            $naerParams = @{
                Exception = [System.InvalidOperationException]::new("At least one change must be specified.")
                Category = [System.Management.Automation.ErrorCategory]::InvalidArgument
                ErrorId = 'FunctionCalledWithInsufficientParameters'
                TargetObject = $PSBoundParameters
                RecommendedAction = "Please review the provided input and try again."
            }
            $PSCmdlet.ThrowTerminatingError((New-ADTErrorRecord @naerParams))
        }
    }

    process
    {
        $output = try
        {
            try
            {
                # Each item's path is resolved here, where a piped one has arrived.
                $exists = $true
                if ($PSCmdlet.ParameterSetName -eq 'InputObject')
                {
                    $LiteralPath = $InputObject.FilePath
                }
                else
                {
                    # Throw if the target doesn't exist and the caller hasn't specified a target path.
                    try
                    {
                        # Look only where the path points, not for a shortcut of that name elsewhere.
                        $LiteralPath = Resolve-ADTFileSystemPath -LiteralPath $LiteralPath -File -ResolveOnly
                        $LiteralPath = Resolve-ADTFileSystemPath -LiteralPath $LiteralPath -File
                    }
                    catch
                    {
                        if (($_.Exception -isnot [System.IO.FileNotFoundException]) -or !$Force)
                        {
                            throw
                        }
                        $LiteralPath = $_.TargetObject.ResolvedPath
                        $exists = $false
                    }
                    if (!$exists -and [System.String]::IsNullOrWhiteSpace($TargetPath))
                    {
                        $naerParams = @{
                            Exception = [System.InvalidOperationException]::new("The [-TargetPath] parameter must be specified when forcibly creating a new shortcut.")
                            Category = [System.Management.Automation.ErrorCategory]::InvalidArgument
                            ErrorId = 'NoTargetPathForNonPreExistingShortcut'
                            TargetObject = $PSBoundParameters
                            RecommendedAction = "Please review the provided input and try again."
                        }
                        throw (New-ADTErrorRecord @naerParams)
                    }
                }

                # Return early if we shouldn't process.
                if (!$PSCmdlet.ShouldProcess($LiteralPath, 'Modify shortcut'))
                {
                    return
                }

                # Handle .url/.lnk files separately as required.
                if ([System.IO.Path]::GetExtension($LiteralPath) -eq '.url')
                {
                    # Set up the IDisposable shortcut object.
                    $shortcut = if (!$exists)
                    {
                        Write-ADTLogEntry -Message "Creating shortcut [$LiteralPath]."
                        if (!$PSCmdlet.ShouldProcess($LiteralPath, 'Create shortcut file'))
                        {
                            return
                        }
                        [PSADT.ShortcutManagement.InternetShortcutFile]::Create($TargetPath)
                    }
                    else
                    {
                        Write-ADTLogEntry -Message "Changing shortcut [$LiteralPath]."
                        [PSADT.ShortcutManagement.InternetShortcutFile]::Load($LiteralPath, [PSADT.Interop.STGM]::STGM_READWRITE)
                    }

                    # Process all valid parameters.
                    try
                    {
                        # TargetPath.
                        if ($PSBoundParameters.ContainsKey('TargetPath') -and $exists)
                        {
                            $shortcut.Url = $TargetPath
                        }

                        # IconLocation.
                        if ($PSBoundParameters.ContainsKey('IconLocation'))
                        {
                            $shortcut.IconFile = $IconLocation
                            if (!$PSBoundParameters.ContainsKey('IconIndex'))
                            {
                                $shortcut.IconIndex = 0
                            }
                        }
                        elseif ($Clear -contains 'IconLocation')
                        {
                            $shortcut.IconFile = [System.Management.Automation.Language.NullString]::Value
                            $shortcut.IconIndex = $null
                        }

                        # IconIndex.
                        if ($PSBoundParameters.ContainsKey('IconIndex'))
                        {
                            $shortcut.IconIndex = $IconIndex
                        }
                        elseif ($Clear -contains 'IconIndex')
                        {
                            # An index of none is what an internet shortcut holds before one is asked for, so this
                            # leaves it reading as it did then. A shell link resolves the same clear to the first
                            # icon instead, since its path and index are set by one call that cannot say "none".
                            $shortcut.IconIndex = $null
                        }

                        # Description.
                        if ($PSBoundParameters.ContainsKey('Description'))
                        {
                            $shortcut.Description = $Description
                        }
                        elseif ($Clear -contains 'Description')
                        {
                            $shortcut.Description = [System.Management.Automation.Language.NullString]::Value
                        }

                        # Hotkey.
                        if ($PSBoundParameters.ContainsKey('Hotkey'))
                        {
                            $shortcut.Hotkey = $Hotkey
                        }
                        elseif ($Clear -contains 'Hotkey')
                        {
                            $shortcut.Hotkey = $null
                        }

                        # Finalise shortcut.
                        if (!$exists)
                        {
                            $shortcut.Save($LiteralPath)
                        }
                        else
                        {
                            $shortcut.Save()
                        }
                        if ($PassThru)
                        {
                            $shortcut.GetInfoSnapshot()
                        }
                    }
                    finally
                    {
                        $shortcut.Dispose()
                    }
                }
                else
                {
                    # Set up the IDisposable shortcut object.
                    $shortcut = if (!$exists)
                    {
                        Write-ADTLogEntry -Message "Creating shortcut [$LiteralPath]."
                        if (!$PSCmdlet.ShouldProcess($LiteralPath, 'Create shortcut file'))
                        {
                            return
                        }
                        [PSADT.ShortcutManagement.ShellLinkFile]::Create($TargetPath)
                    }
                    else
                    {
                        Write-ADTLogEntry -Message "Changing shortcut [$LiteralPath]."
                        [PSADT.ShortcutManagement.ShellLinkFile]::Load($LiteralPath, [PSADT.Interop.STGM]::STGM_READWRITE)
                    }

                    # Process all valid parameters.
                    try
                    {
                        # TargetPath.
                        if ($PSBoundParameters.ContainsKey('TargetPath') -and $exists)
                        {
                            $shortcut.TargetPath = $TargetPath
                        }

                        # Arguments.
                        if ($PSBoundParameters.ContainsKey('Arguments'))
                        {
                            $shortcut.Arguments = $Arguments
                        }
                        elseif ($Clear -contains 'Arguments')
                        {
                            $shortcut.Arguments = [System.Management.Automation.Language.NullString]::Value
                        }

                        # IconLocation.
                        if ($PSBoundParameters.ContainsKey('IconLocation'))
                        {
                            $shortcut.IconLocation = $IconLocation
                            if (!$PSBoundParameters.ContainsKey('IconIndex'))
                            {
                                $shortcut.IconIndex = 0
                            }
                        }
                        elseif ($Clear -contains 'IconLocation')
                        {
                            $shortcut.IconLocation = $null
                            $shortcut.IconIndex = $null
                        }

                        # IconIndex.
                        if ($PSBoundParameters.ContainsKey('IconIndex'))
                        {
                            $shortcut.IconIndex = $IconIndex
                        }
                        elseif ($Clear -contains 'IconIndex')
                        {
                            $shortcut.IconIndex = $null
                        }

                        # Description.
                        if ($PSBoundParameters.ContainsKey('Description'))
                        {
                            $shortcut.Description = $Description
                        }
                        elseif ($Clear -contains 'Description')
                        {
                            $shortcut.Description = [System.Management.Automation.Language.NullString]::Value
                        }

                        # WorkingDirectory.
                        if ($PSBoundParameters.ContainsKey('WorkingDirectory'))
                        {
                            $shortcut.WorkingDirectory = $WorkingDirectory
                        }
                        elseif ($Clear -contains 'WorkingDirectory')
                        {
                            $shortcut.WorkingDirectory = [System.Management.Automation.Language.NullString]::Value
                        }

                        # WindowStyle.
                        if ($PSBoundParameters.ContainsKey('WindowStyle'))
                        {
                            $shortcut.WindowStyle = $WindowStyle
                        }
                        elseif ($Clear -contains 'WindowStyle')
                        {
                            $shortcut.WindowStyle = [PSADT.ShortcutManagement.ShortcutWindowStyle]::Normal
                        }

                        # RunAsAdmin.
                        if ($PSBoundParameters.ContainsKey('RunAsAdmin'))
                        {
                            $shortcut.RunAsAdmin = $RunAsAdmin
                        }
                        elseif ($Clear -contains 'RunAsAdmin')
                        {
                            $shortcut.RunAsAdmin = $false
                        }

                        # Hotkey.
                        if ($PSBoundParameters.ContainsKey('Hotkey'))
                        {
                            $shortcut.Hotkey = $Hotkey
                        }
                        elseif ($Clear -contains 'Hotkey')
                        {
                            $shortcut.Hotkey = $null
                        }

                        # Finalise shortcut.
                        if (!$exists)
                        {
                            $shortcut.Save($LiteralPath)
                        }
                        else
                        {
                            $shortcut.Save()
                        }
                        if ($PassThru)
                        {
                            $shortcut.GetInfoSnapshot()
                        }
                    }
                    finally
                    {
                        $shortcut.Dispose()
                    }
                }
            }
            catch
            {
                Write-Error -ErrorRecord $_
            }
        }
        catch
        {
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage "Failed to $(if (!$exists) {"create"} else {"change"}) the shortcut [$LiteralPath]."
        }

        # Write the result after the catches to let downstream failures through.
        $output
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
