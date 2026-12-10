BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Remove-ADTIniValue' {
    BeforeAll {
        $IniContent = @"
[MySection]
MyKey=MyValue
MyOtherKey=MyOtherValue
"@
        $IniPath = "$TestDrive\IniFile.ini"
        Set-Content -Path $IniPath -Value $IniContent -Encoding Ascii -Force

        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }

    Context 'Functionality' {
        It 'Warns about a file that starts with a UTF-8 byte order mark' {
            $bomPath = "$TestDrive\Utf8Bom.ini"
            [System.IO.File]::WriteAllText($bomPath, "[MySection]`r`nMyKey=MyValue`r`n", [System.Text.UTF8Encoding]::new($true))
            Remove-ADTIniValue -FilePath $bomPath -Section 'MySection' -Key 'MyKey' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Warning' -and $Message -like '*UTF-8 byte order mark*' } -Times 1 -Exactly
        }
        It 'Should not throw when removing a non-existent Key' {
            { Remove-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'MissingKey' -ErrorAction Stop } | Should -Not -Throw
            $IniPath | Should -FileContentMatchMultiline 'MyKey=MyValue'
            $IniPath | Should -FileContentMatchMultiline 'MyOtherKey=MyOtherValue'
        }
        It 'Should remove a Key' {
            Remove-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'MyKey' -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyOtherKey=MyOtherValue\r\n'
            $IniPath  | Should -Not -FileContentMatchMultiline 'MyKey='
        }
        It 'Should remove a whole section when no Key is given' {
            # The help's second example. The unbound key used to fail it as an empty name.
            $sectionPath = "$TestDrive\Sections.ini"
            Set-Content -LiteralPath $sectionPath -Value "[Gone]`r`nKey=Value`r`n[Kept]`r`nKey=Value" -Encoding Ascii
            Remove-ADTIniValue -FilePath $sectionPath -Section 'Gone' -ErrorAction Stop
            $sectionPath | Should -Not -FileContentMatch '\[Gone\]'
            $sectionPath | Should -FileContentMatch '\[Kept\]'
        }
    }

    Context 'Relative paths' {
        It 'Refuses a relative path with no file where PowerShell is, leaving a file of that name on PATH' {
            # A file of the same name in a PATH folder used to be changed instead.
            $name = "PesterIni_$([System.Guid]::NewGuid().ToString('N')).ini"
            $onPath = (New-Item -Path "$TestDrive\OnPath" -ItemType Directory -Force).FullName
            $here = (New-Item -Path "$TestDrive\Here" -ItemType Directory -Force).FullName
            [System.IO.File]::WriteAllText("$onPath\$name", "[Section]`r`nKey=old`r`n")
            $savedPath = $env:PATH
            Push-Location -LiteralPath $here
            try
            {
                $env:PATH = "$onPath;$savedPath"
                { Remove-ADTIniValue -FilePath $name -Section 'Section' -Key 'Key' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.IO.FileNotFoundException]) -ErrorId 'LiteralPathNotFound,Remove-ADTIniValue'
            }
            finally
            {
                $env:PATH = $savedPath
                Pop-Location
            }
            Get-ADTIniValue -FilePath "$onPath\$name" -Section 'Section' -Key 'Key' -ErrorAction Stop | Should -Be 'old'
        }
    }

    Context 'Input Validation' {
        It 'Should verify that FilePath is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Remove-ADTIniValue'
            }
            { Remove-ADTIniValue -FilePath $null -Section 'Anything' -Key 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Remove-ADTIniValue -FilePath '' -Section 'Anything' -Key 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Remove-ADTIniValue -FilePath " `f`n`r`t`v" -Section 'Anything' -Key 'Anything' -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that FilePath exists' {
            { Remove-ADTIniValue -FilePath "$TestDrive\DoesNotExist.ini" -Section 'Anything' -Key 'Anything' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.IO.FileNotFoundException]) -ErrorId 'LiteralPathNotFound,Remove-ADTIniValue'
        }
        It 'Should verify that Section is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Remove-ADTIniValue'
            }
            { Remove-ADTIniValue -FilePath $IniPath -Section $null -Key 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Remove-ADTIniValue -FilePath $IniPath -Section '' -Key 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Remove-ADTIniValue -FilePath $IniPath -Section " `f`n`r`t`v" -Key 'Anything' -ErrorAction Stop } | Should @shouldParams

        }
        It 'Should verify that Key is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Remove-ADTIniValue'
            }
            { Remove-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key $null -ErrorAction Stop } | Should @shouldParams
            { Remove-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key '' -ErrorAction Stop } | Should @shouldParams
            { Remove-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
    }
}
