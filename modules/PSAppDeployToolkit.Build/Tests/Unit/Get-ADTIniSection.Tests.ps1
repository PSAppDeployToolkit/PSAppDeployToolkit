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
        It 'Warns about a file that starts with a UTF-8 byte order mark' {
            $bomPath = "$TestDrive\Utf8Bom.ini"
            [System.IO.File]::WriteAllText($bomPath, "[MySection]`r`nMyKey=MyValue`r`n[OtherSection]`r`nKey=Value`r`n", [System.Text.UTF8Encoding]::new($true))
            $null = Get-ADTIniSection -FilePath $bomPath -Section 'OtherSection' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Warning' -and $Message -like '*UTF-8 byte order mark*' } -Times 1 -Exactly
        }
        It 'Should return a section' {
            $IniSection = Get-ADTIniSection -FilePath $IniPath -Section 'MySection' -ErrorAction Stop
            $IniSection | Should -BeOfType 'System.Collections.Specialized.OrderedDictionary' # May change to 'System.Collections.Generic.Dictionary[string,string]'
            $IniSection.MyKey | Should -Be 'MyValue'
            $IniSection.MyKey2 | Should -Be 'MyValue2'
        }
        It 'Writes nothing for an empty section' {
            @(Get-ADTIniSection -FilePath $IniPath -Section 'MyEmptySection' -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Raises an error for a missing section' {
            $failure = { Get-ADTIniSection -FilePath $IniPath -Section 'NonExistentSection' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.MethodInvocationException]) -PassThru
            $failure.Exception.InnerException | Should -BeOfType ([System.ArgumentOutOfRangeException])
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Get-ADTIniSection -FilePath $IniPath -Section 'MySection' -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTIniSection') } -Times 0 -Exactly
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
