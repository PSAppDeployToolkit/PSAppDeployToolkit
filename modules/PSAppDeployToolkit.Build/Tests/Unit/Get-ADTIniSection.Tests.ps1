BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Get-ADTIniSection' {
    BeforeAll {
        $IniContent = @"
[MySection]
; This is a comment
# This is also a comment
MyKey=MyValue
MyKey2=MyValue2
[MyEmptySection]
"@
        $IniPath = "$TestDrive\IniFile.ini"
        Set-Content -Path $IniPath -Value $IniContent -Encoding Ascii -Force

        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }

    Context 'Functionality' {
        It 'Should return a section' {
            $IniSection = Get-ADTIniSection -FilePath $IniPath -Section 'MySection' -ErrorAction Stop
            $IniSection | Should -BeOfType 'System.Collections.Specialized.OrderedDictionary' # May change to 'System.Collections.Generic.Dictionary[string,string]'
            $IniSection.MyKey | Should -Be 'MyValue'
            $IniSection.MyKey2 | Should -Be 'MyValue2'
        }
        It 'Should return null' {
            $IniSection = Get-ADTIniSection -FilePath $IniPath -Section 'MyEmptySection' -ErrorAction Stop
            $IniSection | Should -BeNullOrEmpty
        }
    }

    Context 'Input Validation' {
        It 'Should verify that FilePath is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Get-ADTIniSection'
            }
            { Get-ADTIniSection -FilePath $null -Section 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTIniSection -FilePath '' -Section 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTIniSection -FilePath " `f`n`r`t`v" -Section 'Anything' -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that FilePath exists' {
            { Get-ADTIniSection -FilePath "$TestDrive\DoesNotExist.ini" -Section 'Anything' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.IO.FileNotFoundException]) -ErrorId 'LiteralPathNotFound,Get-ADTIniSection'
        }
        It 'Should verify that Section is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Get-ADTIniSection'
            }
            { Get-ADTIniSection -FilePath $IniPath -Section $null -ErrorAction Stop } | Should @shouldParams
            { Get-ADTIniSection -FilePath $IniPath -Section '' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTIniSection -FilePath $IniPath -Section " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
    }
}
