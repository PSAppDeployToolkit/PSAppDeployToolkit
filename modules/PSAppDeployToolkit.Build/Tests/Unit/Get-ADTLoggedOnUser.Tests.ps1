BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # A session-0 agent can run with nobody signed in.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserSignedIn', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserSignedIn = $null -ne [PSADT.Foundation.RunAsActiveUser]::GetAsync().ConfigureAwait($false).GetAwaiter().GetResult()

    # A test running in session 0 finds no session of its own listed.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'InSessionZero', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:InSessionZero = $false
    $process = [System.Diagnostics.Process]::GetCurrentProcess()
    try
    {
        $script:InSessionZero = $process.SessionId -eq 0
    }
    finally
    {
        $process.Dispose()
    }
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

Describe 'Get-ADTLoggedOnUser' {
    Context 'Functionality' -Skip:(!$script:UserSignedIn) {
        BeforeAll {
            # Typed rather than wrapped, so that Count is the array's own and not an ETS member that
            # StrictMode withholds from a lone session.
            [PSADT.TerminalServices.SessionInfo[]]$script:Sessions = Get-ADTLoggedOnUser -ErrorAction Stop
        }

        It 'Returns session information' {
            $script:Sessions.Count | Should -BeGreaterThan 0
            $script:Sessions[0] | Should -BeOfType ([PSADT.TerminalServices.SessionInfo])
        }

        It 'Finds the session this test is running in' -Skip:$script:InSessionZero {
            # There is exactly one current session by definition, and it has to be the one the test process
            # belongs to.
            $current = @($script:Sessions | & { process { if ($_.IsCurrentSession) { return $_ } } })
            $current.Count | Should -Be 1
            $process = [System.Diagnostics.Process]::GetCurrentProcess()
            try
            {
                $current[0].SessionId | Should -Be $process.SessionId
            }
            finally
            {
                $process.Dispose()
            }
        }

        It 'Identifies the account signed into the session the test is running in' -Skip:$script:InSessionZero {
            # Not always the account running the test. A deployment runs as LocalSystem inside somebody
            # else's session: the process belongs to the machine and the session belongs to them, so what
            # comes back describes them rather than the caller. A test run through runas is the same.
            $current = $script:Sessions | & { process { if ($_.IsCurrentSession) { return $_ } } } | Select-Object -First 1
            $current.SID.Value | Should -Not -BeNullOrEmpty
            $current.UserName | Should -Not -BeNullOrEmpty
            if (Test-ADTCallerOwnsItsSession)
            {
                $current.SID.Value | Should -BeExactly ((Get-ADTCallerSid).Value)
                $current.UserName | Should -BeExactly (Get-ADTCallerAccountName)
            }
        }

        It 'Splits the account into its domain and user parts' -Skip:$script:InSessionZero {
            $current = $script:Sessions | & { process { if ($_.IsCurrentSession) { return $_ } } } | Select-Object -First 1
            $current.NTAccount.Value | Should -BeExactly "$($current.DomainName)\$($current.UserName)"
        }

        It 'Nominates at most one console session' {
            # More than one would mean the console session could not be identified, which is what the
            # toolkit uses to decide where to show a dialog.
            @($script:Sessions | & { process { if ($_.IsConsoleSession) { return $_ } } }).Count | Should -BeLessOrEqual 1
        }

        It 'Gives every session a distinct id' {
            ($script:Sessions.SessionId | Select-Object -Unique | Measure-Object).Count | Should -Be $script:Sessions.Count
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Get-ADTLoggedOnUser -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTLoggedOnUser') } -Times 0 -Exactly
        }
    }
}
