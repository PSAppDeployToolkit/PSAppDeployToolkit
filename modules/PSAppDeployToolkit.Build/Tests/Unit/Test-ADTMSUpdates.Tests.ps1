BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Test-ADTMSUpdates' {
    Context 'Functionality' {
        It 'Returns a boolean' {
            Test-ADTMSUpdates -KbNumber 'KB0000000' -ErrorAction Stop | Should -BeOfType ([System.Boolean])
        }

        It 'Reports an update that was never issued as absent' {
            Test-ADTMSUpdates -KbNumber 'KB0000000' -ErrorAction Stop | Should -BeFalse
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating. The hotfix lookup is stood in for, so that an answer comes
            # back without the update history.
            Mock -ModuleName PSAppDeployToolkit Get-HotFix { [pscustomobject]@{ HotFixID = 'KB0000000' } }
            $failure = { Test-ADTMSUpdates -KbNumber 'KB0000000' -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Test-ADTMSUpdates') } -Times 0 -Exactly
        }

        It 'Answers $true just the once for an update the hotfix lookup finds' {
            Mock -ModuleName PSAppDeployToolkit Get-HotFix { [pscustomobject]@{ HotFixID = 'KB0000000' } }
            $result = @(Test-ADTMSUpdates -KbNumber 'KB0000000' -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([System.Boolean])
            $result[0] | Should -BeTrue
        }

        It 'Answers $false just the once when the hotfix lookup misses and the update history is empty' {
            # The update session is stood in for by a real COM object, as it is released as one, dressed up so that its
            # searcher reports no history.
            Mock -ModuleName PSAppDeployToolkit Get-HotFix { }
            Mock -ModuleName PSAppDeployToolkit New-Object {
                $session = [System.Management.Automation.PSObject]::AsPSObject((Microsoft.PowerShell.Utility\New-Object -ComObject WScript.Network))
                $session | Add-Member -MemberType ScriptMethod -Name CreateUpdateSearcher -Value {
                    $searcher = [System.Management.Automation.PSObject]::AsPSObject((Microsoft.PowerShell.Utility\New-Object -ComObject WScript.Network))
                    $searcher | Add-Member -MemberType NoteProperty -Name Online -Value $true
                    $searcher | Add-Member -MemberType NoteProperty -Name IncludePotentiallySupersededUpdates -Value $true
                    $searcher | Add-Member -MemberType ScriptMethod -Name GetTotalHistoryCount -Value { 0 }
                    $searcher
                }
                $session
            } -ParameterFilter { $ComObject -eq 'Microsoft.Update.Session' }
            $result = @(Test-ADTMSUpdates -KbNumber 'KB0000000' -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([System.Boolean])
            $result[0] | Should -BeFalse
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -eq 'Unable to detect Windows Update history via COM object.' } -Times 1 -Exactly
        }

        It 'Finds an update this machine actually has' {
            # Read from the machine rather than hard-coded, so the positive case holds anywhere. Skipped
            # where nothing is installed, which is legitimate on a fresh image.
            $installed = Get-HotFix -ErrorAction Ignore | Select-Object -First 1 -ExpandProperty HotFixID
            if (!$installed)
            {
                Set-ItResult -Skipped -Because 'this machine lists no installed updates'
            }
            Test-ADTMSUpdates -KbNumber $installed -ErrorAction Stop | Should -BeTrue
        }

        It 'Takes the KB number positionally' {
            Test-ADTMSUpdates 'KB0000000' -ErrorAction Stop | Should -BeFalse
        }
    }
}
