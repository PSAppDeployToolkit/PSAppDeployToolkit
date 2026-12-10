BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    # Nothing in this file may be allowed to reach [Environment]::Exit, which closing the last session
    # would otherwise do from a ConsoleHost with a client process open.
    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}

Describe 'Initialize-ADTModule' {
    Context 'Functionality' {
        It 'Leaves the module unusable until it is called' {
            # The state is what holds all three, so an uninitialized module has none of them to be empty.
            InModuleScope PSAppDeployToolkit { $Module.State } | Should -BeNullOrEmpty
            { Get-ADTConfig -ErrorAction Stop } | Should -Throw -ErrorId 'ADTModuleNotInitialized,Get-ADTConfig'
            { Get-ADTStringTable -ErrorAction Stop } | Should -Throw -ErrorId 'ADTModuleNotInitialized,Get-ADTStringTable'
            { Get-ADTEnvironmentTable -ErrorAction Stop } | Should -Throw -ErrorId 'ADTModuleNotInitialized,Get-ADTEnvironmentTable'
        }

        It 'Populates the config, strings and environment' {
            Initialize-ADTModule -InformationAction SilentlyContinue -ErrorAction Stop
            InModuleScope PSAppDeployToolkit { $Module.State.Config.Count } | Should -BeGreaterThan 0
            InModuleScope PSAppDeployToolkit { $Module.State.StringTable.Count } | Should -BeGreaterThan 0
            InModuleScope PSAppDeployToolkit { $Module.State.Environment } | Should -Not -BeNullOrEmpty
        }

        It 'Marks the module as initialised' {
            Initialize-ADTModule -InformationAction SilentlyContinue -ErrorAction Stop
            Test-ADTModuleInitialized | Should -BeTrue
        }

        It 'Resets the last exit code' {
            # Nothing has exited yet, which is no exit code rather than a successful one. A caller reaching
            # for it before anything has closed is asking a question that has no answer, and gets none.
            Initialize-ADTModule -InformationAction SilentlyContinue -ErrorAction Stop
            InModuleScope PSAppDeployToolkit { (Get-ADTModuleState -ErrorAction Stop).LastExitCode = 1603 }
            Initialize-ADTModule -InformationAction SilentlyContinue -ErrorAction Stop
            InModuleScope PSAppDeployToolkit { Get-ADTModuleExitCode -ErrorAction Stop } | Should -BeNullOrEmpty
        }

        It 'Can be called again to reload the config' {
            # Re-initialising is how a caller picks up a different script directory, so it must not object
            # to already being initialised.
            { Initialize-ADTModule -InformationAction SilentlyContinue -ErrorAction Stop } | Should -Not -Throw
            Test-ADTModuleInitialized | Should -BeTrue
        }

        It 'Adds the variables it is given to the environment' {
            Initialize-ADTModule -AdditionalEnvironmentVariables @{ PesterAddedVariable = 'added-by-test' } -InformationAction SilentlyContinue -ErrorAction Stop
            (Get-ADTEnvironmentTable -ErrorAction Stop).PesterAddedVariable | Should -BeExactly 'added-by-test'
        }

        It 'Hands back nothing an OnInit callback writes' {
            # Open-ADTSession initialises the module before its first session. This output would arrive with it.
            $script:CallbackRan = $false
            function Test-ChattyInitCallback
            {
                $script:CallbackRan = $true
                'stray output'
            }
            Add-ADTModuleCallback -Hookpoint OnInit -Callback (Get-Command Test-ChattyInitCallback) -ErrorAction Stop
            try
            {
                @(Initialize-ADTModule -InformationAction SilentlyContinue -ErrorAction Stop).Count | Should -Be 0
                $script:CallbackRan | Should -BeTrue
            }
            finally
            {
                Clear-ADTModuleCallback -Hookpoint OnInit -ErrorAction Stop
            }
        }
    }

    Context 'Input Validation' {
        It 'Rejects a script directory that does not exist' {
            { Initialize-ADTModule -ScriptDirectory "$TestDrive\NoSuchDirectory" -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidScriptDirectoryParameterValue,Initialize-ADTModule'
        }

        It 'Rejects an empty script directory' {
            # Reaches New-ADTValidateScriptErrorRecord with the empty value the validator rejected, which is
            # the case that used to report a failure against an internal parameter instead.
            { Initialize-ADTModule -ScriptDirectory '' -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidScriptDirectoryParameterValue,Initialize-ADTModule'
        }

        It 'Rejects the same script directory twice' {
            { Initialize-ADTModule -ScriptDirectory $TestDrive, $TestDrive -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }

    Context 'With an open session' {
        BeforeAll {
            Initialize-ADTTestModule -Path $TestDrive
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'InitProbe' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Refuses to reinitialise mid-deployment' {
            # Reloading config underneath a running deployment would change the rules it started under.
            { Initialize-ADTModule -ErrorAction Stop } | Should -Throw -ErrorId 'InitWithActiveSessionError,Initialize-ADTModule'
        }
    }
}
