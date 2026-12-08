BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Get-ADTIniValue' {
    BeforeAll {
        $IniContent = @"
[MySection]
MyKey=MyValue
MyEmptyKey=
MyWhitespaceKey=
"@
        $IniContent += ' '
        $IniPath = "$TestDrive\IniFile.ini"
        Set-Content -Path $IniPath -Value $IniContent -Encoding Ascii -Force

        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }

    Context 'Functionality' {
        It 'Warns about a file that starts with a UTF-8 byte order mark, and only such a file' {
            $bomPath = "$TestDrive\Utf8Bom.ini"
            [System.IO.File]::WriteAllText($bomPath, "[MySection]`r`nMyKey=MyValue`r`n", [System.Text.UTF8Encoding]::new($true))
            $null = Get-ADTIniValue -FilePath $bomPath -Section 'MySection' -Key 'MyKey' -ErrorAction Stop
            $null = Get-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'MyKey' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Warning' -and $Message -like '*UTF-8 byte order mark*' } -Times 1 -Exactly
        }
        It 'Should return the correct value for a valid Key' {
            Get-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'MyKey' -ErrorAction Stop | Should -Be 'MyValue'
        }
        It 'Should return empty for empty values' {
            Get-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'MyEmptyKey' -ErrorAction Stop | Should -Be ''
        }
        It 'Should return empty for whitespace values' {
            Get-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'MyWhitespaceKey' -ErrorAction Stop | Should -Be ''
        }
        It 'Should return null for a non-existent Section' {
            Get-ADTIniValue -FilePath $IniPath -Section 'NonExistentSection' -Key 'MyKey' -ErrorAction Stop | Should -BeNull
        }
        It 'Should return null for a non-existent Key' {
            Get-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'NonExistentKey' -ErrorAction Stop | Should -BeNull
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Get-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'MyKey' -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTIniValue') } -Times 0 -Exactly
        }
    }

    Context 'Input Validation' {
        It 'Should verify that FilePath is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Get-ADTIniValue'
            }
            { Get-ADTIniValue -FilePath $null -Section 'Anything' -Key 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTIniValue -FilePath '' -Section 'Anything' -Key 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTIniValue -FilePath " `f`n`r`t`v" -Section 'Anything' -Key 'Anything' -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that FilePath exists' {
            { Get-ADTIniValue -FilePath "$TestDrive\DoesNotExist.ini" -Section 'Anything' -Key 'Anything' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.IO.FileNotFoundException]) -ErrorId 'LiteralPathNotFound,Get-ADTIniValue'
        }
        It 'Should verify that Section is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Get-ADTIniValue'
            }
            { Get-ADTIniValue -FilePath $IniPath -Section $null -Key 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTIniValue -FilePath $IniPath -Section '' -Key 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTIniValue -FilePath $IniPath -Section " `f`n`r`t`v" -Key 'Anything' -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that Key is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Get-ADTIniValue'
            }
            { Get-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key $null -ErrorAction Stop } | Should @shouldParams
            { Get-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key '' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
    }
}
