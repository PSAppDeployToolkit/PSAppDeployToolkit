BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}

Describe 'Set-ADTPreferenceVariables' {
    Context 'Functionality' {
        BeforeAll {
            # The function walks the call stack looking for a caller that bound a common parameter, then
            # sets the matching preference variable in the session state it was handed. This probe is that
            # caller. The function writes to a session state PowerShell leaves alone.
            function Get-ProbePreference
            {
                [CmdletBinding()]
                param
                (
                    [Parameter(Mandatory = $true)]
                    [System.String]$Variable
                )

                $target = (New-Module -ScriptBlock { }).SessionState
                InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ State = $target } {
                    Set-ADTPreferenceVariables -SessionState $State -ErrorAction Stop
                }
                return $target.PSVariable.GetValue($Variable)
            }
        }

        It 'Carries -<Parameter> down as $<Variable>' -ForEach @(
            @{ Parameter = 'Verbose'; Value = $true; Variable = 'VerbosePreference'; Expected = [System.Management.Automation.ActionPreference]::Continue }
            @{ Parameter = 'Debug'; Value = $true; Variable = 'DebugPreference'; Expected = [System.Management.Automation.ActionPreference]::Continue }
            @{ Parameter = 'WarningAction'; Value = 'Ignore'; Variable = 'WarningPreference'; Expected = [System.Management.Automation.ActionPreference]::Ignore }
            @{ Parameter = 'InformationAction'; Value = 'Ignore'; Variable = 'InformationPreference'; Expected = [System.Management.Automation.ActionPreference]::Ignore }
        ) {
            # The reason the function exists: a common parameter does not reach a callee on its own, so it is
            # translated into the preference variable the callee will actually read.
            $splat = @{ Variable = $Variable; $Parameter = $Value }
            Get-ProbePreference @splat | Should -Be $Expected
        }

        It 'Leaves -ErrorAction to the functions that read it themselves' {
            # The module's functions handle the caller's error action themselves.
            Get-ProbePreference -Variable 'ErrorActionPreference' -ErrorAction Ignore | Should -Be $global:ErrorActionPreference
        }

        It 'Leaves a preference alone when the caller bound nothing' {
            # With nothing bound, the session state keeps its existing value.
            Get-ProbePreference -Variable 'VerbosePreference' | Should -Be $global:VerbosePreference
        }

        It 'Ignores a switch that was explicitly turned off' {
            # -Verbose:$false is bound but not present, and should not be promoted to Continue.
            Get-ProbePreference -Variable 'VerbosePreference' -Verbose:$false | Should -Not -Be ([System.Management.Automation.ActionPreference]::Continue)
        }

        It 'Rejects a scope of zero' {
            # ValidateGreaterThanZero on -Scope; scope 0 would be the function's own frame, which is useless.
            {
                InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ State = $ExecutionContext.SessionState } {
                    Set-ADTPreferenceVariables -SessionState $State -Scope 0 -ErrorAction Stop
                }
            } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,*'
        }
    }
}
