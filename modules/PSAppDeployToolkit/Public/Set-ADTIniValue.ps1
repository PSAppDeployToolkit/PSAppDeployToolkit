#-----------------------------------------------------------------------------
#
# MARK: Set-ADTIniValue
#
#-----------------------------------------------------------------------------

function Set-ADTIniValue
{
    <#
    .SYNOPSIS
        Opens an INI file and sets the value of the specified section and key.

    .DESCRIPTION
        The `Set-ADTIniValue` function opens an INI file and sets the value of the specified section and key.

        Windows' INI functions read a file as ANSI unless it starts with a UTF-16 byte order mark (BOM). A UTF-8 BOM hides the file's first section from them, so this function warns about a file that starts with one. A file this function creates starts with a UTF-16 BOM, so text outside the ANSI code page is kept.

    .PARAMETER FilePath
        Path to the INI file. A relative path is taken from PowerShell's current location.

    .PARAMETER Section
        Section within the INI file.

    .PARAMETER Key
        Key within the section of the INI file.

    .PARAMETER Value
        Value for the key within the section of the INI file.

    .PARAMETER Force
        Specifies whether the INI file should be created if it does not already exist. It is created as Unicode, starting with a UTF-16 byte order mark.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Set-ADTIniValue -FilePath "$env:ProgramFilesX86\IBM\Notes\notes.ini" -Section 'Notes' -Key 'KeyFileName' -Value 'MyFile.ID'

        Sets the 'KeyFileName' key in the 'Notes' section of the 'notes.ini' file to 'MyFile.ID'.

    .NOTES
        An active ADT session is NOT required to use this function.

        This function supports the `-WhatIf` and `-Confirm` parameters for testing changes before applying them.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Set-ADTIniValue

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Set-ADTIniValue.ps1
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
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Key,

        [Parameter(Mandatory = $true)]
        [AllowNull()]
        [AllowEmptyString()]
        [System.String]$Value,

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
                # Create the INI file as Unicode if it does not exist.
                if (!$exists)
                {
                    Write-ADTLogEntry -Message "Creating INI file: $FilePath."
                    if ($PSCmdlet.ShouldProcess($FilePath, 'Create INI file'))
                    {
                        $null = [System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($FilePath))
                        [PSADT.Utilities.IniUtilities]::CreateFile($FilePath)
                    }
                }
                elseif ([PSADT.Utilities.IniUtilities]::HasUtf8ByteOrderMark($FilePath))
                {
                    Write-ADTLogEntry -Message "The INI file [$FilePath] starts with a UTF-8 byte order mark, which hides its first section from Windows' INI functions." -Severity Warning
                }

                # Write out the section key/value pair to the file.
                Write-ADTLogEntry -Message "Writing INI value: [FilePath = $FilePath] [Section = $Section] [Key = $Key] [Value = $Value]."
                if ($PSCmdlet.ShouldProcess("$FilePath\$Section\$Key", "Set INI value to [$Value]"))
                {
                    [PSADT.Utilities.IniUtilities]::WriteSectionKeyUnverifiedValue($FilePath, $Section, $Key, $Value)
                }
            }
            catch
            {
                Write-Error -ErrorRecord $_
            }
        }
        catch
        {
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage "Failed to write INI value."
        }
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
