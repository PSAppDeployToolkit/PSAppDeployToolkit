BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Start-ADTMspProcessAsUser' {
    # Contract only, for the same reason as Start-ADTMspProcess.
    Context 'Input Validation' {
        It 'Refuses a patch that is not there' {
            { Start-ADTMspProcessAsUser -FilePath "$TestDrive\NeverExisted.msp" -ErrorAction Stop } | Should -Throw -ErrorId 'FilePathNotFound,Start-ADTMspProcessAsUser'
        }

        It 'Requires a patch to apply' {
            Test-ADTMandatoryParameter -Command (Get-Command Start-ADTMspProcessAsUser) -Parameter FilePath | Should -BeTrue
        }
    }

    Context 'Handing back its result' {
        BeforeAll {
            # The user and Start-ADTMspProcess stood in for, so that no patch is applied.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
            Mock -ModuleName PSAppDeployToolkit Start-ADTMspProcess { [PSADT.ProcessManagement.ProcessResult]::new(0, $null, $null, $null) }
        }

        It 'Returns nothing unless asked' {
            # Counted rather than piped, as Should cannot tell a null written out from nothing at all.
            @(Start-ADTMspProcessAsUser -FilePath "$TestDrive\Probe.msp" -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Lets the failure of a downstream command through as itself' {
            # Handed back outside the function's catch, so the failure is not rethrown as the function's own.
            $failure = { Start-ADTMspProcessAsUser -FilePath "$TestDrive\Probe.msp" -PassThru -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }
    }
}
