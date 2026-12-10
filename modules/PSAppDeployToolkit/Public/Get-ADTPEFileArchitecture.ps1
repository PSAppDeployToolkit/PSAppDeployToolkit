#-----------------------------------------------------------------------------
#
# MARK: Get-ADTPEFileArchitecture
#
#-----------------------------------------------------------------------------

function Get-ADTPEFileArchitecture
{
    <#
    .SYNOPSIS
        Determine if a PE file is a 32-bit or a 64-bit file.

    .DESCRIPTION
        The `Get-ADTPEFileArchitecture` function determines if a PE file is a 32-bit or a 64-bit file by examining the file's image file header.

        PE file extensions: .exe, .dll, .ocx, .drv, .sys, .scr, .efi, .cpl, .fon

    .PARAMETER Path
        One or more expandable executable paths to retrieve info from.

    .PARAMETER LiteralPath
        One or more literal executable paths to retrieve info from.

    .PARAMETER InputObject
        A FileInfo object to retrieve executable info from. Available for pipelining.

    .PARAMETER PassThru
        Returns a FileInfo object with an additional "BinaryType" property containing the PE file architecture, rather than a IMAGE_FILE_MACHINE enum value.

    .INPUTS
        System.IO.FileInfo

        Accepts a FileInfo object from the pipeline.

    .OUTPUTS
        PSADT.Interop.IMAGE_FILE_MACHINE

        By default, this function returns an IMAGE_FILE_MACHINE enum value indicating the file binary type.

    .OUTPUTS
        System.IO.FileInfo

        When the `-PassThru` parameter is provided, a FileInfo object is returned with an additional "BinaryType" property containing the PE file architecture as an IMAGE_FILE_MACHINE enum value.

    .EXAMPLE
        Get-ADTPEFileArchitecture -LiteralPath "$env:SystemRoot\notepad.exe"

    .NOTES
        An active ADT session is NOT required to use this function.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Get-ADTPEFileArchitecture

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Get-ADTPEFileArchitecture.ps1
    #>

    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', 'Path', Justification = "This parameter is accessed programmatically via the ParameterSet it's within, which PSScriptAnalyzer doesn't understand.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', 'LiteralPath', Justification = "This parameter is accessed programmatically via the ParameterSet it's within, which PSScriptAnalyzer doesn't understand.")]
    [CmdletBinding()]
    [OutputType([PSADT.Interop.IMAGE_FILE_MACHINE])]
    [OutputType([System.IO.FileInfo])]
    param
    (
        [Parameter(Mandatory = $true, ParameterSetName = 'Path')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [SupportsWildcards()]
        [System.String[]]$Path,

        [Parameter(Mandatory = $true, ParameterSetName = 'LiteralPath')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [Alias('PSPath', 'FilePath')]
        [System.String[]]$LiteralPath,

        [Parameter(Mandatory = $true, ParameterSetName = 'InputObject', ValueFromPipeline = $true)]
        [ValidateScript({
                # A relative path is taken from PowerShell's location, like the body's.
                if (![System.IO.File]::Exists((Resolve-ADTFileSystemInfoPath -InputObject $_)))
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName InputObject -ProvidedValue $_ -ExceptionMessage 'The specified file does not exist.'))
                }
                return !!$_
            })]
        [System.IO.FileInfo]$InputObject,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$PassThru
    )

    begin
    {
        # Set up required constants for processing each requested file.
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
        [System.Int32]$PE_POINTER_OFFSET = 60; [System.Int32]$MACHINE_OFFSET = 4
        [System.UInt16]$DOS_SIGNATURE = 0x5A4D; [System.UInt32]$NT_SIGNATURE = 0x00004550
        [System.Byte[]]$data = [System.Byte[]]::new(4096)
    }

    process
    {
        # Grab and cache all files, reporting a path that can't be read as this function's own error.
        try
        {
            try
            {
                $files = if (!$PSCmdlet.ParameterSetName.Equals('InputObject'))
                {
                    $gciParams = @{ $PSCmdlet.ParameterSetName = $PSBoundParameters[$PSCmdlet.ParameterSetName] }
                    Get-ChildItem @gciParams -File
                }
                elseif ($InputObject.PSObject.Properties['PSPath'])
                {
                    $InputObject
                }
                else
                {
                    # One made from text takes a relative path from PowerShell's location.
                    [System.IO.FileInfo](Resolve-ADTFileSystemInfoPath -InputObject $InputObject)
                }
            }
            catch
            {
                Write-Error -ErrorRecord $_
            }
        }
        catch
        {
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_
            return
        }

        # Process each found file.
        foreach ($file in $files)
        {
            $output = try
            {
                try
                {
                    # Read the first 4096 bytes of the file.
                    $stream = [System.IO.FileStream]::new($file.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read)
                    try
                    {
                        # A stream can return fewer bytes than asked for, so read until full or exhausted.
                        $bytesRead = 0
                        while ($bytesRead -lt $data.Length)
                        {
                            if (($read = $stream.Read($data, $bytesRead, $data.Length - $bytesRead)) -eq 0)
                            {
                                break
                            }
                            $bytesRead += $read
                        }
                        $stream.Flush()
                    }
                    finally
                    {
                        $stream.Close()
                        $stream.Dispose()
                    }

                    # Confirm this is a PE image, bounding every offset by what was actually read. The
                    # buffer is reused for each file, so past $bytesRead sit the previous file's bytes.
                    $peHeaderOffset = if ($bytesRead -ge ($PE_POINTER_OFFSET + 4)) { [System.BitConverter]::ToInt32($data, $PE_POINTER_OFFSET) } else { -1 }
                    if (($bytesRead -lt 2) -or ([System.BitConverter]::ToUInt16($data, 0) -ne $DOS_SIGNATURE) -or ($peHeaderOffset -lt 0) -or (($peHeaderOffset + $MACHINE_OFFSET + 2) -gt $bytesRead) -or ([System.BitConverter]::ToUInt32($data, $peHeaderOffset) -ne $NT_SIGNATURE))
                    {
                        $naerParams = @{
                            Exception = [System.BadImageFormatException]::new("The file [$($file.FullName)] is not a valid portable executable image.", $file.FullName)
                            Category = [System.Management.Automation.ErrorCategory]::InvalidData
                            ErrorId = 'FileNotPortableExecutable'
                            TargetObject = $file
                            RecommendedAction = "Please supply the path to an executable or library and try again."
                        }
                        throw (New-ADTErrorRecord @naerParams)
                    }

                    # Get the file header from the header's address, factoring in any offsets.
                    $peArchValue = [System.BitConverter]::ToUInt16($data, $peHeaderOffset + $MACHINE_OFFSET)
                    $peArchEnum = [PSADT.Interop.IMAGE_FILE_MACHINE]::IMAGE_FILE_MACHINE_UNKNOWN; $null = [PSADT.Interop.IMAGE_FILE_MACHINE]::TryParse($peArchValue, [ref]$peArchEnum)
                    Write-ADTLogEntry -Message "File [$($file.FullName)] has a detected file architecture of [$peArchEnum]."
                    if ($PassThru)
                    {
                        Add-Member -InputObject $file -MemberType NoteProperty -Name BinaryType -Value $peArchEnum -Force -PassThru
                    }
                    else
                    {
                        $peArchEnum
                    }
                }
                catch
                {
                    Write-Error -ErrorRecord $_
                }
            }
            catch
            {
                Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_
            }

            # Write the result after the catches to let downstream failures through.
            if ($null -ne $output)
            {
                $output
            }
        }
    }

    end
    {
        # Finalize function.
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
