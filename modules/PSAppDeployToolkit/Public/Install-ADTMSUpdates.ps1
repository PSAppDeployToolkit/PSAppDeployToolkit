#-----------------------------------------------------------------------------
#
# MARK: Install-ADTMSUpdates
#
#-----------------------------------------------------------------------------

function Install-ADTMSUpdates
{
    <#
    .SYNOPSIS
        Installs all Microsoft Updates in a given directory.

    .DESCRIPTION
        The `Install-ADTMSUpdates` function installs all Microsoft Updates of type ".msu" in a given directory (recursively searches directory), through the Windows Update Standalone Installer (wusa.exe). An update that is already installed, or that is not applicable to the system, counts as installed.

    .PARAMETER LiteralPath
        Directory containing the updates.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any objects.

    .EXAMPLE
        Install-ADTMSUpdates -LiteralPath "$($adtSession.DirFiles)\MSUpdates"

        Installs all Microsoft Updates found in the specified directory.

    .NOTES
        An active ADT session is NOT required to use this function.

        This function supports the `-WhatIf` and `-Confirm` parameters for testing changes before applying them.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Install-ADTMSUpdates

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Install-ADTMSUpdates.ps1
    #>

    [CmdletBinding(SupportsShouldProcess = $true)]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateScript({
                if (Test-Path -LiteralPath $_ -PathType Container)
                {
                    return ![System.String]::IsNullOrWhiteSpace($_)
                }
                if (Test-Path -LiteralPath $_ -PathType Leaf)
                {
                    if ([System.IO.Path]::GetExtension($_) -ne '.msu')
                    {
                        $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName LiteralPath -ProvidedValue $_ -ExceptionMessage "The specified path does not contain a valid '.msu' extension."))
                    }
                    return ![System.String]::IsNullOrWhiteSpace($_)
                }
                $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName LiteralPath -ProvidedValue $_ -ExceptionMessage 'The specified path does not exist.'))
            })]
        [Alias('Directory')]
        [System.String]$LiteralPath
    )

    begin
    {
        # Initialize function.
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState

        # A relative path is taken from PowerShell's location, as its validation took it.
        $fullPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($LiteralPath)
        $updates = if ($pathIsDirectory = [System.IO.Directory]::Exists($fullPath))
        {
            Get-ChildItem -LiteralPath $fullPath -Filter *.msu -Recurse -ErrorAction Ignore
        }
        else
        {
            Get-Item -LiteralPath $fullPath
        }
        if (!$updates)
        {
            $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName LiteralPath -ProvidedValue $LiteralPath -ExceptionMessage 'The specified path contains no updates.'))
        }
    }

    process
    {
        # Get all hotfixes and install if required.
        if ($pathIsDirectory)
        {
            Write-ADTLogEntry -Message "Recursively installing all Microsoft Updates in directory [$fullPath]."
        }
        else
        {
            Write-ADTLogEntry -Message "Installing Microsoft Update [$updates]."
        }
        # A 32-bit PowerShell reaches the native installer through sysnative.
        $wusaPath = [System.IO.Path]::Combine([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::Windows), ('System32', 'sysnative')[[System.Environment]::Is64BitOperatingSystem -and ![System.Environment]::Is64BitProcess], 'wusa.exe')
        foreach ($update in $updates)
        {
            if ($PSCmdlet.ShouldProcess("Microsoft Update [$($update.Name)]", 'Install'))
            {
                # 0x240006 is already installed and 0x80240017 is not applicable.
                Start-ADTProcess -FilePath $wusaPath -ArgumentList "`"$($update.FullName)`" /quiet /norestart" -WindowStyle 'Hidden' -SuccessExitCodes 0, 0x240006, -2145124329
            }
        }
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
