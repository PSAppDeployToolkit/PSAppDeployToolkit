#-----------------------------------------------------------------------------
#
# MARK: Test-ADTMachineRegistryKey
#
#-----------------------------------------------------------------------------

function Private:Test-ADTMachineRegistryKey
{
    [CmdletBinding()]
    [OutputType([System.Boolean])]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [System.String]$Path
    )

    # The machine's own keys are in the 64-bit view, whatever this host's bitness.
    $machineKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try
    {
        $key = $machineKey.OpenSubKey($Path)
        if ($null -eq $key)
        {
            return $false
        }
        $key.Dispose()
        return $true
    }
    catch [System.Security.SecurityException]
    {
        # A key the caller can't read still exists.
        return $true
    }
    finally
    {
        $machineKey.Dispose()
    }
}
