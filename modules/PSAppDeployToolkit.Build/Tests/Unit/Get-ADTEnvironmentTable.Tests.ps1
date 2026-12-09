BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # A session-0 agent can run with nobody signed in.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserSignedIn', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserSignedIn = $null -ne [PSADT.Foundation.RunAsActiveUser]::GetAsync().ConfigureAwait($false).GetAwaiter().GetResult()
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}

Describe 'Get-ADTEnvironmentTable' {
    Context 'Before initialisation' {
        It 'Refuses to hand back an environment that was never built' {
            { Get-ADTEnvironmentTable -ErrorAction Stop } | Should -Throw -ErrorId 'ADTModuleNotInitialized,Get-ADTEnvironmentTable'
        }
    }

    Context 'After initialisation' {
        BeforeAll {
            Initialize-ADTTestModule -Path $TestDrive
            $script:Environment = Get-ADTEnvironmentTable -ErrorAction Stop
        }

        It 'Returns an environment table' {
            $script:Environment | Should -BeOfType ([PSAppDeployToolkit.Foundation.EnvironmentTable])
        }

        It 'Describes this machine rather than a template' {
            # Compared without regard to case. What identifies the machine is the name, not how it is cased,
            # and the two do not always agree on that: a build agent reports its host name in lower case
            # where a workstation reports it upper.
            #
            # The user name is compared against the token's rather than against $env:USERNAME, which is not
            # the same thing for every account: a process running as LocalSystem carries the machine account
            # in that variable where its token names it SYSTEM, and it is the token the table reports.
            $script:Environment.envComputerName | Should -Be ([System.Net.Dns]::GetHostName())
            $script:Environment.envUserName | Should -BeExactly (Get-ADTCallerAccountName)
        }

        It 'Resolves the toolkit paths it publishes' {
            $script:Environment.envSystem32Directory | Should -BeExactly ([System.Environment]::SystemDirectory)
            $script:Environment.envWinDir | Should -BeExactly $env:SystemRoot
        }

        It 'Carries the logged-on user it will show UI to' -Skip:(!$script:UserSignedIn) {
            # RunAsActiveUser is what every user-facing function keys off, so an initialised module with a
            # user logged on has to have found them.
            $script:Environment.RunAsActiveUser | Should -Not -BeNullOrEmpty
        }

        It 'Hands back the same table the module holds' {
            $script:Environment | Should -Be (InModuleScope PSAppDeployToolkit { $Module.State.Environment })
        }

        It 'Lets the failure of a downstream command through as itself' {
            # Handed back outside the function's catch, so the failure is not rethrown as the function's own.
            $failure = { Get-ADTEnvironmentTable -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }
    }
}
