BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # No mock reaches the body's .NET removal of a block's arguments.
    # Tests that run the body skip while anything is blocked here.
    $machineKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try
    {
        $blockArgumentsFound = $false
        if (($dataKey = $machineKey.OpenSubKey(([PSADT.Foundation.ClientServerUtilities]::MachineDataRegistryPath -replace '^HKEY_LOCAL_MACHINE\\'))))
        {
            try
            {
                $blockArgumentsFound = $null -ne $dataKey.GetValue([PSADT.UserInterface.BlockExecution]::RegistryKeyName)
            }
            finally
            {
                $dataKey.Dispose()
            }
        }
    }
    finally
    {
        $machineKey.Dispose()
    }

    # Nor does one reach the removal of those 4.0.4 to 4.1.8 left in either view.
    foreach ($view in ([Microsoft.Win32.RegistryView]::Registry64, [Microsoft.Win32.RegistryView]::Registry32))
    {
        $viewKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
        try
        {
            if (($legacyKey = $viewKey.OpenSubKey(([PSADT.Foundation.ClientServerUtilities]::MachineRegistryPath -replace '^HKEY_LOCAL_MACHINE\\'))))
            {
                try
                {
                    $blockArgumentsFound = $blockArgumentsFound -or ($null -ne $legacyKey.GetValue('BlockExecutionCommand'))
                }
                finally
                {
                    $legacyKey.Dispose()
                }
            }
        }
        finally
        {
            $viewKey.Dispose()
        }
    }
    $script:NothingBlocked = !$blockArgumentsFound -and !(Get-ItemProperty -Path 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\*\*', 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\*' -Name Debugger -ErrorAction Ignore | & {
            process
            {
                if (($_.Debugger -like '*PSAppDeployToolkit*') -or ($_.Debugger -like '*PSADT.ClientServer.Client.Launcher*'))
                {
                    return $_
                }
            }
        })
}
Describe 'Unblock-ADTAppExecutionInternal' {
    # Contract only. This is the worker Unblock-ADTAppExecution calls and the scheduled task it registers
    # runs at startup, so everything it does is to the machine's execution options and task library.
    Context 'Input Validation' {
        It 'Refuses a blank task name' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                { Unblock-ADTAppExecutionInternal -TaskName '   ' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
            }
        }

        It 'Refuses a name and a set of tasks together' {
            # They are the two ways of naming what to clean up, and one of them has to win.
            InModuleScope -ModuleName PSAppDeployToolkit {
                $task = New-CimInstance -ClassName MSFT_ScheduledTask -Namespace Root/Microsoft/Windows/TaskScheduler -ClientOnly
                { Unblock-ADTAppExecutionInternal -TaskName 'anything' -Tasks $task -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Unblock-ADTAppExecutionInternal'
            }
        }
    }

    Context "Arguments the block's dialog reads" -Skip:(!$script:NothingBlocked) {
        BeforeAll {
            # Runs at once take turns over the machine's client/server keys.
            $script:BlockArgumentsLock = Enter-ADTTestLock -Name 'Global\PSADT.Tests.BlockArguments'
        }

        AfterAll {
            Exit-ADTTestLock -Lock $script:BlockArgumentsLock
        }

        # Mocked registry cmdlets stand in for the machine's own keys.
        # The paths come from the module's constants.
        BeforeEach {
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty { } -ParameterFilter { $null -ne $Path }
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty { } -ParameterFilter { $null -ne $LiteralPath }
            Mock -ModuleName PSAppDeployToolkit Remove-ItemProperty { }
            Mock -ModuleName PSAppDeployToolkit Get-ScheduledTask { }
        }

        It 'Removes them from the machine''s 64-bit view when a 32-bit PowerShell runs it' -Skip:(!(Test-ADTCallerElevated) -or !(Test-Path -LiteralPath "$env:SystemRoot\SysWOW64\WindowsPowerShell\v1.0\powershell.exe")) {
            # A 32-bit PowerShell sees the toolkit's key redirected.
            # The body runs there for real, the way the startup task runs it.
            $toolkitPath = [PSADT.Foundation.ClientServerUtilities]::MachineRegistryPath -replace '^HKEY_LOCAL_MACHINE\\'
            $dataPath = [PSADT.Foundation.ClientServerUtilities]::MachineDataRegistryPath -replace '^HKEY_LOCAL_MACHINE\\'
            $machineKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
            $madeKeys = [System.Collections.Generic.List[System.String]]::new()
            try
            {
                # Only the keys made here are removed afterwards, the data key first.
                foreach ($path in $dataPath, $toolkitPath)
                {
                    $existingKey = $machineKey.OpenSubKey($path)
                    if ($null -eq $existingKey)
                    {
                        $madeKeys.Add($path)
                        continue
                    }
                    $existingKey.Dispose()
                }
                $machineKey.CreateSubKey($toolkitPath).Dispose()
                $dataKey = $machineKey.CreateSubKey($dataPath, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Microsoft.Win32.RegistryOptions]::Volatile)
                try
                {
                    $dataKey.SetValue([PSADT.UserInterface.BlockExecution]::RegistryKeyName, 'serialized arguments')
                    $body = InModuleScope -ModuleName PSAppDeployToolkit { (Get-Command -Name Unblock-ADTAppExecutionInternal).ScriptBlock }
                    $command = "& {$body} -TaskName 'ADTTestOnlyNeverRegistered'"
                    $output = & "$env:SystemRoot\SysWOW64\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -EncodedCommand ([System.Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($command))) 2>&1
                    $output | Should -BeNullOrEmpty
                    $LASTEXITCODE | Should -Be 0
                    $dataKey.GetValue([PSADT.UserInterface.BlockExecution]::RegistryKeyName) | Should -BeNullOrEmpty
                }
                finally
                {
                    $dataKey.DeleteValue([PSADT.UserInterface.BlockExecution]::RegistryKeyName, $false)
                    $dataKey.Dispose()
                }
            }
            finally
            {
                foreach ($path in $madeKeys)
                {
                    $machineKey.DeleteSubKey($path, $false)
                }
                $machineKey.Dispose()
            }
        }

        It 'Removes those 4.0.4 to 4.1.8 left beside the toolkit''s other settings, in the <View> view' -ForEach @(
            @{ View = 'Registry64' }
            @{ View = 'Registry32' }
        ) -Skip:(!(Test-ADTCallerElevated)) {
            # Every stable release from 4.0.4 wrote this value in its host's view. None removed it.
            $subKey = [PSADT.Foundation.ClientServerUtilities]::MachineRegistryPath -replace '^HKEY_LOCAL_MACHINE\\'
            $machineKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $View)
            try
            {
                # Only what the test creates is taken away again.
                $existingKey = $machineKey.OpenSubKey($subKey)
                $keyExisted = $null -ne $existingKey
                if ($keyExisted)
                {
                    $existingKey.Dispose()
                }
                $toolkitKey = $machineKey.CreateSubKey($subKey)
                try
                {
                    $toolkitKey.SetValue('BlockExecutionCommand', 'serialized arguments')
                    InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
                    $toolkitKey.GetValue('BlockExecutionCommand') | Should -BeNullOrEmpty
                }
                finally
                {
                    $toolkitKey.DeleteValue('BlockExecutionCommand', $false)
                    $toolkitKey.Dispose()
                    if (!$keyExisted)
                    {
                        $machineKey.DeleteSubKey($subKey, $false)
                    }
                }
            }
            finally
            {
                $machineKey.Dispose()
            }
        }

        It 'Removes nothing when there are none' {
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ItemProperty -Times 0 -Exactly
        }

        It 'Looks for a task name holding brackets as itself, not as a pattern' {
            # An install name with brackets made the task's own name a pattern it didn't match.
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnly[1]NeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Get-ScheduledTask -Times 1 -Exactly -ParameterFilter { $TaskName -ceq 'ADTTestOnly`[1`]NeverRegistered' }
        }
    }

    Context 'Running as its startup task does' {
        It 'Binds its parameters in a PowerShell that has not loaded the module' {
            # The task's PowerShell has none of the toolkit's types.
            # Only the parameters are bound, keeping the machine's keys untouched.
            $paramBlock = InModuleScope -ModuleName PSAppDeployToolkit { (Get-Command -Name Unblock-ADTAppExecutionInternal).ScriptBlock.Ast.Body.ParamBlock }
            $command = "& { $($paramBlock.Attributes.Extent.Text -join ' ') $($paramBlock.Extent.Text) `$PSCmdlet.ParameterSetName } -TaskName 'ADTTestOnlyNeverRegistered'"
            $output = & (Get-ADTCallerProcessPath) -NoProfile -NonInteractive -EncodedCommand ([System.Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($command))) 2>&1
            $output | Should -Be 'TaskName'
            $LASTEXITCODE | Should -Be 0
        }
    }

    Context 'Ownership of Image File Execution Options keys' -Skip:(!$script:NothingBlocked) {
        # The enumeration is a wildcard over the whole hive, so it returns keys other products wrote and
        # the Debugger test is the only thing keeping their configuration intact. Driven through mocked
        # registry cmdlets because the real ones would be the machine's own execution options.
        BeforeAll {
            # The body also clears the machine's client/server keys.
            $script:BlockArgumentsLock = Enter-ADTTestLock -Name 'Global\PSADT.Tests.BlockArguments'
        }

        AfterAll {
            Exit-ADTTestLock -Lock $script:BlockArgumentsLock
        }

        BeforeEach {
            Mock -ModuleName PSAppDeployToolkit Get-ChildItem { }
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty { } -ParameterFilter { $null -ne $LiteralPath }
            Mock -ModuleName PSAppDeployToolkit Remove-ItemProperty { }
            Mock -ModuleName PSAppDeployToolkit Remove-Item { }
            Mock -ModuleName PSAppDeployToolkit Get-ScheduledTask { }
        }

        It 'Leaves a key alone when it carries no Debugger value' {
            # Windows' own per-path filtering writes MyFilter\FilterFullPath with no Debugger alongside it,
            # and -Name returns the key when either value is present, so the absent one has to be tolerated.
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty -ParameterFilter { $null -ne $Path } -MockWith {
                [pscustomobject]@{
                    FilterFullPath = 'C:\Program Files\Other Product\app.exe'
                    PSParentPath = 'TestRegistry:\NotOurs'
                    PSPath = 'TestRegistry:\NotOurs\MyFilter'
                    PSChildName = 'MyFilter'
                }
            }
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ItemProperty -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-Item -Times 0 -Exactly
        }

        It 'Leaves a key alone when its Debugger belongs to something else' {
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty -ParameterFilter { $null -ne $Path } -MockWith {
                [pscustomobject]@{
                    Debugger = 'C:\Program Files\Other Product\debugger.exe'
                    PSParentPath = 'TestRegistry:\NotOurs'
                    PSPath = 'TestRegistry:\NotOurs\app.exe'
                    PSChildName = 'app.exe'
                }
            }
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ItemProperty -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-Item -Times 0 -Exactly
        }

        It 'Removes a key the toolkit wrote' {
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty -ParameterFilter { $null -ne $Path } -MockWith {
                [pscustomobject]@{
                    Debugger = '"C:\Program Files\PSAppDeployToolkit\PSADT.ClientServer.Client.Launcher.Compatible.exe" /ShowModalDialog'
                    PSParentPath = 'TestRegistry:\Ours'
                    PSPath = 'TestRegistry:\Ours\app.exe'
                    PSChildName = 'app.exe'
                }
            }
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ItemProperty -Times 1 -Exactly -ParameterFilter { $Name -eq 'Debugger' }
        }

        It 'Removes a key the toolkit wrote from a module whose path does not name it' {
            # The current debugger names the toolkit's launcher and no registry key. Only its file name is certain.
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty -ParameterFilter { $null -ne $Path } -MockWith {
                [pscustomobject]@{
                    Debugger = '"C:\Deploy\Toolkit\lib\PSADT.ClientServer.Client.Launcher.Compatible.exe" /ShowModalDialog -BlockExecution True'
                    PSParentPath = 'TestRegistry:\Ours'
                    PSPath = 'TestRegistry:\Ours\app.exe'
                    PSChildName = 'app.exe'
                }
            }
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ItemProperty -Times 1 -Exactly -ParameterFilter { $Name -eq 'Debugger' }
        }

        It 'Removes a key the toolkit wrote whose value name is stored in another case' {
            # A registry value name comes back as whatever case it was written in, and the registry treats
            # them all as one name, so the test for its presence cannot be the one thing that does not.
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty -ParameterFilter { $null -ne $Path } -MockWith {
                [pscustomobject]@{
                    debugger = '"C:\Program Files\PSAppDeployToolkit\PSADT.ClientServer.Client.Launcher.Compatible.exe" /ShowModalDialog'
                    PSParentPath = 'TestRegistry:\Ours'
                    PSPath = 'TestRegistry:\Ours\app.exe'
                    PSChildName = 'app.exe'
                }
            }
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ItemProperty -Times 1 -Exactly -ParameterFilter { $Name -eq 'Debugger' }
        }

        It 'Removes the filter subkey of a key the toolkit wrote' {
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty -ParameterFilter { $null -ne $Path } -MockWith {
                [pscustomobject]@{
                    Debugger = '"C:\Program Files\PSAppDeployToolkit\PSADT.ClientServer.Client.Launcher.Compatible.exe" /ShowModalDialog'
                    FilterFullPath = 'C:\Program Files\Vendor\app.exe'
                    PSParentPath = 'TestRegistry:\Ours'
                    PSPath = 'TestRegistry:\Ours\MyFilter'
                    PSChildName = 'MyFilter'
                }
            }
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ItemProperty -Times 1 -Exactly -ParameterFilter { $Name -eq 'UseFilter' }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-Item -Times 1 -Exactly -ParameterFilter { $LiteralPath -eq 'TestRegistry:\Ours\MyFilter' }
        }

        It 'Removes a filter subkey of its own name the toolkit wrote' {
            # Each blocked path has a filter subkey of its own. The subkey's name can't be relied on.
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty -ParameterFilter { $null -ne $Path } -MockWith {
                [pscustomobject]@{
                    Debugger = '"C:\Program Files\PSAppDeployToolkit\PSADT.ClientServer.Client.Launcher.Compatible.exe" /ShowModalDialog'
                    FilterFullPath = 'C:\Program Files\Vendor\app.exe'
                    PSParentPath = 'TestRegistry:\Ours'
                    PSPath = 'TestRegistry:\Ours\PSAppDeployToolkit_0123'
                    PSChildName = 'PSAppDeployToolkit_0123'
                }
            }
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-Item -Times 1 -Exactly -ParameterFilter { $LiteralPath -eq 'TestRegistry:\Ours\PSAppDeployToolkit_0123' }
        }

        It 'Leaves filtering on while another filter subkey is left' {
            # Another blocked path of that name or another product's filter still needs it.
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty -ParameterFilter { $null -ne $Path } -MockWith {
                [pscustomobject]@{
                    Debugger = '"C:\Program Files\PSAppDeployToolkit\PSADT.ClientServer.Client.Launcher.Compatible.exe" /ShowModalDialog'
                    FilterFullPath = 'C:\Program Files\Vendor\app.exe'
                    PSParentPath = 'TestRegistry:\Ours'
                    PSPath = 'TestRegistry:\Ours\PSAppDeployToolkit_0123'
                    PSChildName = 'PSAppDeployToolkit_0123'
                }
            }
            Mock -ModuleName PSAppDeployToolkit Get-ChildItem { [pscustomobject]@{ PSChildName = 'OtherFilter' } }
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-Item -Times 1 -Exactly -ParameterFilter { $LiteralPath -eq 'TestRegistry:\Ours\PSAppDeployToolkit_0123' }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ItemProperty -Times 0 -Exactly -ParameterFilter { $Name -eq 'UseFilter' }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-Item -Times 0 -Exactly -ParameterFilter { $LiteralPath -eq 'TestRegistry:\Ours' }
        }
    }
}
