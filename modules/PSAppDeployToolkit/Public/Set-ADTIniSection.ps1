#-----------------------------------------------------------------------------
#
# MARK: Set-ADTIniSection
#
#-----------------------------------------------------------------------------

function Set-ADTIniSection
{
    <#
    .SYNOPSIS
        Opens an INI file and sets the values of the specified section.

    .DESCRIPTION
        The `Set-ADTIniSection` function opens an INI file and sets the values of the specified section.

        Windows' INI functions read a file as ANSI unless it starts with a UTF-16 byte order mark (BOM). A UTF-8 BOM hides the file's first section from them, so this function warns about a file that starts with one. A file this function creates starts with a UTF-16 BOM, so text outside the ANSI code page is kept.

    .PARAMETER FilePath
        Path to the INI file. A relative path is taken from PowerShell's current location.

    .PARAMETER Section
        Section within the INI file.

    .PARAMETER Content
        A hashtable or dictionary object containing the key-value pairs to set in the specified section.
        Supply an ordered hashtable to preserve the order of supplied entries. Values can be strings, numbers, booleans, enums, or null.
        Supply `$null` or an empty hashtable in combination with `-Overwrite` to empty an entire section.

    .PARAMETER Overwrite
        Specifies whether the provided INI content should overwrite all existing section content.

        Without it, only the given keys are written and the section's other lines stay as they are.

    .PARAMETER Force
        Specifies whether the INI file should be created if it does not already exist. It is created as Unicode, starting with a UTF-16 byte order mark.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Set-ADTIniSection -FilePath "$envProgramFilesX86\IBM\Notes\notes.ini" -Section 'Notes' -Content ([ordered]@{'KeyFileName' = 'MyFile.ID'; 'KeyFileType' = 'ID'})

        Adds the provided content to the 'Notes' section, preserving input order

    .EXAMPLE
        Set-ADTIniSection -FilePath "$envProgramFilesX86\IBM\Notes\notes.ini" -Section 'Notes' -Content @{'KeyFileName' = 'MyFile.ID'} -Overwrite

        Overwrites the 'Notes' section to only contain the content specified.

    .EXAMPLE
        Set-ADTIniSection -FilePath "$envProgramFilesX86\IBM\Notes\notes.ini" -Section 'Notes' -Content $null -Overwrite

        Sets the 'Notes' section to be empty by sending null content in combination with the `-Overwrite` switch.

    .NOTES
        An active ADT session is NOT required to use this function.

        This function supports the `-WhatIf` and `-Confirm` parameters for testing changes before applying them.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Set-ADTIniSection

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Set-ADTIniSection.ps1
    #>

    [CmdletBinding(SupportsShouldProcess = $true)]
    param
    (
        [Parameter(Mandatory = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$FilePath,

        [Parameter(Mandatory = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Section,

        [Parameter(Mandatory = $true)]
        [AllowNull()]
        [AllowEmptyCollection()]
        [System.Collections.IDictionary]$Content,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$Overwrite,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$Force
    )

    begin
    {
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
        $exists = try
        {
            # Look only where the path points, not for a file of that name elsewhere.
            $FilePath = Resolve-ADTFileSystemPath -LiteralPath $FilePath -File -ResolveOnly
            $FilePath = Resolve-ADTFileSystemPath -LiteralPath $FilePath -File
            $true
        }
        catch
        {
            if ($_.Exception -is [System.IO.FileNotFoundException])
            {
                $FilePath = $_.TargetObject.ResolvedPath
                $false
            }
            if (!$Force)
            {
                $PSCmdlet.ThrowTerminatingError($_)
            }
        }
    }

    process
    {
        try
        {
            try
            {
                # A missing file is created as Unicode under the write's own question.
                if ($exists -and [PSADT.Utilities.IniUtilities]::HasUtf8ByteOrderMark($FilePath))
                {
                    Write-ADTLogEntry -Message "The INI file [$FilePath] starts with a UTF-8 byte order mark, which hides its first section from Windows' INI functions." -Severity Warning
                }

                if ($null -eq $Content)
                {
                    $Content = @{}
                }

                if (!$Overwrite -and ($Content.Count -eq 0))
                {
                    # With nothing to write, a missing file is still created on its own question.
                    if (!$exists -and $PSCmdlet.ShouldProcess($FilePath, 'Create INI file'))
                    {
                        Write-ADTLogEntry -Message "Creating INI file: $FilePath."
                        $null = [System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($FilePath))
                        [PSADT.Utilities.IniUtilities]::CreateFile($FilePath)
                    }
                    Write-ADTLogEntry -Message "No content provided to write to INI section: [FilePath = $FilePath] [Section = $Section]."
                    return
                }

                # Unwrap values cmdlet output left in a PSObject the writer refuses.
                $sectionContent = [ordered]@{}
                foreach ($entry in $Content.GetEnumerator())
                {
                    $entryValue = if ($null -ne $entry.Value)
                    {
                        $entry.Value.PSObject.BaseObject
                    }
                    $sectionContent.Add($entry.Key, $entryValue)
                }

                Write-ADTLogEntry -Message "$(('Writing', 'Overwriting')[$Overwrite.ToBool()]) INI section: [FilePath = $FilePath] [Section = $Section] Content:$($Content.GetEnumerator() | & { process { "`n$($_.Key)=$($_.Value)" } })"
                if ($PSCmdlet.ShouldProcess("$FilePath\$Section", "$(('Write', 'Overwrite')[$Overwrite.ToBool()]) INI section"))
                {
                    if (!$exists)
                    {
                        Write-ADTLogEntry -Message "Creating INI file: $FilePath."
                        $null = [System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($FilePath))
                        [PSADT.Utilities.IniUtilities]::CreateFile($FilePath)
                    }

                    # A merge writes only the given keys, leaving the section's other lines.
                    if ($Overwrite)
                    {
                        [PSADT.Utilities.IniUtilities]::WriteSection($FilePath, $Section, $sectionContent)
                    }
                    else
                    {
                        [PSADT.Utilities.IniUtilities]::WriteSectionKeyValues($FilePath, $Section, $sectionContent)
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
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage "Failed to write INI section."
        }
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
