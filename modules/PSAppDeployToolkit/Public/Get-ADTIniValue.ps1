#-----------------------------------------------------------------------------
#
# MARK: Get-ADTIniValue
#
#-----------------------------------------------------------------------------

function Get-ADTIniValue
{
    <#
    .SYNOPSIS
        Parses an INI file and returns the value of the specified section and key.

    .DESCRIPTION
        The `Get-ADTIniValue` function parses an INI file and returns the value of the specified section and key.

        Windows' INI functions read a file as ANSI unless it starts with a UTF-16 byte order mark (BOM). A UTF-8 BOM hides the file's first section from them, so this function warns about a file that starts with one.

    .PARAMETER FilePath
        Path to the INI file.

    .PARAMETER Section
        Section within the INI file.

    .PARAMETER Key
        Key within the section of the INI file.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.String

        Returns the value of the specified section and key.

    .EXAMPLE
        Get-ADTIniValue -FilePath "$env:ProgramFilesX86\IBM\Notes\notes.ini" -Section 'Notes' -Key 'KeyFileName'

        This example retrieves the value of the 'KeyFileName' key in the 'Notes' section of the specified INI file.

    .NOTES
        An active ADT session is NOT required to use this function.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Get-ADTIniValue

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Get-ADTIniValue.ps1
    #>

    [CmdletBinding()]
    [OutputType([System.String])]
    param
    (
        [Parameter(Mandatory = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$FilePath,

        [Parameter(Mandatory = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Section,

        [Parameter(Mandatory = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Key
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
        Write-ADTLogEntry -Message "Reading INI value: [FilePath = $FilePath] [Section = $Section] [Key = $Key]."
        $output = try
        {
            try
            {
                if ([PSADT.Utilities.IniUtilities]::HasUtf8ByteOrderMark($FilePath))
                {
                    Write-ADTLogEntry -Message "The INI file [$FilePath] starts with a UTF-8 byte order mark, which hides its first section from Windows' INI functions." -Severity Warning
                }

                if ($null -eq ($iniValue = [PSADT.Utilities.IniUtilities]::GetSectionKeyValue($FilePath, $Section, $Key)))
                {
                    Write-ADTLogEntry -Message "No INI value was found for [Key = $Key] in [Section = $Section]. Return `$null."
                    return
                }
                Write-ADTLogEntry -Message "INI value: [Value = '$iniValue']."
                $iniValue
            }
            catch
            {
                Write-Error -ErrorRecord $_
            }
        }
        catch
        {
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage "Failed to read INI value."
        }

        # Written outside the catches above, so that a downstream command's failure reaches the caller as itself.
        $output
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
