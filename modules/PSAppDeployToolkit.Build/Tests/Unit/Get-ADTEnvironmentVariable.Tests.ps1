BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # The User target is read for whoever is signed in rather than for the process, so the two agree only
    # when the caller has a session of its own. LocalSystem does not, which makes .NET the wrong oracle
    # rather than the answer wrong. Checking it properly means reading another user's hive.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserTargetIsTheCallers', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserTargetIsTheCallers = !(Get-ADTCallerSid).IsWellKnown([System.Security.Principal.WellKnownSidType]::LocalSystemSid)
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

Describe 'Get-ADTEnvironmentVariable' {
    Context 'Functionality' {
        It 'Reads a variable from the current process' {
            Get-ADTEnvironmentVariable -Variable 'PATH' -ErrorAction Stop | Should -BeExactly $env:PATH
        }

        It 'Returns a string' {
            Get-ADTEnvironmentVariable -Variable 'SystemRoot' -ErrorAction Stop | Should -BeOfType ([System.String])
        }

        It 'Matches the variable name without regard to case' {
            Get-ADTEnvironmentVariable -Variable 'systemroot' -ErrorAction Stop | Should -BeExactly $env:SystemRoot
        }

        It 'Reads from the <Target> target' -ForEach @(
            @{ Target = 'Process' }
            @{ Target = 'Machine' }
        ) {
            # Machine reads the registry rather than the process block, so the two can legitimately differ.
            # The oracle is .NET reading the same target.
            Get-ADTEnvironmentVariable -Variable 'PATH' -Target $Target -ErrorAction Stop | Should -BeExactly ([System.Environment]::GetEnvironmentVariable('PATH', $Target))
        }

        It 'Reads from the User target' -Skip:(!$script:UserTargetIsTheCallers) {
            # Separated from the two above because .NET is only the right oracle here while the caller is
            # the signed-in user. A deployment runs as LocalSystem and this reads the hive of whoever is
            # signed in, where .NET would read the service profile's.
            Get-ADTEnvironmentVariable -Variable 'PATH' -Target User -ErrorAction Stop | Should -BeExactly ([System.Environment]::GetEnvironmentVariable('PATH', [System.EnvironmentVariableTarget]::User))
        }

        It 'Returns nothing for a variable that is not set' {
            Get-ADTEnvironmentVariable -Variable 'ADTNoSuchEnvironmentVariable12345' -ErrorAction Stop | Should -BeNullOrEmpty
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Get-ADTEnvironmentVariable -Variable 'PATH' -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTEnvironmentVariable') } -Times 0 -Exactly
        }

        It 'Rejects a target that does not exist' {
            { Get-ADTEnvironmentVariable -Variable 'PATH' -Target 'NotATarget' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
