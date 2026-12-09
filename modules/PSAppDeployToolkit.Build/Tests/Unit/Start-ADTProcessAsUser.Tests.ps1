BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # A session-0 agent can run with nobody signed in.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserSignedIn', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserSignedIn = $null -ne [PSADT.Foundation.RunAsActiveUser]::GetAsync().ConfigureAwait($false).GetAwaiter().GetResult()
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Start-ADTProcessAsUser' {
    Context 'Running a process' -Skip:(!$script:UserSignedIn) {
        It 'Returns a result with -PassThru' {
            # The process is started in the logged-on user's session through the client, so this covers
            # that round trip as well as the function itself.
            $result = Start-ADTProcessAsUser -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -PassThru -ErrorAction Stop
            $result | Should -BeOfType ([PSADT.ProcessManagement.ProcessResult])
            $result.ExitCode | Should -Be 0
        }

        It 'Returns nothing unless asked' {
            # Counted rather than piped, as Should cannot tell a null written out from nothing at all.
            @(Start-ADTProcessAsUser -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Lets the failure of a downstream command through as itself' {
            # Handed back outside the function's catch, so the failure is not rethrown as the function's own.
            $failure = { Start-ADTProcessAsUser -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -PassThru -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }

        It 'Captures standard output' {
            (Start-ADTProcessAsUser -FilePath cmd.exe -ArgumentList '/c', 'echo captured-out' -CreateNoWindow -PassThru -ErrorAction Stop).StdOut | Should -Contain 'captured-out'
        }

        It 'Fails on an exit code it was not told about' {
            { Start-ADTProcessAsUser -FilePath cmd.exe -ArgumentList '/c', 'exit 3' -CreateNoWindow -ErrorAction Stop } | Should -Throw -ErrorId 'ProcessExitCodeError,Start-ADTProcessAsUser'
        }

        It 'Accepts an exit code nominated as success' {
            (Start-ADTProcessAsUser -FilePath cmd.exe -ArgumentList '/c', 'exit 3' -CreateNoWindow -PassThru -SuccessExitCodes 3 -ErrorAction Stop).ExitCode | Should -Be 3
        }

        It 'Starts nothing with -WhatIf' {
            @(Start-ADTProcessAsUser -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -PassThru -WhatIf -ErrorAction Stop).Count | Should -Be 0
        }
    }

    Context 'Input Validation' {
        It 'Requires something to run' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Start-ADTProcessAsUser) | Should -BeFalse
        }

        It 'Refuses a blank file path' {
            { Start-ADTProcessAsUser -FilePath '   ' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Start-ADTProcessAsUser'
        }

        It 'Refuses a user that is not an account' {
            { Start-ADTProcessAsUser -Username '' -FilePath cmd.exe -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Refuses a window style alongside no window at all' {
            { Start-ADTProcessAsUser -FilePath cmd.exe -CreateNoWindow -WindowStyle Hidden -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Start-ADTProcessAsUser'
        }
    }
}
