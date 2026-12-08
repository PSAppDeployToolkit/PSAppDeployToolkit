#-----------------------------------------------------------------------------
#
# MARK: Unblock-ADTAppExecutionInternal
#
#-----------------------------------------------------------------------------

function Private:Unblock-ADTAppExecutionInternal
{
    # Built-in attributes only, as the startup task runs this in a PowerShell of its own that has none of the toolkit's types.
    [CmdletBinding(DefaultParameterSetName = 'None')]
    param
    (
        [Parameter(Mandatory = $true, ParameterSetName = 'Tasks')]
        [ValidateNotNullOrEmpty()]
        [Microsoft.Management.Infrastructure.CimInstance[]]$Tasks,

        [Parameter(Mandatory = $true, ParameterSetName = 'TaskName')]
        [ValidateScript({ ![System.String]::IsNullOrWhiteSpace($_) })]
        [System.String]$TaskName
    )

    # Remove Debugger values to unblock processes.
    Get-ItemProperty -Path "Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\*\*", "Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\*" -Name Debugger, FilterFullPath -Verbose:$false -ErrorAction Ignore | & {
        process
        {
            # Debugger is absent on keys carrying only FilterFullPath, and under StrictMode reading it then
            # throws, which at the startup task's ErrorActionPreference of Continue skips this return. Asked
            # for by name, as a list of names is searched case-sensitively while the registry's are not.
            # Earlier debuggers name the toolkit's key, and the current one names the toolkit's launcher.
            if (!$_.PSObject.Properties['Debugger'] -or (($_.Debugger -notlike '*PSAppDeployToolkit*') -and ($_.Debugger -notlike '*PSADT.ClientServer.Client.Launcher*')))
            {
                return
            }

            if ($_.PSObject.Properties['FilterFullPath'])
            {
                # Filtering stays on while another filter subkey is left.
                Write-Verbose -Message "Removing the Image File Execution Options registry key to unblock execution of [$($_.FilterFullPath)]."
                Remove-Item -LiteralPath $_.PSPath -Verbose:$false
                if (!(Get-ChildItem -LiteralPath $_.PSParentPath -Verbose:$false))
                {
                    Remove-ItemProperty -LiteralPath $_.PSParentPath -Name UseFilter -Verbose:$false
                    if (!(Get-ItemProperty -LiteralPath $_.PSParentPath -Verbose:$false))
                    {
                        Remove-Item -LiteralPath $_.PSParentPath -Verbose:$false
                    }
                }
            }
            else
            {
                Write-Verbose -Message "Removing the Image File Execution Options registry key to unblock execution of [$($_.PSChildName)]."
                Remove-ItemProperty -LiteralPath $_.PSPath -Name Debugger -Verbose:$false
                if (!(Get-ChildItem -LiteralPath $_.PSPath -Verbose:$false) -and !(Get-ItemProperty -LiteralPath $_.PSPath -Verbose:$false))
                {
                    Remove-Item -LiteralPath $_.PSPath -Verbose:$false
                }
            }
        }
    }

    # Remove the arguments the block's dialog read, which would otherwise stay until a reboot. The module stores them in the machine's
    # 64-bit view whatever its bitness, under its ClientServerUtilities.MachineDataRegistryPath, written out as the startup task runs
    # this without the toolkit's types.
    $blockExecRegSubKey = 'SOFTWARE\PSAppDeployToolkit\ClientServerData'
    $machineKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try
    {
        # Open the key to write only once they're found there.
        if (($blockExecRegKey = $machineKey.OpenSubKey($blockExecRegSubKey)))
        {
            try
            {
                $blockExecArgsFound = $null -ne $blockExecRegKey.GetValue('BlockExecutionCommand')
            }
            finally
            {
                $blockExecRegKey.Dispose()
            }
            if ($blockExecArgsFound)
            {
                Write-Verbose -Message "Removing the block execution arguments from [HKEY_LOCAL_MACHINE\$blockExecRegSubKey]."
                $blockExecRegKey = $machineKey.OpenSubKey($blockExecRegSubKey, $true)
                try
                {
                    $blockExecRegKey.DeleteValue('BlockExecutionCommand')
                }
                finally
                {
                    $blockExecRegKey.Dispose()
                }
            }
        }
    }
    finally
    {
        $machineKey.Dispose()
    }

    # Remove those 4.0.4 to 4.1.8 kept in a stable value beside the toolkit's other settings and never removed, from either view.
    $legacyRegSubKey = 'SOFTWARE\PSAppDeployToolkit'
    foreach ($view in ([Microsoft.Win32.RegistryView]::Registry64, [Microsoft.Win32.RegistryView]::Registry32))
    {
        $machineKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
        try
        {
            # Open the key to write only once they're found there.
            if (($legacyRegKey = $machineKey.OpenSubKey($legacyRegSubKey)))
            {
                try
                {
                    $legacyArgsFound = $null -ne $legacyRegKey.GetValue('BlockExecutionCommand')
                }
                finally
                {
                    $legacyRegKey.Dispose()
                }
                if ($legacyArgsFound)
                {
                    Write-Verbose -Message "Removing the block execution arguments from [HKEY_LOCAL_MACHINE\$legacyRegSubKey] in the $view view."
                    $legacyRegKey = $machineKey.OpenSubKey($legacyRegSubKey, $true)
                    try
                    {
                        $legacyRegKey.DeleteValue('BlockExecutionCommand')
                    }
                    finally
                    {
                        $legacyRegKey.Dispose()
                    }
                }
            }
        }
        finally
        {
            $machineKey.Dispose()
        }
    }

    # Remove the scheduled task if it exists.
    switch ($PSCmdlet.ParameterSetName)
    {
        TaskName
        {
            Write-Verbose -Message "Deleting Scheduled Task [$TaskName]."
            Get-ScheduledTask -TaskName $TaskName -Verbose:$false -ErrorAction Ignore | Unregister-ScheduledTask -Confirm:$false -Verbose:$false
            break
        }
        Tasks
        {
            Write-Verbose -Message "Deleting Scheduled Tasks ['$([System.String]::Join("', '", $Tasks.TaskName))']."
            $Tasks | Unregister-ScheduledTask -Confirm:$false -Verbose:$false
            break
        }
    }
}
