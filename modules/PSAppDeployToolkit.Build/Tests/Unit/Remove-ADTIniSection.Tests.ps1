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
        It 'Warns about a file that starts with a UTF-8 byte order mark' {
            $bomPath = "$TestDrive\Utf8Bom.ini"
            [System.IO.File]::WriteAllText($bomPath, "[MySection]`r`nMyKey=MyValue`r`n[OtherSection]`r`nKey=Value`r`n", [System.Text.UTF8Encoding]::new($true))
            Remove-ADTIniSection -FilePath $bomPath -Section 'OtherSection' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Warning' -and $Message -like '*UTF-8 byte order mark*' } -Times 1 -Exactly
        }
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
                { Remove-ADTIniSection -FilePath $name -Section 'Section' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.IO.FileNotFoundException]) -ErrorId 'LiteralPathNotFound,Remove-ADTIniSection'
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
