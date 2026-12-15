BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # The User target is written for the user the module acts for.
    # The tests read the caller's own hive, and skip unless the two match.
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
Describe 'Set-ADTEnvironmentVariable' {
    BeforeEach {
        $script:Variable = New-ADTTestVariableName
    }

    AfterEach {
        [System.Environment]::SetEnvironmentVariable($script:Variable, $null)
    }

    Context 'This process' {
        It 'Sets the variable' {
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'first' -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeExactly 'first'
        }

        It 'Replaces an existing value' {
            [System.Environment]::SetEnvironmentVariable($script:Variable, 'first')
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'second' -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeExactly 'second'
        }

        It 'Leaves the variable alone with -WhatIf' {
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'first' -WhatIf -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeNullOrEmpty
        }
    }

    Context 'A nominated target' {
        It 'Sets the variable for this process' {
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'first' -Target Process -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeExactly 'first'
        }

        It 'Shows up on the Env drive' {
            # Deployment scripts read these back as $env:Something, so the change has to be visible to
            # the provider and not just to the .NET API.
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'first' -Target Process -ErrorAction Stop
            (Get-Item -LiteralPath "Env:\$script:Variable").Value | Should -BeExactly 'first'
        }

        It 'Appends to an existing list' {
            [System.Environment]::SetEnvironmentVariable($script:Variable, 'first')
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'second' -Target Process -Append -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeExactly "first$([System.IO.Path]::PathSeparator)second"
        }

        It 'Leaves a list alone when what was appended is already in it' {
            [System.Environment]::SetEnvironmentVariable($script:Variable, 'first')
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'first' -Target Process -Append -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeExactly 'first'
        }

        It 'Leaves a multi-entry list alone when what was appended is already in it' {
            # With a single entry, replacing the list with the appended value looks the same as leaving it
            # alone. It takes other entries in the list to see them disappear.
            $list = "first$([System.IO.Path]::PathSeparator)second$([System.IO.Path]::PathSeparator)third"
            [System.Environment]::SetEnvironmentVariable($script:Variable, $list)
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'third' -Target Process -Append -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeExactly $list
        }

        It 'Appends an entry that only occurs inside a longer one' {
            [System.Environment]::SetEnvironmentVariable($script:Variable, "C:\Windows$([System.IO.Path]::PathSeparator)C:\Tools\bin64")
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'C:\Tools\bin' -Target Process -Append -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeExactly "C:\Windows$([System.IO.Path]::PathSeparator)C:\Tools\bin64$([System.IO.Path]::PathSeparator)C:\Tools\bin"
        }

        It 'Removes one entry from a list' {
            [System.Environment]::SetEnvironmentVariable($script:Variable, "first$([System.IO.Path]::PathSeparator)second")
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'first' -Target Process -Remove -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeExactly 'second'
        }

        It 'Leaves the variable alone with -WhatIf' {
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'first' -Target Process -WhatIf -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable) | Should -BeNullOrEmpty
        }
    }

    Context 'A target that is not this process' -Skip:(!$script:UserTargetIsTheCallers) {
        # Append and remove read the current value before writing back, and that read must come from the
        # target scope. The tests above all use the process scope, where the distinction cannot show up.
        #
        # Skipped without a session of its own, since the User target then means somebody else's hive: .NET
        # would be reading the service profile while the toolkit wrote to the signed-in user. Covering it
        # properly means writing into another user's hive.
        AfterEach {
            [System.Environment]::SetEnvironmentVariable($script:Variable, $null, [System.EnvironmentVariableTarget]::User)
        }

        It 'Appends to what the target holds, not to what this process holds' {
            [System.Environment]::SetEnvironmentVariable($script:Variable, 'target', [System.EnvironmentVariableTarget]::User)
            [System.Environment]::SetEnvironmentVariable($script:Variable, 'process')
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'added' -Target User -Append -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable, [System.EnvironmentVariableTarget]::User) | Should -BeExactly "target$([System.IO.Path]::PathSeparator)added"
        }

        It 'Removes from what the target holds, not from what this process holds' {
            [System.Environment]::SetEnvironmentVariable($script:Variable, "keep$([System.IO.Path]::PathSeparator)drop", [System.EnvironmentVariableTarget]::User)
            [System.Environment]::SetEnvironmentVariable($script:Variable, "process$([System.IO.Path]::PathSeparator)drop")
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'drop' -Target User -Remove -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable, [System.EnvironmentVariableTarget]::User) | Should -BeExactly 'keep'
        }

        It 'Appends nothing to a target holding nothing, whatever this process holds' {
            # The case that loses data on a machine PATH: what this process holds is the machine and user
            # values already merged, so appending to that writes every one of those entries into the hive.
            [System.Environment]::SetEnvironmentVariable($script:Variable, 'process')
            Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'added' -Target User -Append -ErrorAction Stop
            [System.Environment]::GetEnvironmentVariable($script:Variable, [System.EnvironmentVariableTarget]::User) | Should -BeExactly 'added'
        }
    }

    Context 'Input Validation' {
        It 'Refuses a blank variable name' {
            { Set-ADTEnvironmentVariable -Variable '   ' -Value 'first' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Set-ADTEnvironmentVariable'
        }

        It 'Refuses a blank value' {
            # Clearing a variable is what Remove-ADTEnvironmentVariable is for.
            { Set-ADTEnvironmentVariable -Variable $script:Variable -Value '   ' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Set-ADTEnvironmentVariable'
        }

        It 'Refuses appending and removing at once' {
            { Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'first' -Append -Remove -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Refuses a target it does not know' {
            { Set-ADTEnvironmentVariable -Variable $script:Variable -Value 'first' -Target 'Everywhere' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
