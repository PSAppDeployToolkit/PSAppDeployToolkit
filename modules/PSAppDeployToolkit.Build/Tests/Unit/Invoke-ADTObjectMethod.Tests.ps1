BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester. It is also how the deprecation
    # notice is asserted below.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

Describe 'Invoke-ADTObjectMethod' {
    Context 'Functionality' {
        It 'Invokes a method with no arguments' {
            Invoke-ADTObjectMethod -InputObject '  padded  ' -MethodName 'Trim' -ErrorAction Stop | Should -BeExactly 'padded'
        }

        It 'Invokes a method with positional arguments' {
            Invoke-ADTObjectMethod -InputObject 'abcdef' -MethodName 'Substring' -ArgumentList 2, 3 -ErrorAction Stop | Should -BeExactly 'cde'
        }

        It 'Invokes a method with named arguments' {
            # The Named parameter set, which passes the hashtable's keys through as parameter names.
            Invoke-ADTObjectMethod -InputObject 'abcdef' -MethodName 'Substring' -Parameter @{ startIndex = 2; length = 3 } -ErrorAction Stop | Should -BeExactly 'cde'
        }

        It 'Returns what the method returns, with its own type' {
            Invoke-ADTObjectMethod -InputObject 'abcdef' -MethodName 'IndexOf' -ArgumentList 'c' -ErrorAction Stop | Should -BeOfType ([System.Int32])
        }

        It 'Unrolls what the method returns just the once' {
            # A list holding one array, which comes back as that array rather than as its elements.
            $list = [System.Collections.ArrayList]::new()
            $null = $list.Add([System.Object[]](1, 2))
            $returned = @(Invoke-ADTObjectMethod -InputObject $list -MethodName 'ToArray' -ErrorAction Stop)
            $returned.Count | Should -Be 1
            $returned[0].Count | Should -Be 2
        }

        It 'Lets the failure of a downstream command through as itself' {
            # Handed back outside the function's catch, so the failure is not rethrown as the function's own.
            $failure = { Invoke-ADTObjectMethod -InputObject 'abc' -MethodName 'ToUpper' -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }

        It 'Accepts its parameters positionally' {
            Invoke-ADTObjectMethod '  padded  ' 'Trim' -ErrorAction Stop | Should -BeExactly 'padded'
        }

        It 'Throws when the method does not exist' {
            { Invoke-ADTObjectMethod -InputObject 'abcdef' -MethodName 'NoSuchMethod' -ErrorAction Stop } | Should -Throw -ErrorId 'MissingMethodException,Invoke-ADTObjectMethod'
        }

        It 'Rejects -ArgumentList and -Parameter together' {
            # They sit in different parameter sets, so supplying both is ambiguous rather than merged.
            { Invoke-ADTObjectMethod -InputObject 'abcdef' -MethodName 'Substring' -ArgumentList 2 -Parameter @{ startIndex = 2 } -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Warns that it is deprecated' {
            $null = Invoke-ADTObjectMethod -InputObject '  padded  ' -MethodName 'Trim' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -Times 1 -Exactly -ParameterFilter {
                $Severity -eq 'Warning' -and $Message -match 'deprecated and will be removed'
            }
        }
    }
}
