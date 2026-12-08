#-----------------------------------------------------------------------------
#
# MARK: Initialize-ADTModuleBuildFunction
#
#-----------------------------------------------------------------------------

function Initialize-ADTModuleBuildFunction
{
    # Note when this build function starts and announce it.
    New-Variable -Name functionStart -Value ([System.DateTime]::UtcNow) -Scope 1 -Force
    Write-Host -Object ('-' * 79) -ForegroundColor DarkMagenta
    Write-ADTBuildLogEntry -Message "Performing build function [$((Get-Variable -Name MyInvocation -Scope 1 -ValueOnly).MyCommand.Name)], please wait..."
}
