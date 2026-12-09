#-----------------------------------------------------------------------------
#
# MARK: Dismount-ADTWimFile
#
#-----------------------------------------------------------------------------

function Dismount-ADTWimFile
{
    <#
    .SYNOPSIS
        Dismounts a WIM file from the specified mount point.

    .DESCRIPTION
        The `Dismount-ADTWimFile` function dismounts a WIM file from the specified mount point and discards all changes. This function ensures that the specified path is a valid WIM mount point before attempting to dismount.

        A dismount that fails is logged and the function goes on to the next image, whatever `-ErrorAction` says, so the caller doesn't stop for it.

    .PARAMETER ImagePath
        The path to the WIM file. A relative path is taken from PowerShell's current location.

    .PARAMETER Path
        The path to the WIM mount point. A relative path is taken from PowerShell's current location.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any objects.

    .EXAMPLE
        Dismount-ADTWimFile -ImagePath 'C:\Path\To\File.wim'

        This example dismounts the WIM file from all its mount points and discards all changes.

    .EXAMPLE
        Dismount-ADTWimFile -Path 'C:\Mount\WIM'

        This example dismounts the WIM file from the specified mount point and discards all changes.

    .NOTES
        An active ADT session is NOT required to use this function.

        This function supports the `-WhatIf` and `-Confirm` parameters for testing changes before applying them.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Dismount-ADTWimFile

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Dismount-ADTWimFile.ps1
    #>

    [CmdletBinding(SupportsShouldProcess = $true)]
    param
    (
        [Parameter(Mandatory = $true, ParameterSetName = 'ImagePath')]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [ValidateNotNullOrEmpty()]
        [System.IO.FileInfo[]]$ImagePath,

        [Parameter(Mandatory = $true, ParameterSetName = 'Path')]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [ValidateNotNullOrEmpty()]
        [System.IO.DirectoryInfo[]]$Path
    )

    begin
    {
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState

        # Take a relative path from PowerShell's location, matching Mount-ADTWimFile.
        $PSBoundParameters.($PSCmdlet.ParameterSetName) = foreach ($item in $PSBoundParameters.($PSCmdlet.ParameterSetName))
        {
            Resolve-ADTFileSystemInfoPath -InputObject $item
        }

        # Get-ADTMountedWimFile takes neither, and this function's own prompt still follows them.
        $null = $PSBoundParameters.Remove('WhatIf')
        $null = $PSBoundParameters.Remove('Confirm')
    }

    process
    {
        # Loop through all found mounted images.
        foreach ($wimFile in (Get-ADTMountedWimFile @PSBoundParameters))
        {
            # Announce commencement.
            Write-ADTLogEntry -Message "Dismounting WIM file at path [$($wimFile.Path)]."
            if (!$PSCmdlet.ShouldProcess("WIM at [$($wimFile.Path)]", 'Dismount'))
            {
                continue
            }
            try
            {
                try
                {
                    # Perform the dismount and discard all changes.
                    try
                    {
                        $null = Invoke-ADTCommandWithRetries -Command (Get-ADTCommand -Name Dismount-WindowsImage) -Path $wimFile.Path -Discard
                    }
                    catch
                    {
                        # Re-throw if this error is anything other than a file-locked error.
                        if (!$_.Exception.ErrorCode.Equals(-1052638953))
                        {
                            throw
                        }

                        # Get all open file handles for our path.
                        Write-ADTLogEntry -Message "Checking for any open file handles that can be closed."
                        $pathHandles = [PSADT.FileSystem.FileHandleManager]::GetOpenHandles($wimFile.Path)

                        # Throw if we have no handles to close, it means we don't know why the WIM didn't dismount.
                        if (!$pathHandles.Count)
                        {
                            throw
                        }

                        # Close all open file handles.
                        foreach ($handle in $pathHandles)
                        {
                            Write-ADTLogEntry -Message "Closing handle [$($handle.HandleInfo.HandleValue)] for process [$($handle.ProcessName) ($($handle.HandleInfo.UniqueProcessId))]."
                            [PSADT.FileSystem.FileHandleManager]::CloseHandles([PSADT.FileSystem.FileHandleInfo[]]$handle)
                        }

                        # Attempt the dismount again.
                        Write-ADTLogEntry -Message "Dismounting WIM file at path [$($wimFile.Path)]."
                        $null = Invoke-ADTCommandWithRetries -Command (Get-ADTCommand -Name Dismount-WindowsImage) -Path $wimFile.Path -Discard
                    }
                    Write-ADTLogEntry -Message "Successfully dismounted WIM file."
                    Remove-Item -LiteralPath $wimFile.Path -Force -Confirm:$false
                }
                catch
                {
                    Write-Error -ErrorRecord $_
                }
            }
            catch
            {
                Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage 'Error occurred while attempting to dismount WIM file.' -ErrorAction SilentlyContinue
            }
        }
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
