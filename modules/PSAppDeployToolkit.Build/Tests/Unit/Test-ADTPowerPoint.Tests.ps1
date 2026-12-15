BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # A session-0 agent can run with nobody signed in.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserSignedIn', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserSignedIn = $null -ne [PSADT.Foundation.RunAsActiveUser]::GetAsync().ConfigureAwait($false).GetAwaiter().GetResult()

    # Office registers where PowerPoint is, and the tests needing it running skip without it.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'PowerPointImage', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:PowerPointImage = $null
    if ($appPath = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\POWERPNT.EXE'))
    {
        try
        {
            $image = ([System.String]$appPath.GetValue([System.String]::Empty)).Trim('"')
            if ([System.IO.File]::Exists($image))
            {
                $script:PowerPointImage = $image
            }
        }
        finally
        {
            $appPath.Dispose()
        }
    }
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Test-ADTPowerPoint' {
    Context 'Functionality' {
        It 'Returns a boolean' -Skip:(!$script:UserSignedIn) {
            Test-ADTPowerPoint -ErrorAction Stop | Should -BeOfType ([System.Boolean])
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -Skip:(!$script:UserSignedIn) -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Test-ADTPowerPoint -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Test-ADTPowerPoint') } -Times 0 -Exactly
        }

        It 'Reports no presentation when PowerPoint is not running' {
            # The check looks for a POWERPNT process before anything else, so with none running the answer
            # has to be false regardless of window state.
            if ([PSADT.ProcessManagement.SystemProcessInformation]::Get() | & { process { if ($_.ProcessName -eq 'POWERPNT') { return $_ } } })
            {
                Set-ItResult -Skipped -Because 'PowerPoint is running on this machine'
            }
            Test-ADTPowerPoint -ErrorAction Stop | Assert-ADTTestBoolean -Expected $false
        }
    }

    Context 'With PowerPoint running' -Skip:(!$script:PowerPointImage) -ForEach @(@{ PowerPointImage = $script:PowerPointImage }) {
        BeforeAll {
            # The real PowerPoint is created suspended and never runs or shows anything.
            # The user, window search and notification state are stood in for.
            $script:PowerPoint = Start-ADTTestSuspendedProcess -FilePath $PowerPointImage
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
