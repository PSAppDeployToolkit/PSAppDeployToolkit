#-----------------------------------------------------------------------------
#
# MARK: Mount-ADTWimFile
#
#-----------------------------------------------------------------------------

function Mount-ADTWimFile
{
    <#
    .SYNOPSIS
        Mounts a WIM file to a specified directory.

    .DESCRIPTION
        The `Mount-ADTWimFile` function mounts a WIM file to a specified directory. The function supports mounting by image index or image name. It also provides options to forcefully remove existing directories and return the mounted image details.

    .PARAMETER ImagePath
        Path to the WIM file to be mounted. A relative path is taken from PowerShell's current location.

    .PARAMETER Path
        Directory where the WIM file will be mounted. A relative path is taken from PowerShell's current location. The directory either must not exist, or must be empty and not have a pre-existing WIM mounted. A reparse point is refused.

        Site the mount path under a directory that standard users cannot write to. A user who can create the mount point ahead of the deployment decides where the mount actually lands, and a location off `C:\` inherits Modify for all authenticated users by default.

    .PARAMETER Index
        Index of the image within the WIM file to be mounted.

    .PARAMETER Name
        Name of the image within the WIM file to be mounted.

    .PARAMETER Force
        Forces the removal of the existing directory if it is not empty.

    .PARAMETER PassThru
        If specified, the function will return the results from `Mount-WindowsImage`.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        By default, this function returns no output.

    .OUTPUTS
        Microsoft.Dism.Commands.ImageObject

        When the `-PassThru` parameter is provided, this function returns an ImageObject object representing the mounted WIM file.

    .EXAMPLE
        Mount-ADTWimFile -ImagePath 'C:\Images\install.wim' -Path 'C:\Mount' -Index 1

        Mounts the first image in the 'install.wim' file to the 'C:\Mount' directory, creating the directory if it does not exist.

    .EXAMPLE
        Mount-ADTWimFile -ImagePath 'C:\Images\install.wim' -Path 'C:\Mount' -Name 'Windows 10 Pro'

        Mounts the image named 'Windows 10 Pro' in the 'install.wim' file to the 'C:\Mount' directory, creating the directory if it does not exist.

    .EXAMPLE
        Mount-ADTWimFile -ImagePath 'C:\Images\install.wim' -Path 'C:\Mount' -Index 1 -Force

        Mounts the first image in the 'install.wim' file to the 'C:\Mount' directory, forcefully removing the existing directory if it is not empty.

    .NOTES
        An active ADT session is NOT required to use this function.

        This function supports the `-WhatIf` and `-Confirm` parameters for testing changes before applying them.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Mount-ADTWimFile

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Mount-ADTWimFile.ps1
    #>

    [CmdletBinding(SupportsShouldProcess = $true)]
    [OutputType([Microsoft.Dism.Commands.ImageObject])]
    param
    (
        [Parameter(Mandatory = $true, ParameterSetName = 'Index')]
        [Parameter(Mandatory = $true, ParameterSetName = 'Name')]
        [ValidateScript({
                if ($null -eq $_)
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName ImagePath -ProvidedValue $_ -ExceptionMessage 'The specified input is null.'))
                }

                # A relative path is taken from PowerShell's location, like the begin block's.
                $fullPath = Resolve-ADTFileSystemInfoPath -InputObject $_
                if (![System.IO.File]::Exists($fullPath))
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName ImagePath -ProvidedValue $_ -ExceptionMessage 'The specified image path cannot be found.'))
                }
                if ([System.Uri]::new($fullPath).IsUnc -or [System.IO.DriveInfo]::new([System.IO.Path]::GetPathRoot($fullPath)).DriveType.Equals([System.IO.DriveType]::Network))
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName ImagePath -ProvidedValue $_ -ExceptionMessage 'The specified image path cannot be a network share.'))
                }
                return !!$_
            })]
        [System.IO.FileInfo]$ImagePath,

        [Parameter(Mandatory = $true, ParameterSetName = 'Index')]
        [Parameter(Mandatory = $true, ParameterSetName = 'Name')]
        [ValidateScript({
                if ($null -eq $_)
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName Path -ProvidedValue $_ -ExceptionMessage 'The specified input is null.'))
                }

                # A relative path is taken from PowerShell's location, like the begin block's.
                $fullPath = Resolve-ADTFileSystemInfoPath -InputObject $_
                if ([System.Uri]::new($fullPath).IsUnc)
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName Path -ProvidedValue $_ -ExceptionMessage 'The specified mount path cannot be a network share.'))
                }
                if (Test-ADTPathIsReparsePoint -LiteralPath $fullPath)
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName Path -ProvidedValue $_ -ExceptionMessage 'The specified mount path is a reparse point.'))
                }
                if (Get-ADTMountedWimFile -Path $fullPath)
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName Path -ProvidedValue $_ -ExceptionMessage 'The specified mount path has a pre-existing WIM mounted.'))
                }
                return !!$_
            })]
        [System.IO.DirectoryInfo]$Path,

        [Parameter(Mandatory = $true, ParameterSetName = 'Index')]
        [ValidateNotNullOrEmpty()]
        [System.Nullable[System.UInt32]]$Index,

        [Parameter(Mandatory = $true, ParameterSetName = 'Name')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Name,

        [Parameter(Mandatory = $false, ParameterSetName = 'Index')]
        [Parameter(Mandatory = $false, ParameterSetName = 'Name')]
        [System.Management.Automation.SwitchParameter]$Force,

        [Parameter(Mandatory = $false, ParameterSetName = 'Index')]
        [Parameter(Mandatory = $false, ParameterSetName = 'Name')]
        [System.Management.Automation.SwitchParameter]$PassThru
    )

    begin
    {
        # Attempt to get specified WIM image before initialising.
        $null = try
        {
            # Take a relative image path from PowerShell's location, not the process's.
            $ImagePath = Resolve-ADTFileSystemInfoPath -InputObject $ImagePath
            $PSBoundParameters.ImagePath = $ImagePath.FullName
            $PSBoundParameters.Remove('PassThru')
            $PSBoundParameters.Remove('Force')
            $PSBoundParameters.Remove('Path')

            # The DISM cmdlets take neither, and this function's own prompt still follows them.
            $PSBoundParameters.Remove('WhatIf')
            $PSBoundParameters.Remove('Confirm')
            Get-WindowsImage @PSBoundParameters
        }
        catch
        {
            $PSCmdlet.ThrowTerminatingError($_)
        }
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState

        # Take a relative mount path from PowerShell's location, not the process's.
        $Path = Resolve-ADTFileSystemInfoPath -InputObject $Path
    }

    process
    {
        # Announce commencement.
        Write-ADTLogEntry -Message "Mounting WIM file [$ImagePath] to [$Path]."
        if (!$PSCmdlet.ShouldProcess("WIM [$ImagePath] to [$Path]", 'Mount'))
        {
            return
        }
        $output = try
        {
            try
            {
                # Provide a warning if this WIM file is already mounted.
                if (($wimFile = Get-ADTMountedWimFile -ImagePath $ImagePath))
                {
                    Write-ADTLogEntry -Message "The WIM file [$ImagePath] is already mounted at [$($wimFile.Path)] and will be mounted again." -Severity Warning
                }

                # If we're using the force, forcibly remove the existing directory.
                if ((Test-Path -LiteralPath $Path -PathType Container) -and (Get-ChildItem -LiteralPath $Path -Force))
                {
                    if (!$Force)
                    {
                        $naerParams = @{
                            Exception = [System.IO.IOException]::new("The specified mount path is not empty.")
                            Category = [System.Management.Automation.ErrorCategory]::InvalidOperation
                            ErrorId = 'NonEmptyMountPathError'
                            TargetObject = $Path
                            RecommendedAction = "Please specify a path where a new folder can be created, or a path to an existing empty folder."
                        }
                        throw (New-ADTErrorRecord @naerParams)
                    }
                    # A junction or symbolic link inside it goes as a link, leaving what it points at alone.
                    Write-ADTLogEntry -Message "Removing pre-existing path [$Path] as [-Force] was provided."
                    Remove-Item -LiteralPath $Path -Recurse -Force -Confirm:$false
                }

                # If the path doesn't exist, create it.
                if (!(Test-Path -LiteralPath $Path -PathType Container))
                {
                    Write-ADTLogEntry -Message "Creating path [$Path] as it does not exist."
                    $Path = [System.IO.Directory]::CreateDirectory($Path).FullName
                }

                # Refuse to mount through a reparse point. Checked again here because the mount point is
                # whatever its parent holds by that name at this moment, not what was validated earlier.
                if (Test-ADTPathIsReparsePoint -LiteralPath $Path.FullName)
                {
                    $naerParams = @{
                        Exception = [System.IO.IOException]::new("The specified mount path is a reparse point.")
                        Category = [System.Management.Automation.ErrorCategory]::SecurityError
                        ErrorId = 'ReparsePointMountPathError'
                        TargetObject = $Path
                        RecommendedAction = "Please specify a mount path under a directory that standard users cannot write to."
                    }
                    throw (New-ADTErrorRecord @naerParams)
                }

                # Mount the WIM file.
                $res = Mount-WindowsImage @PSBoundParameters -Path $Path.FullName -ReadOnly -CheckIntegrity
                Write-ADTLogEntry -Message "Successfully mounted WIM file [$ImagePath]."

                # Store the result within the user's ADTSession if there's an active one.
                if (Test-ADTSessionActive)
                {
                    (Get-ADTSession).AddMountedWimFile($ImagePath)
                }

                # Return the result if we're passing through.
                if ($PassThru)
                {
                    $res
                }
            }
            catch
            {
                Write-Error -ErrorRecord $_
            }
        }
        catch
        {
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage 'Error occurred while attemping to mount WIM file.'
        }

        # Write the result after the catches to let downstream failures through.
        $output
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
