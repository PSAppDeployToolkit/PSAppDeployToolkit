#-----------------------------------------------------------------------------
#
# MARK: Add-ADTFont
#
#-----------------------------------------------------------------------------

function Add-ADTFont
{
    <#
    .SYNOPSIS
        Installs font files to the system.

    .DESCRIPTION
        The `Add-ADTFont` function installs font files to the system by copying them to the Windows Fonts directory, registering them with the system, and creating the appropriate registry entry(s).

        Supports .ttf, .ttc, and .otf file types.

        A font that is registered already is not loaded a second time, and keeps its registry entry.

        A different font file of the same name in the Fonts directory is unloaded and replaced with the new one.

        An old file still in use is left renamed beside the new one, with a warning.

    .PARAMETER Path
        The path to the font file or directory containing font files.

    .PARAMETER Recurse
        Recursively search for font files in subdirectories.

    .INPUTS
        System.String

        You can pipe the path to a font file or a folder of them to this function.

    .OUTPUTS
        None

        This function does not generate any output.

    .EXAMPLE
        Add-ADTFont -Path "$($adtSession.DirFiles)\MyFont.ttf"

        Installs the MyFont.ttf font file.

    .EXAMPLE
        Add-ADTFont -Path "$($adtSession.DirFiles)\Fonts" -Recurse

        Installs all font files in the Fonts directory and its subdirectories.

    .NOTES
        An active ADT session is NOT required to use this function.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Add-ADTFont

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Add-ADTFont.ps1
    #>

    [CmdletBinding(SupportsShouldProcess = $false)]
    param
    (
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [SupportsWildcards()]
        [System.String[]]$Path,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$Recurse
    )

    begin
    {
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
        $fontsDir = [System.IO.Path]::Combine([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::Windows), 'Fonts')
        $fontsRegKeyPath = 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts'

        # Dictionary to map extensions to registry suffixes
        $fontTypes = @{
            '.ttf' = ' (TrueType)'
            '.ttc' = ' (TrueType)'
            '.otf' = ' (OpenType)'
        }
    }

    process
    {
        foreach ($item in $Path)
        {
            try
            {
                try
                {
                    # Resolve wildcards and iterate over each resolved path.
                    foreach ($resolvedPath in (Resolve-Path -Path $item))
                    {
                        # Test whether we've got a file or directory.
                        if (Test-Path -LiteralPath $resolvedPath -PathType Leaf)
                        {
                            # If we're here, it's a file. Make sure it's valid before proceeding.
                            $fileItem = Get-Item -LiteralPath $resolvedPath -Force
                            $extension = $fileItem.Extension.ToLower()
                            if (!$fontTypes.ContainsKey($extension))
                            {
                                $naerParams = @{
                                    Exception = [System.ArgumentException]::new("File [$($fileItem.Name)] is not a supported font type.")
                                    Category = [System.Management.Automation.ErrorCategory]::InvalidArgument
                                    ErrorId = 'FontFileUnsupportedExtensionError'
                                    TargetObject = $fileItem
                                    RecommendedAction = "Please confirm the supplied value is correct and try again."
                                }
                                throw (New-ADTErrorRecord @naerParams)
                            }

                            # Copy file to Fonts directory.
                            Write-ADTLogEntry -Message "Installing font [$($fileItem.Name)]..."
                            $destPath = Join-Path -Path $fontsDir -ChildPath $fileItem.Name
                            $registered = (Get-ItemProperty -LiteralPath $fontsRegKeyPath).PSObject.Properties | & { process { if ($_.Value -eq $fileItem.Name) { return $_ } } } | Select-Object -First 1
                            $replaced = $false
                            $copied = $false
                            if (!(Test-Path -LiteralPath $destPath))
                            {
                                Copy-Item -LiteralPath $fileItem.FullName -Destination $destPath -Force
                                $copied = $true
                            }
                            elseif ((Get-FileHash -LiteralPath $destPath).Hash -ne (Get-FileHash -LiteralPath $fileItem.FullName).Hash)
                            {
                                # The old font has to be unloaded before its file can go.
                                Write-ADTLogEntry -Message "Replacing the different font file [$destPath]."

                                # Unregister the old font before unloading it.
                                if ($registered)
                                {
                                    Remove-ADTRegistryKey -Key $fontsRegKeyPath -Name $registered.Name -InformationAction SilentlyContinue
                                }
                                $asidePath = "$destPath.$([System.Guid]::NewGuid().ToString('N')).old"
                                $unloaded = $false
                                try
                                {
                                    $loaded = $true
                                    while ($loaded)
                                    {
                                        try
                                        {
                                            [PSADT.Utilities.FontUtilities]::RemoveFont($destPath)
                                        }
                                        catch [System.ComponentModel.Win32Exception]
                                        {
                                            $loaded = $false
                                        }
                                    }
                                    $unloaded = $true

                                    # A file mapped elsewhere can be renamed but not overwritten.
                                    Move-Item -LiteralPath $destPath -Destination $asidePath
                                    Copy-Item -LiteralPath $fileItem.FullName -Destination $destPath
                                    $replaced = $true
                                }
                                finally
                                {
                                    # Put the old font back if the swap didn't finish.
                                    if (!$replaced)
                                    {
                                        if (Test-Path -LiteralPath $asidePath)
                                        {
                                            Move-Item -LiteralPath $asidePath -Destination $destPath -Force
                                        }
                                        if ($unloaded)
                                        {
                                            $null = [PSADT.Utilities.FontUtilities]::AddFont($destPath)
                                        }
                                        if ($registered)
                                        {
                                            Set-ADTRegistryKey -LiteralPath $fontsRegKeyPath -Name $registered.Name -Value $registered.Value -InformationAction SilentlyContinue
                                        }
                                    }
                                }
                                try
                                {
                                    Remove-Item -LiteralPath $asidePath -Force -ErrorAction Stop
                                }
                                catch [System.IO.IOException], [System.UnauthorizedAccessException]
                                {
                                    # A Windows without POSIX deletes can't remove a mapped file.
                                    Write-ADTLogEntry -Message "The replaced font file [$asidePath] is still in use, so it was left in place." -Severity Warning
                                }
                            }

                            # Register font resource and set up the font name correctly in the registry.
                            # A registered font is loaded already, unless its file had gone.
                            if (!$registered -or $copied -or $replaced)
                            {
                                $null = [PSADT.Utilities.FontUtilities]::AddFont($destPath)
                            }
                            # An unchanged font keeps the registration it already has.
                            if ($registered -and !$replaced)
                            {
                                $regName = $registered.Name
                            }
                            else
                            {
                                $regName = "$([PSADT.Utilities.FontUtilities]::GetFontTitle($destPath))$($fontTypes[$extension])"
                                Set-ADTRegistryKey -LiteralPath $fontsRegKeyPath -Name $regName -Value $fileItem.Name -InformationAction SilentlyContinue
                            }
                            Write-ADTLogEntry -Message "Successfully installed font [$($fileItem.Name)] as [$regName]."
                        }
                        elseif (Test-Path -LiteralPath $resolvedPath -PathType Container)
                        {
                            # We've got a directory. Get all font files and pipe them through.
                            # The names are escaped for the wildcards -Path reads.
                            $null = $PSBoundParameters.Remove('Path')
                            Get-ChildItem -LiteralPath $resolvedPath -File -Recurse:$Recurse | & { process { if ($fontTypes.ContainsKey($_.Extension.ToLower())) { return [System.Management.Automation.WildcardPattern]::Escape($_.FullName) } } } | Add-ADTFont @PSBoundParameters
                            continue
                        }
                        else
                        {
                            # Whatever we have isn't valid. Throw and let the caller handle it.
                            $naerParams = @{
                                Exception = [System.IO.IOException]::new("The specified Path of [$resolvedPath] could not be found.")
                                Category = [System.Management.Automation.ErrorCategory]::InvalidArgument
                                ErrorId = 'PathInvalidError'
                                TargetObject = $resolvedPath
                                RecommendedAction = "Please confirm the supplied value is correct and try again."
                            }
                            throw (New-ADTErrorRecord @naerParams)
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
                $iafehParams = @{
                    Cmdlet = $PSCmdlet
                    SessionState = $ExecutionContext.SessionState
                    ErrorRecord = $_
                    LogMessage = "Failed to install font [$item]."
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
