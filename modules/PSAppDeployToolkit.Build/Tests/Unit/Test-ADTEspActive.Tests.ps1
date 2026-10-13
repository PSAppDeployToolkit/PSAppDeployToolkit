BeforeDiscovery {
    # What draws the page, which the tests below create suspended to stand in for it, where Windows ships one.
    $script:HasWwaHost = [System.IO.File]::Exists("$env:SystemRoot\System32\WWAHost.exe")
}
BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Test-ADTEspActive' {
    Context 'Functionality' {
        It 'Returns a boolean' {
            Test-ADTEspActive -ErrorAction Stop | Should -BeOfType ([System.Boolean])
        }

        It 'Reports no enrolment status page when wwahost is not running' {
            # wwahost is what draws the page, and the function short-circuits on its absence, so this is the
            # first thing it decides.
            if ([PSADT.ProcessManagement.SystemProcessInformation]::Get() | & { process { if ($_.ProcessName -eq 'wwahost') { return $_ } } })
            {
                Set-ItResult -Skipped -Because 'wwahost is running on this machine'
            }
            Test-ADTEspActive -ErrorAction Stop | Should -BeFalse
        }

        It 'Cannot be active once the out-of-box experience has finished and no wwahost is running' {
            if (!(Test-ADTOobeCompleted -ErrorAction Stop))
            {
                Set-ItResult -Skipped -Because 'the out-of-box experience has not finished on this machine'
            }
            if ([PSADT.ProcessManagement.SystemProcessInformation]::Get() | & { process { if ($_.ProcessName -eq 'wwahost') { return $_ } } })
            {
                Set-ItResult -Skipped -Because 'wwahost is running on this machine'
            }
            Test-ADTEspActive -ErrorAction Stop | Should -BeFalse
        }
    }

    # A wwahost that never runs stands in for the one drawing the page, so what is decided past its presence can be
    # reached on any machine. The out-of-box experience, the user and their enrolment data are stood in for too.
    Context 'With wwahost running' -Skip:(!$script:HasWwaHost) {
        BeforeAll {
            $script:WwaHost = Start-ADTTestSuspendedProcess -FilePath "$env:SystemRoot\System32\WWAHost.exe"
            Mock -ModuleName PSAppDeployToolkit Test-ADTOobeCompleted { $true }
        }

        AfterAll {
            $script:WwaHost.Dispose()
        }

        It 'Reports no enrolment status page when wwahost runs only outside the user''s session' {
            # No session has this identifier, so every wwahost is outside it.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 65535, $false) }
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty { }

            Test-ADTEspActive -ErrorAction Stop | Should -BeFalse
            Should -Invoke -ModuleName PSAppDeployToolkit Get-ItemProperty -Times 0 -Exactly
        }

        It 'Reads the user''s enrolment state once wwahost runs in their session' {
            # The wwahost stood in for runs in this caller's session, so the caller is the user here.
            $user = [PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { $user }.GetNewClosure()
            Mock -ModuleName PSAppDeployToolkit Get-ItemProperty { [pscustomobject]@{ IsSyncDone = 0 } }

            Test-ADTEspActive -ErrorAction Stop | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Get-ItemProperty -Times 1 -Exactly -ParameterFilter { $Path -like "*\FirstSync\$($user.SID)" }
        }
    }
}
