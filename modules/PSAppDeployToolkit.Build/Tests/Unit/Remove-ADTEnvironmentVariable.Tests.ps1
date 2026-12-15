BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # The User target is removed for the user the module acts for.
    # The test reads the caller's own hive, and skips unless the two match.
    $target = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -AllowSystemFallback -ErrorAction Stop }
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserTargetIsTheCallers', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserTargetIsTheCallers = ($null -ne $target) -and $target.SID.Equals((Get-ADTCallerSid))
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

AfterAll {
    # A test that fell over can leave a user-scope variable behind.
    Remove-ADTTestVariables
}
Describe 'Remove-ADTEnvironmentVariable' {
    BeforeEach {
        $script:Variable = New-ADTTestVariableName
        [System.Environment]::SetEnvironmentVariable($script:Variable, 'present')
    }

    AfterEach {
        [System.Environment]::SetEnvironmentVariable($script:Variable, $null)
    }

    Context 'Functionality' {
        It 'Removes the variable from this process' {
            Remove-ADTEnvironmentVariable -Variable $script:Variable -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeNullOrEmpty
        }

        It 'Removes the variable from the nominated target alone' -Skip:(!$script:UserTargetIsTheCallers) {
            # The user's copy goes and this process's copy stays.
            [System.Environment]::SetEnvironmentVariable($script:Variable, 'user', [System.EnvironmentVariableTarget]::User)
            try
            {
                Remove-ADTEnvironmentVariable -Variable $script:Variable -Target User -ErrorAction Stop
                [System.Environment]::GetEnvironmentVariable($script:Variable, [System.EnvironmentVariableTarget]::User) | Should -BeNullOrEmpty
                [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeExactly 'present'
            }
            finally
            {
                [System.Environment]::SetEnvironmentVariable($script:Variable, $null, [System.EnvironmentVariableTarget]::User)
            }
        }

        It 'Takes it off the Env drive as well' {
            Remove-ADTEnvironmentVariable -Variable $script:Variable -ErrorAction Stop
            Test-Path -LiteralPath "Env:\$script:Variable" | Should -BeFalse
        }

        It 'Does not object to a variable that was never set' {
            # Deployments clear variables they may or may not have set, so this has to be a no-op.
            { Remove-ADTEnvironmentVariable -Variable "ADTNeverSet$([System.Guid]::NewGuid().ToString('N'))" -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Returns nothing' {
            @(Remove-ADTEnvironmentVariable -Variable $script:Variable -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Leaves the variable alone with -WhatIf' {
            Remove-ADTEnvironmentVariable -Variable $script:Variable -WhatIf -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeExactly 'present'
        }
    }

    Context 'Input Validation' {
        It 'Refuses a blank variable name' {
            { Remove-ADTEnvironmentVariable -Variable '   ' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Remove-ADTEnvironmentVariable'
        }

        It 'Refuses a target it does not know' {
            { Remove-ADTEnvironmentVariable -Variable $script:Variable -Target 'Everywhere' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
