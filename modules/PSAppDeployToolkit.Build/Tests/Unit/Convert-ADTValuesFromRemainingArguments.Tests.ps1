BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}

Describe 'Convert-ADTValuesFromRemainingArguments' {
    Context 'Functionality' {
        # The token-by-token parsing is covered by PowerShellUtilitiesTests on the C# side. What is checked
        # here is the wrapper: that it hands the list over intact and returns something callers can splat.
        It 'Returns a dictionary that can still be added to' {
            # The source insists in capitals that this must not be read-only, because callers adjust it
            # before splatting it onward.
            $values = Convert-ADTValuesFromRemainingArguments -RemainingArguments @('-Name', 'Notepad') -ErrorAction Stop
            $values.IsReadOnly | Should -BeFalse
            $values.Add('Added', 'later')
            $values['Added'] | Should -BeExactly 'later'
        }

        It 'Pairs each parameter with the value that follows it' {
            $values = Convert-ADTValuesFromRemainingArguments -RemainingArguments @('-Name', 'Notepad', '-Count', 3) -ErrorAction Stop
            $values['Name'] | Should -BeExactly 'Notepad'
            $values['Count'] | Should -Be 3
        }

        It 'Turns a parameter with no value into a present switch' {
            $values = Convert-ADTValuesFromRemainingArguments -RemainingArguments @('-Force') -ErrorAction Stop
            $values['Force'] | Should -BeOfType ([System.Management.Automation.SwitchParameter])
            $values['Force'].IsPresent | Should -BeTrue
        }

        It 'Matches parameter names without regard to case' {
            $values = Convert-ADTValuesFromRemainingArguments -RemainingArguments @('-Name', 'Notepad') -ErrorAction Stop
            $values['NAME'] | Should -BeExactly 'Notepad'
        }

        It 'Treats <Case> as no arguments at all' -ForEach @(
            @{ Case = 'null'; Value = $null }
            @{ Case = 'an empty collection'; Value = @() }
        ) {
            # A ValueFromRemainingArguments parameter that bound nothing arrives as null, which the
            # parameter's [AllowNull()] promises to accept.
            $values = Convert-ADTValuesFromRemainingArguments -RemainingArguments $Value -ErrorAction Stop
            $values | Should -Not -BeNullOrEmpty
            $values.Count | Should -Be 0
        }

        It 'Round-trips through a ValueFromRemainingArguments parameter' {
            # How the function is actually reached, rather than with a hand-built list.
            function Test-RemainingArgumentsProbe
            {
                param
                (
                    [Parameter(Mandatory = $false, ValueFromRemainingArguments = $true)]
                    [System.Collections.Generic.IReadOnlyList[System.Object]]$Parameters
                )

                return Convert-ADTValuesFromRemainingArguments -RemainingArguments $Parameters -ErrorAction Stop
            }

            (Test-RemainingArgumentsProbe -Name 'Notepad')['Name'] | Should -BeExactly 'Notepad'
            (Test-RemainingArgumentsProbe).Count | Should -Be 0
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Convert-ADTValuesFromRemainingArguments -RemainingArguments @('-Name', 'Notepad') -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }
    }
}
