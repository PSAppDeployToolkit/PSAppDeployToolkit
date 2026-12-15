BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # A session-0 agent can run with nobody signed in.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserSignedIn', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserSignedIn = $null -ne [PSADT.Foundation.RunAsActiveUser]::GetAsync().ConfigureAwait($false).GetAwaiter().GetResult()
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Start-ADTMspProcessAsUser' {
    # Contract only, for the same reason as Start-ADTMspProcess.
    Context 'Input Validation' {
        It 'Refuses a patch that is not there' -Skip:(!$script:UserSignedIn) {
            { Start-ADTMspProcessAsUser -FilePath "$TestDrive\NeverExisted.msp" -ErrorAction Stop } | Should -Throw -ErrorId 'FilePathNotFound,Start-ADTMspProcessAsUser'
        }

        It 'Requires a patch to apply' {
            Test-ADTMandatoryParameter -Command (Get-Command Start-ADTMspProcessAsUser) -Parameter FilePath | Should -BeTrue
        }
    }

    Context 'Handing back its result' {
        BeforeAll {
            # The user and Start-ADTMspProcess are stood in for. No patch is applied.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
            Mock -ModuleName PSAppDeployToolkit Start-ADTMspProcess { [PSADT.ProcessManagement.ProcessResult]::new(0, $null, $null, $null) }
        }

        It 'Returns nothing unless asked' {
            # Counted rather than piped. Should can't tell a null from nothing.
            @(Start-ADTMspProcessAsUser -FilePath "$TestDrive\Probe.msp" -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Lets the failure of a downstream command through as itself' {
            # The output leaves the function outside its catch.
            $failure = { Start-ADTMspProcessAsUser -FilePath "$TestDrive\Probe.msp" -PassThru -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }

        It 'Hands -NoWait on' {
            Start-ADTMspProcessAsUser -FilePath "$TestDrive\Probe.msp" -NoWait -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMspProcess -Times 1 -Exactly -ParameterFilter { $NoWait -and $RunAsActiveUser }
        }

        It 'Hands -SecureArgumentList on' {
            Start-ADTMspProcessAsUser -FilePath "$TestDrive\Probe.msp" -SecureArgumentList -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMspProcess -Times 1 -Exactly -ParameterFilter { $SecureArgumentList -and $RunAsActiveUser }
        }

        It 'Refuses -NoWait with -<Parameter> at its own call' -ForEach @(
            @{ Parameter = 'SuccessExitCodes'; Value = 0 }
            @{ Parameter = 'RebootExitCodes'; Value = 3010 }
            @{ Parameter = 'IgnoreExitCodes'; Value = '1' }
            @{ Parameter = 'ExitOnProcessFailure'; Value = $true }
        ) {
            $arguments = @{ FilePath = "$TestDrive\Probe.msp"; NoWait = $true; $Parameter = $Value }
            { Start-ADTMspProcessAsUser @arguments -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Start-ADTMspProcessAsUser'
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMspProcess -Times 0 -Exactly
        }
    }
}
