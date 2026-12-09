#-----------------------------------------------------------------------------
#
# MARK: Resolve-ADTFileSystemInfoPath
#
#-----------------------------------------------------------------------------

function Private:Resolve-ADTFileSystemInfoPath
{
    [CmdletBinding()]
    [OutputType([System.String])]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateNotNull()]
        [System.IO.FileSystemInfo]$InputObject
    )

    # An item from a provider already knows its full path.
    if ($InputObject.PSObject.Properties['PSPath'])
    {
        return $InputObject.FullName
    }

    # One made from text takes a relative path from PowerShell's location.
    return [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath, $InputObject.ToString()))
}
