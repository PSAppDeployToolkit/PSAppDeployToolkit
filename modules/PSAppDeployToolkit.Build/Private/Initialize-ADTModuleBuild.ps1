#-----------------------------------------------------------------------------
#
# MARK: Initialize-ADTModuleBuild
#
#-----------------------------------------------------------------------------

function Initialize-ADTModuleBuild
{
    # Announce commencement of module build.
    $Script:ModuleBuildState.StartTime = [System.DateTime]::UtcNow
    if (!(Test-ADTBuildingWithinPipeline))
    {
        Show-ADTModuleInitArtwork
    }
    $w32cs = CimCmdlets\Get-CimInstance -ClassName Win32_ComputerSystem
    $machineName = if ($w32cs.PartOfDomain)
    {
        "$([System.Environment]::MachineName).$($w32cs.Domain)"
    }
    else
    {
        [System.Environment]::MachineName
    }
    Write-Host -Object "$($Script:ModuleConstants.ModuleName) Module Build System $($MyInvocation.MyCommand.Module.Version). $($MyInvocation.MyCommand.Module.Copyright.Replace("©", "(C)"))"
    Write-Host -Object "Written by: $($MyInvocation.MyCommand.Module.Author -replace '\.+$')."
    Write-Host -Object "Running as: $(Get-ADTCallerUserName) on $machineName."
    Write-Host -Object "Running on: PowerShell $($PSVersionTable.PSVersion)."
    if (Test-ADTBuildingWithinPipeline)
    {
        Write-Host -Object "Started at: $($Script:ModuleBuildState.StartTime.ToString()) UTC."
    }
    else
    {
        Write-Host -Object "Started at: $($Script:ModuleBuildState.StartTime.ToLocalTime().ToString())."
    }
    Write-Host -Object "Commencing module build operation."
}
