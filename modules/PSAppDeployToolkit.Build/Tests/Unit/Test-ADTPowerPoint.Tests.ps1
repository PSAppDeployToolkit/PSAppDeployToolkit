BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Test-ADTPowerPoint' {
    Context 'Functionality' {
        It 'Returns a boolean' {
            Test-ADTPowerPoint -ErrorAction Stop | Should -BeOfType ([System.Boolean])
        }

        It 'Reports no presentation when PowerPoint is not running' {
            # The check looks for a POWERPNT process before anything else, so with none running the answer
            # has to be false regardless of window state.
            if ([PSADT.ProcessManagement.SystemProcessInformation]::Get() | & { process { if ($_.ProcessName -eq 'POWERPNT') { return $_ } } })
            {
                Set-ItResult -Skipped -Because 'PowerPoint is running on this machine'
            }
            Test-ADTPowerPoint -ErrorAction Stop | Should -BeFalse
        }
    }

    Context 'With PowerPoint running' {
        BeforeAll {
            # A copy of PING named for PowerPoint, created suspended so that it never runs or shows anything. The user, the
            # window search and the notification state are stood in for, so that each check can be made to answer.
            $script:PowerPointImage = "$TestDrive\POWERPNT.EXE"
            Copy-Item -LiteralPath "$env:SystemRoot\System32\PING.EXE" -Destination $script:PowerPointImage
            $script:PowerPoint = Start-ADTTestSuspendedProcess -FilePath $script:PowerPointImage
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
        }

        AfterAll {
            $script:PowerPoint.Dispose()
        }

        It 'Answers <Expected> just the once when <Case>' -ForEach @(
            @{ Case = 'a slide show window is open'; Window = $true; State = 'QUNS_ACCEPTS_NOTIFICATIONS'; Expected = $true }
            @{ Case = 'the user is presenting'; Window = $false; State = 'QUNS_PRESENTATION_MODE'; Expected = $true }
            @{ Case = 'the user is busy'; Window = $false; State = 'QUNS_BUSY'; Expected = $true }
            @{ Case = 'the user takes notifications'; Window = $false; State = 'QUNS_ACCEPTS_NOTIFICATIONS'; Expected = $false }
            @{ Case = 'no notification state comes back'; Window = $false; State = $null; Expected = $false }
        ) {
            $windowFound = $Window
            $stateName = $State
            Mock -ModuleName PSAppDeployToolkit Get-ADTWindowTitle { if ($windowFound) { [pscustomobject]@{ WindowTitle = 'PowerPoint Slide Show' } } }.GetNewClosure()
            Mock -ModuleName PSAppDeployToolkit Get-ADTUserNotificationState { if ($stateName) { [PSADT.Interop.QUERY_USER_NOTIFICATION_STATE]::$stateName } }.GetNewClosure()
            $result = @(Test-ADTPowerPoint -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([System.Boolean])
            $result[0] | Should -Be $Expected
        }
    }
}
