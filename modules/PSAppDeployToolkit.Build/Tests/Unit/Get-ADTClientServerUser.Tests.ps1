BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # A session-0 agent can run with nobody signed in.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserSignedIn', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserSignedIn = $null -ne [PSADT.Foundation.RunAsActiveUser]::GetAsync().ConfigureAwait($false).GetAwaiter().GetResult()

    # Any caller but LocalSystem is its own client/server user. Only one signed into its session has a session to find.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'CallerHasASession', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:CallerHasASession = (Get-ADTCallerSid).IsWellKnown([System.Security.Principal.WellKnownSidType]::LocalSystemSid) -or (Test-ADTCallerOwnsItsSession)
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    function Get-Probe
    {
        param
        (
            [Parameter(Mandatory = $false)]
            [System.Collections.Hashtable]$Splat = @{}
        )

        InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ S = $Splat } {
            Get-ADTClientServerUser @S -ErrorAction Stop
        }
    }
}

Describe 'Get-ADTClientServerUser' {
    Context 'Functionality' {
        BeforeAll {
            $script:User = Get-Probe
        }

        It 'Returns the user the client process would run as' -Skip:(!$script:UserSignedIn) {
            # Everything that shows UI or runs in the user's context resolves the target this way, so a null
            # here is what makes those functions bypass themselves.
            $script:User | Should -BeOfType ([PSADT.Foundation.RunAsActiveUser])
        }

        It 'Agrees with Get-ADTLoggedOnUser about who that is' -Skip:(!$script:UserSignedIn -or !$script:CallerHasASession) {
            $wantedSid = $script:User.SID.Value
            $session = Get-ADTLoggedOnUser -ErrorAction Stop | & { process { if ($_.SID.Value.Equals($wantedSid)) { return $_ } } } | Select-Object -First 1
            $session | Should -Not -BeNullOrEmpty
            $session.NTAccount.Value | Should -BeExactly $script:User.NTAccount.Value
            $session.SessionId | Should -Be $script:User.SessionId
        }

        It 'Splits the account into its domain and user parts' -Skip:(!$script:UserSignedIn) {
            $script:User.NTAccount.Value | Should -BeExactly "$($script:User.DomainName)\$($script:User.UserName)"
        }

        It 'Reports whether that user is a local administrator' -Skip:(!$script:UserSignedIn) {
            $script:User.IsLocalAdmin | Should -BeOfType ([System.Boolean])
        }

        It 'Resolves a named user' -Skip:(!$script:UserSignedIn) {
            $named = Get-Probe -Splat @{ Username = $script:User.UserName; AllowAnyValidSession = $true }
            $named.SID.Value | Should -BeExactly $script:User.SID.Value
        }

        It 'Resolves a named user given with their domain' -Skip:(!$script:UserSignedIn) {
            # Both forms turn up in configuration and on the command line, and each takes its own path
            # through the lookup.
            $named = Get-Probe -Splat @{ Username = $script:User.NTAccount.Value; AllowAnyValidSession = $true }
            $named.SID.Value | Should -BeExactly $script:User.SID.Value
        }

        It 'Returns nothing for a domain-qualified user who is not logged on' {
            @(Get-Probe -Splat @{ Username = 'NoSuchDomain\NoSuchUserIsLoggedOn12345'; AllowAnyValidSession = $true }).Count | Should -Be 0
        }
        It 'Returns nothing for a user who is not logged on' {
            @(Get-Probe -Splat @{ Username = 'NoSuchUserIsLoggedOn12345'; AllowAnyValidSession = $true }).Count | Should -Be 0
        }
    }
}
