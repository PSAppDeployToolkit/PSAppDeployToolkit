BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Start-ADTMsiProcessAsUser' {
    # Contract only, for the same reason as Start-ADTMsiProcess: it hands a package to Windows Installer,
    # here in the logged-on user's session.
    Context 'Input Validation' {
        It 'Refuses a package that is not there' {
            { Start-ADTMsiProcessAsUser -Action Install -FilePath "$TestDrive\NeverExisted.msi" -ErrorAction Stop } | Should -Throw -ErrorId 'FilePathNotFound,Start-ADTMsiProcessAsUser'
        }

        It 'Refuses an action it does not know' {
            { Start-ADTMsiProcessAsUser -Action 'Frobnicate' -FilePath "$TestDrive\NeverExisted.msi" -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Start-ADTMsiProcessAsUser'
        }

        It 'Requires something to work on' {
            { Start-ADTMsiProcessAsUser -Action Install -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Start-ADTMsiProcessAsUser'
        }
    }

    Context 'Handing back its result' {
        BeforeAll {
            # The user and Start-ADTMsiProcess stood in for, so that nothing reaches Windows Installer.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
            Mock -ModuleName PSAppDeployToolkit Start-ADTMsiProcess { [PSADT.ProcessManagement.ProcessResult]::new(0, $null, $null, $null) }
        }

        It 'Looks up the named user for every piped item' {
            # The lookup used to take the name out of the parameters the next item reuses.
            [System.Guid]::NewGuid(), [System.Guid]::NewGuid() | Start-ADTMsiProcessAsUser -Action Uninstall -Username 'PESTER\User' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMsiProcess -Times 2 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Get-ADTClientServerUser -Times 2 -Exactly -ParameterFilter { $Username -eq 'PESTER\User' }
        }

        It 'Returns nothing unless asked' {
            # Counted rather than piped, as Should cannot tell a null written out from nothing at all.
            @(Start-ADTMsiProcessAsUser -Action Uninstall -ProductCode ([System.Guid]::NewGuid()) -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Lets the failure of a downstream command through as itself' {
            # Handed back outside the function's catch, so the failure is not rethrown as the function's own.
            $failure = { Start-ADTMsiProcessAsUser -Action Uninstall -ProductCode ([System.Guid]::NewGuid()) -PassThru -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }
    }
}
