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

    # Only one made from relative text was resolved against the process's directory.
    $text = $InputObject.ToString()
    if ([System.IO.Path]::IsPathRooted($text) -or ([System.IO.Path]::GetFullPath($text) -ne $InputObject.FullName))
    {
        return $InputObject.FullName
    }

    # Such a path is taken from PowerShell's location instead.
    return [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath, $text))
}
