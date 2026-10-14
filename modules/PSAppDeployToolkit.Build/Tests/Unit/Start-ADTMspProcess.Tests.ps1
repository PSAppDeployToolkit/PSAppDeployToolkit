BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Start-ADTMspProcess' {
    # Contract only. Applying a patch changes installed software on the machine running the tests.
    Context 'Input Validation' {
        It 'Refuses a patch that is not there' {
            { Start-ADTMspProcess -FilePath "$TestDrive\NeverExisted.msp" -ErrorAction Stop } | Should -Throw -ErrorId 'FilePathNotFound,Start-ADTMspProcess'
        }

        It 'Requires a patch to apply' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Start-ADTMspProcess) | Should -BeFalse
        }

        It 'Refuses a blank path' {
            { Start-ADTMspProcess -FilePath '   ' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }

    Context 'Handing back its result' {
        BeforeAll {
            # Start-ADTMsiProcess stood in for, so that no patch is applied.
            Mock -ModuleName PSAppDeployToolkit Start-ADTMsiProcess { [PSADT.ProcessManagement.ProcessResult]::new(0, $null, $null, $null) }
        }

        It 'Returns nothing unless asked' {
            # Counted rather than piped, as Should cannot tell a null written out from nothing at all.
            @(Start-ADTMspProcess -FilePath "$TestDrive\Probe.msp" -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Lets the failure of a downstream command through as itself' {
            # Handed back outside the function's catch, so the failure is not rethrown as the function's own.
            $failure = { Start-ADTMspProcess -FilePath "$TestDrive\Probe.msp" -PassThru -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }
    }
}
