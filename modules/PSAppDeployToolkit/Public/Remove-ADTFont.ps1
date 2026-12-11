#-----------------------------------------------------------------------------
#
# MARK: Remove-ADTFont
#
#-----------------------------------------------------------------------------

function Remove-ADTFont
{
    <#
    .SYNOPSIS
        Removes a font from the system.

    .DESCRIPTION
        The `Remove-ADTFont` removes a font from the system by deleting the registry entry, removing the font resource, and removing the file from the Windows Fonts directory.

        Every load of the font in the current session is removed while its file is there. Windows keeps a font whose file is gone loaded until sign-out, and a warning says so.

        A font registered by its full path outside the Fonts directory is unloaded and unregistered, and its file is left where it is.

    .PARAMETER Name
        The name of the font file (e.g., 'arial.ttf') or the font name as it appears in the registry.

    .INPUTS
        System.String[]

        You can pipe font names, or objects with a `Name` property, to this function.

    .OUTPUTS
        None

        This function does not generate any output.

    .EXAMPLE
        Remove-ADTFont -Name 'MyFont.ttf'

        Removes the MyFont.ttf font.

    .NOTES
        An active ADT session is NOT required to use this function.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Remove-ADTFont

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Remove-ADTFont.ps1
    #>

    [CmdletBinding(SupportsShouldProcess = $false)]
    param
    (
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [System.String[]]$Name
    )

    begin
    {
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
        $fontsDir = [System.IO.Path]::Combine([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::Windows), 'Fonts')
        $fontsRegKeyPath = 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts'
    }

    process
    {
        foreach ($item in $Name)
        {
            try
            {
                try
                {
                    # Check if the provided name is a registry value name or a file name, respectively.
                    Write-ADTLogEntry -Message "Removing font [$item]..."
                    $regData = Get-ItemProperty -LiteralPath $fontsRegKeyPath
                    $fileName = $null; $displayName = $null
                    if (!(Test-Path -LiteralPath (Join-Path -Path $fontsDir -ChildPath $item)))
                    {
                        # Get the file name from the registry.
                        $displayName = $regData.PSObject.Properties | & { process { if ($_.Name -eq $item) { return $_.Name } } } | Select-Object -First 1
                        $fileName = $regData.PSObject.Properties | & { process { if ($_.Name -eq $displayName) { return $_.Value } } } | Select-Object -First 1
                        if (!$displayName)
                        {
                            # A file name whose file is gone still names its registration.
                            $displayName = $regData.PSObject.Properties | & { process { if ($_.Value -eq $item) { return $_.Name } } } | Select-Object -First 1
                            if ($displayName)
                            {
                                $fileName = $item
                            }
                        }
                    }
                    else
                    {
                        # Get the display name from the registry.
                        $displayName = $regData.PSObject.Properties | & { process { if ($_.Value -eq $item) { return $_.Name } } } | Select-Object -First 1
                        $fileName = $item
                    }

                    # Continue if the font is already removed.
                    if (($null -eq $fileName) -and ($null -eq $displayName))
                    {
                        Write-ADTLogEntry -Message "The font [$item] is already uninstalled."
                        continue
                    }

                    # Unregister first. Nothing can then reload the font from its registration.
                    if ($displayName)
                    {
                        Remove-ADTRegistryKey -Key $fontsRegKeyPath -Name $displayName -InformationAction SilentlyContinue
                    }

                    # Remove the font resource and its remaining file.
                    $fileGone = $false
                    if ($fileName)
                    {
                        # A registration can name a font kept elsewhere by its full path.
                        $fontFilePath = if ([PSADT.FileSystem.FileSystemUtilities]::IsPathFullyQualified($fileName))
                        {
                            $fileName
                        }
                        else
                        {
                            Join-Path -Path $fontsDir -ChildPath $fileName
                        }

                        # Windows can only unload a font while its file is there.
                        $fileGone = !(Test-Path -LiteralPath $fontFilePath -PathType Leaf)

                        # Each load takes a removal of its own.
                        $loaded = $true
                        while ($loaded)
                        {
                            try
                            {
                                [PSADT.Utilities.FontUtilities]::RemoveFont($fontFilePath)
                            }
                            catch [System.ComponentModel.Win32Exception]
                            {
                                # Nothing is left that Windows can unload.
                                $loaded = $false
                            }
                        }
                        # Only a file in the Fonts folder is deleted with the font.
                        if ((Test-Path -LiteralPath $fontFilePath -PathType Leaf) -and [System.IO.Path]::GetFullPath($fontFilePath).StartsWith("$([System.IO.Path]::GetFullPath($fontsDir))\", [System.StringComparison]::OrdinalIgnoreCase))
                        {
                            Remove-Item -LiteralPath $fontFilePath -Force
                        }
                    }
                    if ($fileGone)
                    {
                        Write-ADTLogEntry -Message "Uninstalled font [$item], but its file was already gone. Windows keeps any load of it until sign-out." -Severity Warning
                    }
                    else
                    {
                        Write-ADTLogEntry -Message "Successfully uninstalled font [$item]."
                    }
                }
                catch
                {
                    Write-Error -ErrorRecord $_
                }
            }
            catch
            {
                $iafehParams = @{
                    Cmdlet = $PSCmdlet
                    SessionState = $ExecutionContext.SessionState
                    ErrorRecord = $_
                    LogMessage = "Failed to uninstall font [$item]."
                }
                if ($PSBoundParameters.ContainsKey('ErrorAction'))
                {
                    $iafehParams.Add('ErrorAction', $PSBoundParameters.ErrorAction)
                }
                Invoke-ADTFunctionErrorHandler @iafehParams
            }
        }
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
