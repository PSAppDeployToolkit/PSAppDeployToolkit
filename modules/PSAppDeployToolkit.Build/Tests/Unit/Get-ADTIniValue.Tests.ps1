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
