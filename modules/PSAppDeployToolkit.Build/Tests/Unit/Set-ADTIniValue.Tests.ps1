BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Set-ADTIniValue' {

    BeforeAll {
        [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'IniContent', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
        $IniContent = @"
[MySection]
MyKey=MyValue
"@
        [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'IniPath', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
        $IniPath = "$TestDrive\IniFile.ini"

        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }
    BeforeEach {
        Set-Content -Path $IniPath -Value $IniContent -Encoding Ascii -Force
    }

    Context 'Functionality' {
        It 'Asks once before creating a missing file and writing to it' {
            # Each question ShouldProcess asks shows as a verbose record under -Verbose.
            $path = "$TestDrive\AskOnce$([System.Guid]::NewGuid().ToString('N')).ini"
            $records = Set-ADTIniValue -FilePath $path -Section 'Section' -Key 'Key' -Value 'Value' -Force -Verbose -ErrorAction Stop 4>&1
            @($records | & { process { if (($_ -is [System.Management.Automation.VerboseRecord]) -and $_.Message.StartsWith('Performing the operation')) { return $_ } } }).Count | Should -Be 1
            [System.IO.File]::ReadAllBytes($path)[0..1] | Should -Be @(0xFF, 0xFE)
        }

        It 'Creates a missing file as Unicode, so text outside the ANSI code page is kept' {
            $newIniPath = "$TestDrive\Unicode\NewIniFile.ini"
            $value = "Checked $([System.Char]0x2713)"
            Set-ADTIniValue -FilePath $newIniPath -Section 'NewSection' -Key 'NewKey' -Value $value -Force -ErrorAction Stop
            ([System.IO.File]::ReadAllBytes($newIniPath)[0..1] -join ',') | Should -Be '255,254'
            Get-ADTIniValue -FilePath $newIniPath -Section 'NewSection' -Key 'NewKey' -ErrorAction Stop | Should -Be $value
        }
        It 'Warns about a file that starts with a UTF-8 byte order mark' {
            $bomPath = "$TestDrive\Utf8Bom.ini"
            [System.IO.File]::WriteAllText($bomPath, "[MySection]`r`nMyKey=MyValue`r`n", [System.Text.UTF8Encoding]::new($true))
            Set-ADTIniValue -FilePath $bomPath -Section 'MySection' -Key 'MyKey' -Value 'NewValue' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Warning' -and $Message -like '*UTF-8 byte order mark*' } -Times 1 -Exactly
        }
        It 'Should update a value in an existing file' {
            Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'MyKey' -Value 'NewValue' -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyKey=NewValue'
        }
        It 'Should add a new key to an existing section' {
            Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'NewKey' -Value 'NewValue' -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyKey=MyValue\r\nNewKey=NewValue'
        }
        It 'Should set a null Value' {
            Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'NullKey' -Value $null -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyKey=MyValue\r\nNullKey=\r\n'
        }
        It 'Should set an empty Value' {
            Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'EmptyKey' -Value '' -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyKey=MyValue\r\nEmptyKey=\r\n'
        }
        It 'Should set a whitespace Value' {
            Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'WhitespaceKey' -Value ' ' -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyKey=MyValue\r\nWhitespaceKey=\s\r\n'
        }
        It 'Should add a new section if it does not exist' {
            Set-ADTIniValue -FilePath $IniPath -Section 'NewSection' -Key 'NewKey' -Value 'NewValue' -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[NewSection\]\r\nNewKey=NewValue'
        }
        It 'Should create a new file if it does not exist when Force is specified' {
            $newIniPath = "$TestDrive\NewIniFile.ini"
            Set-ADTIniValue -FilePath $newIniPath -Section 'NewSection' -Key 'NewKey' -Value 'NewValue' -Force -ErrorAction Stop
            $newIniPath | Should -FileContentMatchMultiline '\[NewSection\]\r\nNewKey=NewValue'
            Remove-Item -Path $newIniPath -Force
        }
    }

    Context 'Relative paths' {
        It 'Writes a relative path where PowerShell is, not to a file of that name on PATH' {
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
                Set-ADTIniValue -FilePath $name -Section 'Section' -Key 'Key' -Value 'new' -Force -ErrorAction Stop
            }
            finally
            {
                $env:PATH = $savedPath
                Pop-Location
            }
            Get-ADTIniValue -FilePath "$onPath\$name" -Section 'Section' -Key 'Key' -ErrorAction Stop | Should -Be 'old'
            Get-ADTIniValue -FilePath "$here\$name" -Section 'Section' -Key 'Key' -ErrorAction Stop | Should -Be 'new'
        }
    }

    Context 'Input Validation' {
        It 'Should verify that FilePath is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Set-ADTIniValue'
            }
            { Set-ADTIniValue -FilePath $null -Section 'Anything' -Key 'Anything' -Value 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTIniValue -FilePath '' -Section 'Anything' -Key 'Anything' -Value 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTIniValue -FilePath " `f`n`r`t`v" -Section 'Anything' -Key 'Anything' -Value 'Anything' -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that FilePath exists if Force is not specified' {
            { Set-ADTIniValue -FilePath "$TestDrive\DoesNotExist.ini" -Section 'Anything' -Key 'Anything' -Value 'Anything' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.IO.FileNotFoundException]) -ErrorId 'LiteralPathNotFound,Set-ADTIniValue'
        }
        It 'Should verify that Section is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Set-ADTIniValue'
            }
            { Set-ADTIniValue -FilePath $IniPath -Section $null -Key 'Anything' -Value 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTIniValue -FilePath $IniPath -Section '' -Key 'Anything' -Value 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTIniValue -FilePath $IniPath -Section " `f`n`r`t`v" -Key 'Anything' -Value 'Anything' -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that Key is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Set-ADTIniValue'
            }
            { Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key $null -Value 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key '' -Value 'Anything' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key " `f`n`r`t`v" -Value 'Anything' -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should allow null/empty/whitespace as Value' {
            { Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'NullKey' -Value $null -ErrorAction Stop } | Should -Not -Throw
            { Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'EmptyKey' -Value '' -ErrorAction Stop } | Should -Not -Throw
            { Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'WhitespaceKey' -Value " `f`t`v" -ErrorAction Stop } | Should -Not -Throw
        }
        It 'Refuses a Value holding a line break, writing nothing' {
            { Set-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'BrokenKey' -Value "one`ntwo" -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.MethodInvocationException]) -ErrorId 'ArgumentException,Set-ADTIniValue'
            $IniPath | Should -Not -FileContentMatch 'BrokenKey'
        }
    }
}
