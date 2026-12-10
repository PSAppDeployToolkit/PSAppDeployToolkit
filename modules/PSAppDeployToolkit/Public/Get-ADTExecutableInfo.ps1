#-----------------------------------------------------------------------------
#
# MARK: Get-ADTExecutableInfo
#
#-----------------------------------------------------------------------------

function Get-ADTExecutableInfo
{
    <#
    .SYNOPSIS
        Retrieves information about any valid Windows PE executable.

    .DESCRIPTION
        The `Get-ADTExecutableInfo` function retrieves information about any valid Windows PE executable, such as version, bitness, and other characteristics.

    .PARAMETER Path
        One or more expandable executable paths to retrieve info from.

    .PARAMETER LiteralPath
        One or more literal executable paths to retrieve info from.

    .PARAMETER InputObject
        A FileInfo object to retrieve executable info from. Available for pipelining.

    .INPUTS
        System.IO.FileInfo

        This function accepts FileInfo objects via the pipeline for processing, such as output from `Get-ChildItem`.

    .OUTPUTS
        PSADT.FileSystem.ExecutableInfo

        This function returns an ExecutableInfo object for the given FilePath.

    .EXAMPLE
        Get-ADTExecutableInfo -LiteralPath C:\Windows\system32\cmd.exe

        Invokes the `Get-ADTExecutableInfo` function and returns an ExecutableInfo object.

    .NOTES
        An active ADT session is NOT required to use this function.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Get-ADTExecutableInfo

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Get-ADTExecutableInfo.ps1
    #>

    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', 'Path', Justification = "This parameter is accessed programmatically via the ParameterSet it's within, which PSScriptAnalyzer doesn't understand.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', 'LiteralPath', Justification = "This parameter is accessed programmatically via the ParameterSet it's within, which PSScriptAnalyzer doesn't understand.")]
    [CmdletBinding()]
    [OutputType([PSADT.FileSystem.ExecutableInfo])]
    param
    (
        [Parameter(Mandatory = $true, ParameterSetName = 'Path')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [SupportsWildcards()]
        [System.String[]]$Path,

        [Parameter(Mandatory = $true, ParameterSetName = 'LiteralPath')]
        [Alias('PSPath')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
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
        [System.IO.FileInfo]$InputObject
    )

    begin
    {
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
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

        # A path that matched nothing has nothing to report.
        if (!$files)
        {
            return
        }

        # Return the executable info for each file, going on past an error only where the error action allows.
        Write-ADTLogEntry -Message "Retrieving executable info for ['$([System.String]::Join("', '", $files.FullName))']."
        foreach ($file in $files)
        {
            $output = try
            {
                try
                {
                    [PSADT.FileSystem.ExecutableInfo]::Get($file.FullName)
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
