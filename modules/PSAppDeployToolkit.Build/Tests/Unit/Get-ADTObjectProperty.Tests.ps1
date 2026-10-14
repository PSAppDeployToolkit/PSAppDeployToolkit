BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester. It is also how the deprecation
    # notice is asserted below.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

Describe 'Get-ADTObjectProperty' {
    Context 'Functionality' {
        It 'Reads a property off an object' {
            Get-ADTObjectProperty -InputObject ([System.DateTime]::new(2026, 3, 14)) -PropertyName 'Year' -ErrorAction Stop | Should -Be 2026
        }

        It 'Reads a property off a string' {
            Get-ADTObjectProperty -InputObject 'abcdef' -PropertyName 'Length' -ErrorAction Stop | Should -Be 6
        }

        It 'Reads an indexed property using -ArgumentList' {
            # The reason the function takes an argument list at all: Chars is only reachable with an index.
            Get-ADTObjectProperty -InputObject 'abcdef' -PropertyName 'Chars' -ArgumentList 2 -ErrorAction Stop | Should -Be ([System.Char]'c')
        }

        It 'Unrolls what the property holds just the once' {
            # A property holding one array inside another, which comes back as that inner array rather than its elements.
            $entry = [System.Collections.DictionaryEntry]::new('Key', [System.Object[]]@(, [System.Object[]](1, 2)))
            $returned = @(Get-ADTObjectProperty -InputObject $entry -PropertyName 'Value' -ErrorAction Stop)
            $returned.Count | Should -Be 1
            $returned[0].Count | Should -Be 2
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Get-ADTObjectProperty -InputObject 'abcdef' -PropertyName 'Length' -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTObjectProperty') } -Times 0 -Exactly
        }

        It 'Accepts its parameters positionally' {
            Get-ADTObjectProperty 'abcdef' 'Length' -ErrorAction Stop | Should -Be 6
        }

        It 'Errors when the property does not exist' {
            { Get-ADTObjectProperty -InputObject 'abcdef' -PropertyName 'NoSuchProperty' -ErrorAction Stop } | Should -Throw -ErrorId 'MissingMethodException,Get-ADTObjectProperty'
        }

        It 'Warns that it is deprecated' {
            # The function is slated for removal in 4.3.0, so the notice is part of its contract until then.
            $null = Get-ADTObjectProperty -InputObject 'abcdef' -PropertyName 'Length' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -Times 1 -Exactly -ParameterFilter {
                $Severity -eq 'Warning' -and $Message -match 'deprecated and will be removed'
            }
        }
    }
}
