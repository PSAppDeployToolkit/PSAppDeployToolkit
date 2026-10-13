BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Remove-ADTIniSection' {
    BeforeAll {
        $IniContent = @"
[MySection]
MyKey=MyValue
[MyOtherSection]
MyOtherKey=MyOtherValue
"@
        $IniPath = "$TestDrive\IniFile.ini"
        Set-Content -Path $IniPath -Value $IniContent -Encoding Ascii -Force

        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }

    Context 'Functionality' {
        It 'Should handle removing a non-existent section without changing the file' {
            { Remove-ADTIniSection -FilePath $IniPath -Section 'SectionThatDoesNotExist' -ErrorAction Stop } | Should -Not -Throw
            $IniPath | Should -FileContentMatch '\[MySection\]'
            $IniPath | Should -FileContentMatch 'MyKey=MyValue'
            $IniPath | Should -FileContentMatch '\[MyOtherSection\]'
            $IniPath | Should -FileContentMatch 'MyOtherKey=MyOtherValue'
        }
        It 'Should remove an entire section, leaving other sections intact' {
            Remove-ADTIniSection -FilePath $IniPath -Section 'MySection' -ErrorAction Stop
            $IniPath | Should -Not -FileContentMatch '\[MySection\]'
            $IniPath | Should -Not -FileContentMatch 'MyKey=MyValue'
            $IniPath | Should -FileContentMatchMultiline '\[MyOtherSection\]\r\nMyOtherKey=MyOtherValue\r\n'
        }
    }

    Context 'Input Validation' {
        It 'Should verify that FilePath is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Remove-ADTIniSection'
            }
            { Remove-ADTIniSection -FilePath $null -Section 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Remove-ADTIniSection -FilePath '' -Section 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Remove-ADTIniSection -FilePath " `f`n`r`t`v" -Section 'Anything' -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that FilePath exists' {
            { Remove-ADTIniSection -FilePath "$TestDrive\DoesNotExist.ini" -Section 'Anything' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.IO.FileNotFoundException]) -ErrorId 'LiteralPathNotFound,Remove-ADTIniSection'
        }
        It 'Should verify that Section is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Remove-ADTIniSection'
            }
            { Remove-ADTIniSection -FilePath $IniPath -Section $null -ErrorAction Stop } | Should @shouldParams
            { Remove-ADTIniSection -FilePath $IniPath -Section '' -ErrorAction Stop } | Should @shouldParams
            { Remove-ADTIniSection -FilePath $IniPath -Section " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
    }
}
