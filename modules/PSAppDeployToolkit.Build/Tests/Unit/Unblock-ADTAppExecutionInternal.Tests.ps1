BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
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
                { Unblock-ADTAppExecutionInternal -TaskName 'anything' -Tasks @() -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
            }
        }
    }

    Context "Arguments the block's dialog reads" {
        # Driven through mocked registry cmdlets, as the real ones would be the machine's own keys. The path is built from
        # the module's constant, so the one the function writes out cannot drift from where the module stores them.
        BeforeEach {
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty { } -ParameterFilter { $null -ne $Path }
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty { } -ParameterFilter { $null -ne $LiteralPath }
            Mock -ModuleName PSAppDeployToolkit Remove-ItemProperty { }
            Mock -ModuleName PSAppDeployToolkit Get-ScheduledTask { }
        }

        It 'Removes them from the volatile key the module stores them in' {
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty -ParameterFilter { $LiteralPath -eq "Microsoft.PowerShell.Core\Registry::$([PSADT.Foundation.ClientServerUtilities]::MachineDataRegistryPath)" -and $Name -eq 'BlockExecutionCommand' } -MockWith {
                [pscustomobject]@{ BlockExecutionCommand = 'serialized arguments' }
            }
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ItemProperty -Times 1 -Exactly -ParameterFilter { $LiteralPath -eq "Microsoft.PowerShell.Core\Registry::$([PSADT.Foundation.ClientServerUtilities]::MachineDataRegistryPath)" -and $Name -eq 'BlockExecutionCommand' }
        }

        It 'Removes those 4.0.4 to 4.1.8 left beside the toolkit''s other settings' {
            # Every stable release from 4.0.4 wrote them to a stable value there, and none removed it.
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty -ParameterFilter { $LiteralPath -eq "Microsoft.PowerShell.Core\Registry::$([PSADT.Foundation.ClientServerUtilities]::MachineRegistryPath)" -and $Name -eq 'BlockExecutionCommand' } -MockWith {
                [pscustomobject]@{ BlockExecutionCommand = 'serialized arguments' }
            }
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ItemProperty -Times 1 -Exactly -ParameterFilter { $LiteralPath -eq "Microsoft.PowerShell.Core\Registry::$([PSADT.Foundation.ClientServerUtilities]::MachineRegistryPath)" -and $Name -eq 'BlockExecutionCommand' }
        }

        It 'Removes nothing when there are none' {
            InModuleScope -ModuleName PSAppDeployToolkit { Unblock-ADTAppExecutionInternal -TaskName 'ADTTestOnlyNeverRegistered' -ErrorAction Stop }
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ItemProperty -Times 0 -Exactly
        }
    }

    Context 'Running as its startup task does' {
        It 'Binds its parameters in a PowerShell that has not loaded the module' {
            # The task runs this function's script block in a PowerShell of its own, where none of the toolkit's
            # types exist. Only the parameters are bound there, as the body would act on the machine's own keys.
            $paramBlock = InModuleScope -ModuleName PSAppDeployToolkit { (Get-Command -Name Unblock-ADTAppExecutionInternal).ScriptBlock.Ast.Body.ParamBlock }
            $command = "& { $($paramBlock.Attributes.Extent.Text -join ' ') $($paramBlock.Extent.Text) `$PSCmdlet.ParameterSetName } -TaskName 'ADTTestOnlyNeverRegistered'"
            $output = & (Get-ADTCallerProcessPath) -NoProfile -NonInteractive -EncodedCommand ([System.Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($command))) 2>&1
            $output | Should -Be 'TaskName'
            $LASTEXITCODE | Should -Be 0
        }
    }

    Context 'Ownership of Image File Execution Options keys' {
        # The enumeration is a wildcard over the whole hive, so it returns keys other products wrote and
        # the Debugger test is the only thing keeping their configuration intact. Driven through mocked
        # registry cmdlets because the real ones would be the machine's own execution options.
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
    }
}
