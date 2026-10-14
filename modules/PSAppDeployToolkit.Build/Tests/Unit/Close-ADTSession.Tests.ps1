BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    # Closing the last session hands over to Exit-ADTInvocation, which calls [Environment]::Exit outright
    # from a ConsoleHost with a client process open. Mocked throughout, so what is covered here is the
    # session teardown rather than the process exit itself.
    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    function Open-Probe
    {
        param
        (
            [Parameter(Mandatory = $false)]
            [System.String]$AppName = 'CloseProbe'
        )

        return Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName $AppName -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
    }
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}

Describe 'Close-ADTSession' {
    Context 'With no session open' {
        It 'Tells the caller there is nothing to close' {
            { Close-ADTSession -NoShellExit -ErrorAction Stop } | Should -Throw -ErrorId 'ADTSessionBufferEmpty,Close-ADTSession'
        }
    }

    Context 'Functionality' {
        AfterEach {
            while (Test-ADTSessionActive)
            {
                Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            }
        }

        It 'Removes the session from the stack' {
            $null = Open-Probe
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            InModuleScope PSAppDeployToolkit { (Get-ADTDeploymentSessions -ErrorAction Stop).Count } | Should -Be 0
        }

        It 'Removes only the innermost session when several are nested' {
            $outer = Open-Probe -AppName 'Outer'
            $null = Open-Probe -AppName 'Inner'
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            InModuleScope PSAppDeployToolkit { (Get-ADTDeploymentSessions -ErrorAction Stop).Count } | Should -Be 1
            (Get-ADTSession -ErrorAction Stop).InstallName | Should -BeExactly $outer.InstallName
        }

        It 'Moves the session into its finalisation phase' {
            $session = Open-Probe
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            $session.InstallPhase | Should -BeExactly 'Finalization'
        }

        It 'Returns the exit code with -PassThru' {
            $null = Open-Probe
            Close-ADTSession -ExitCode 3010 -NoShellExit -PassThru -InformationAction SilentlyContinue -ErrorAction Stop | Should -Be 3010
        }

        It 'Returns nothing without -PassThru' {
            $null = Open-Probe
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop | Should -BeNullOrEmpty
        }

        It 'Records the exit code on the session' {
            $session = Open-Probe
            Close-ADTSession -ExitCode 1618 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            $session.GetExitCode() | Should -Be 1618
        }

        It 'Writes the outcome into the session log' {
            $null = Open-Probe -AppName 'LogClose'
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            $log = Get-ChildItem -LiteralPath (Get-ADTConfig -ErrorAction Stop).Toolkit.LogPath -Recurse -File -Filter '*LogClose*' | Select-Object -First 1
            [System.IO.File]::ReadAllText($log.FullName) | Should -BeLike '*completed*exit code*'
        }

        It 'Hands over to the exit routine only for the last session' {
            # Exit-ADTInvocation is what ends the process, so a nested close must not reach it.
            $null = Open-Probe -AppName 'Outer'
            $null = Open-Probe -AppName 'Inner'
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Exit-ADTInvocation -Times 0 -Exactly

            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Exit-ADTInvocation -Times 1 -Exactly
        }
    }

    Context 'Callbacks' {
        AfterEach {
            while (Test-ADTSessionActive)
            {
                Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            }
            Clear-ADTModuleCallback -Hookpoint PreClose -ErrorAction Stop
            Clear-ADTModuleCallback -Hookpoint OnFinish -ErrorAction Stop
            Clear-ADTModuleCallback -Hookpoint PostClose -ErrorAction Stop
        }

        It 'Holds the OnFinish callbacks back until the last session closes' {
            # OnFinish means the deployment has finished rather than that a session has, so a nested session
            # closing must not fire it and have the caller tear down what the outer session still needs.
            $script:CallbackRan = $false
            function Test-CloseCallback
            {
                $script:CallbackRan = $true
            }
            Add-ADTModuleCallback -Hookpoint OnFinish -Callback (Get-Command Test-CloseCallback) -ErrorAction Stop

            $null = Open-Probe -AppName 'Outer'
            $null = Open-Probe -AppName 'Inner'
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            $script:CallbackRan | Should -BeFalse

            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            $script:CallbackRan | Should -BeTrue
        }
        It 'Invokes the <Hookpoint> callbacks' -ForEach @(
            @{ Hookpoint = 'PreClose' }
            @{ Hookpoint = 'OnFinish' }
            @{ Hookpoint = 'PostClose' }
        ) {
            $script:CallbackRan = $false
            function Test-CloseCallback
            {
                $script:CallbackRan = $true
            }
            Add-ADTModuleCallback -Hookpoint $Hookpoint -Callback (Get-Command Test-CloseCallback) -ErrorAction Stop

            $null = Open-Probe
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            $script:CallbackRan | Should -BeTrue
        }

        It 'Takes nothing the <Hookpoint> callbacks write for a failure' -ForEach @(
            @{ Hookpoint = 'PreClose' }
            @{ Hookpoint = 'OnFinish' }
            @{ Hookpoint = 'PostClose' }
        ) {
            # A callback's failure has a console host forced out at the exit routine, past -NoShellExit, so its output alone
            # must not count as one. The exit routine is stood in for, so it is what it is told that shows.
            $script:CallbackRan = $false
            function Test-ChattyCloseCallback
            {
                $script:CallbackRan = $true
                'stray output'
            }
            Add-ADTModuleCallback -Hookpoint $Hookpoint -Callback (Get-Command Test-ChattyCloseCallback) -ErrorAction Stop

            $null = Open-Probe
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            $script:CallbackRan | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Exit-ADTInvocation -ParameterFilter { !$Force } -Times 1 -Exactly
        }
    }

    Context 'A callback that fails' {
        AfterEach {
            while (Test-ADTSessionActive)
            {
                Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            }
            Clear-ADTModuleCallback -Hookpoint PreClose -ErrorAction Stop
            Clear-ADTModuleCallback -Hookpoint OnFinish -ErrorAction Stop
            Clear-ADTModuleCallback -Hookpoint PostClose -ErrorAction Stop
        }

        It 'Closes the session anyway when a <Hookpoint> callback throws' -ForEach @(
            @{ Hookpoint = 'PreClose' }
            @{ Hookpoint = 'OnFinish' }
            @{ Hookpoint = 'PostClose' }
        ) {
            # A caller's callback failing must not strand the session open, since nothing else is going to
            # close it and the deployment would sit holding its log and its mutex having reported nothing.
            function Test-FailingCallback
            {
                throw 'The callback failed deliberately.'
            }
            Add-ADTModuleCallback -Hookpoint $Hookpoint -Callback (Get-Command Test-FailingCallback) -ErrorAction Stop

            $null = Open-Probe
            Close-ADTSession -ExitCode 42 -NoShellExit -PassThru -InformationAction SilentlyContinue -ErrorAction Stop | Should -Be 42
            Test-ADTSessionActive | Should -BeFalse
        }
    }

    Context 'A session that fails to close' {
        BeforeAll {
            # The failure is only logged, so the log is where it shows.
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
        }

        BeforeEach {
            # Closed underneath Close-ADTSession, so that its own call to Close() throws.
            $null = (Open-Probe -AppName 'FailedClose').Close()
        }

        AfterEach {
            # Taken off the stack rather than closed again, which would fail again, and forever if that
            # failure were what left it there.
            InModuleScope PSAppDeployToolkit { (Get-ADTDeploymentSessions -ErrorAction Stop).Clear() }
        }

        It 'Reports it with exit code 60001' {
            Close-ADTSession -ExitCode 0 -NoShellExit -PassThru -InformationAction SilentlyContinue -ErrorAction Stop | Should -Be 60001
            Should -Invoke -ModuleName PSAppDeployToolkit Exit-ADTInvocation -ParameterFilter { $ExitCode -eq 60001 } -Times 1 -Exactly
        }

        It 'Removes it all the same' {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            Test-ADTSessionActive | Should -BeFalse
        }

        It 'Logs why it could not close it' {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' -and $Message -like '*Failure occurred while closing ADTSession*' } -Times 1 -Exactly
        }
    }
}
