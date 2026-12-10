#-----------------------------------------------------------------------------
#
# MARK: Get-ADTFileVersion
#
#-----------------------------------------------------------------------------

function Get-ADTFileVersion
{
    <#
    .SYNOPSIS
        Gets the version of the specified file.

    .DESCRIPTION
        The `Get-ADTFileVersion` function retrieves the version information of the specified file. By default, it returns the FileVersion, but it can also return the ProductVersion if the `-ProductVersion` switch is specified.

    .PARAMETER File
        The path of the file.

    .PARAMETER ProductVersion
        Switch that makes the command return the file's ProductVersion instead of its FileVersion.

    .INPUTS
        System.IO.FileInfo

        The file to get the version info from.

    .OUTPUTS
        System.String

        Returns the version of the specified file.

    .EXAMPLE
        Get-ADTFileVersion -File "$envProgramFilesX86\Adobe\Reader 11.0\Reader\AcroRd32.exe"

        This example retrieves the FileVersion of the specified Adobe Reader executable.

    .EXAMPLE
        Get-ADTFileVersion -File "$envProgramFilesX86\Adobe\Reader 11.0\Reader\AcroRd32.exe" -ProductVersion

        This example retrieves the ProductVersion of the specified Adobe Reader executable.

    .NOTES
        An active ADT session is NOT required to use this function.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Get-ADTFileVersion

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Get-ADTFileVersion.ps1
    #>

    [CmdletBinding()]
    [OutputType([System.String])]
    param
    (
        [Parameter(Mandatory = $true, ValueFromPipeline = $true)]
        [ValidateScript({
                # A relative path is taken from PowerShell's location, like the body's.
                $fullPath = Resolve-ADTFileSystemInfoPath -InputObject $_
                if (![System.IO.File]::Exists($fullPath))
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName File -ProvidedValue $_ -ExceptionMessage 'The specified file does not exist.'))
                }
                $versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($fullPath)
                if (!$versionInfo.FileVersion -and !$versionInfo.ProductVersion)
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName File -ProvidedValue $_ -ExceptionMessage 'The specified file does not have any version info.'))
                }
                return $true
            })]
        [System.IO.FileInfo]$File,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$ProductVersion
    )

    begin
    {
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
    }

    process
    {
        # A relative path is taken from PowerShell's location.
        $versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-ADTFileSystemInfoPath -InputObject $File))
        if ($ProductVersion)
        {
            Write-ADTLogEntry -Message "Product version is [$($versionInfo.ProductVersion)]."
            return $versionInfo.ProductVersion.Trim()
        }
        Write-ADTLogEntry -Message "File version is [$($versionInfo.FileVersion)]."
        return $versionInfo.FileVersion.Trim()
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
