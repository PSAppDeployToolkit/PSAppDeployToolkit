#-----------------------------------------------------------------------------
#
# MARK: Get-ADTIniSection
#
#-----------------------------------------------------------------------------

function Get-ADTIniSection
{
    <#
    .SYNOPSIS
        Parses an INI file and returns the specified section as an ordered hashtable of key value pairs.

    .DESCRIPTION
        The `Get-ADTIniSection` function parses an INI file and returns the specified section as an ordered hashtable of key value pairs.

        Windows' INI functions read a file as ANSI unless it starts with a UTF-16 byte order mark (BOM). A UTF-8 BOM hides the file's first section from them, so this function warns about a file that starts with one.

    .PARAMETER FilePath
        Path to the INI file.

    .PARAMETER Section
        Section within the INI file.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        Collections.Specialized.OrderedDictionary

        Returns the specified section as an ordered dictionary of key-value pairs. Writes nothing for an empty section. A missing section is an error.

    .EXAMPLE
        Get-ADTIniSection -FilePath "$envProgramFilesX86\IBM\Notes\notes.ini" -Section 'Notes'

        This example retrieves the 'Notes' section from the specified INI file.

    .NOTES
        An active ADT session is NOT required to use this function.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Get-ADTIniSection

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Get-ADTIniSection.ps1
    #>

    [CmdletBinding()]
    [OutputType([Collections.Specialized.OrderedDictionary])]
    param
    (
        [Parameter(Mandatory = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$FilePath,

        [Parameter(Mandatory = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Section
    )

    begin
    {
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
        try
        {
            $FilePath = Resolve-ADTFileSystemPath -LiteralPath $FilePath -File
        }
        catch
        {
            $PSCmdlet.ThrowTerminatingError($_)
        }
    }

    process
    {
        Write-ADTLogEntry -Message "Reading INI section: [FilePath = $FilePath] [Section = $Section]."
        $output = try
        {
            try
            {
                if ([PSADT.Utilities.IniUtilities]::HasUtf8ByteOrderMark($FilePath))
                {
                    Write-ADTLogEntry -Message "The INI file [$FilePath] starts with a UTF-8 byte order mark, which hides its first section from Windows' INI functions." -Severity Warning
                }

                # Get the section from the INI file
                $iniSection = [PSADT.Utilities.IniUtilities]::GetSection($FilePath, $Section)
                if ($null -eq $iniSection -or $iniSection.Count -eq 0)
                {
                    Write-ADTLogEntry -Message "INI section is empty."
                    return
                }
                Write-ADTLogEntry -Message "INI section content: $($iniSection.GetEnumerator() | & { process { "`n$($_.Key)=$($_.Value)" } })"
                $iniSection
            }
            catch
            {
                Write-Error -ErrorRecord $_
            }
        }
        catch
        {
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage "Failed to read INI section."
        }

        # Write the result after the catches to let downstream failures through.
        $output
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
