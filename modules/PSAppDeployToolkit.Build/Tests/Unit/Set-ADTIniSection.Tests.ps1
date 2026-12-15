BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Set-ADTIniSection' {
    BeforeAll {
        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }
    BeforeEach {
        $IniContent = @"
[MySection]
MyKey=MyValue
MyKey2=MyValue2
"@
        $IniPath = "$TestDrive\IniFile.ini"
        Set-Content -Path $IniPath -Value $IniContent -Encoding Ascii -Force
    }

    Context 'Functionality' {
        It 'Asks once before creating a missing file and writing to it' {
            # Each question ShouldProcess asks shows as a verbose record under -Verbose.
            $path = "$TestDrive\AskOnce$([System.Guid]::NewGuid().ToString('N')).ini"
            $records = Set-ADTIniSection -FilePath $path -Section 'Section' -Content @{ Key = 'Value' } -Force -Verbose -ErrorAction Stop 4>&1
            @($records | & { process { if (($_ -is [System.Management.Automation.VerboseRecord]) -and $_.Message.StartsWith('Performing the operation')) { return $_ } } }).Count | Should -Be 1
            [System.IO.File]::ReadAllBytes($path)[0..1] | Should -Be @(0xFF, 0xFE)
        }

        It 'Creates a missing file as Unicode, so text outside the ANSI code page is kept' {
            $newIniPath = "$TestDrive\Unicode\NewIniFile.ini"
            $value = "Checked $([System.Char]0x2713)"
            Set-ADTIniSection -FilePath $newIniPath -Section 'NewSection' -Content @{ 'NewKey' = $value } -Force -ErrorAction Stop
            ([System.IO.File]::ReadAllBytes($newIniPath)[0..1] -join ',') | Should -Be '255,254'
            Get-ADTIniValue -FilePath $newIniPath -Section 'NewSection' -Key 'NewKey' -ErrorAction Stop | Should -Be $value
        }
        It 'Warns about a file that starts with a UTF-8 byte order mark' {
            $bomPath = "$TestDrive\Utf8Bom.ini"
            [System.IO.File]::WriteAllText($bomPath, "[MySection]`r`nMyKey=MyValue`r`n", [System.Text.UTF8Encoding]::new($true))
            Set-ADTIniSection -FilePath $bomPath -Section 'OtherSection' -Content @{ 'MyKey' = 'NewValue' } -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Warning' -and $Message -like '*UTF-8 byte order mark*' } -Times 1 -Exactly
        }
        It 'Should merge content into a section by default' {
            $IniSection = [ordered]@{
                'MyKey' = 'MyNewValue'
            }
            Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content $IniSection -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyKey=MyNewValue\r\nMyKey2=MyValue2\r\n'
        }
        It 'Merges a number key the section lacks, keeping the keys it holds, from <Case>' -ForEach @(
            @{ Case = 'a hashtable'; Content = @{ 3 = 'c.dll' } }
            @{ Case = 'an ordered dictionary'; Content = [ordered]@{ 3 = 'c.dll' } }
        ) {
            # A number was taken as a position in the section rather than a key.
            [System.IO.File]::WriteAllText($IniPath, "[Files]`r`n1=a.dll`r`n2=b.dll`r`n")
            Set-ADTIniSection -FilePath $IniPath -Section 'Files' -Content $Content -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[Files\]\r\n1=a.dll\r\n2=b.dll\r\n3=c.dll\r\n'
        }
        It 'Sets a number key by name, not by its position' {
            [System.IO.File]::WriteAllText($IniPath, "[Opts]`r`nalpha=1`r`nbeta=2`r`ngamma=3`r`n")
            Set-ADTIniSection -FilePath $IniPath -Section 'Opts' -Content @{ 1 = 'x' } -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[Opts\]\r\nalpha=1\r\nbeta=2\r\ngamma=3\r\n1=x\r\n'
        }
        It 'Keeps the comments and other lines of a section it merges into' {
            # The merge used to rewrite the section from its keys alone.
            [System.IO.File]::WriteAllText($IniPath, "[List]`r`n; shipped list, set Foo=1 to enable foo`r`nalpha.dll`r`nbeta.dll`r`nKey=1`r`n")
            Set-ADTIniSection -FilePath $IniPath -Section 'List' -Content @{ New = '2' } -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[List\]\r\n; shipped list, set Foo=1 to enable foo\r\nalpha\.dll\r\nbeta\.dll\r\nKey=1\r\nNew=2\r\n'
        }
        It 'Merges a key spelled in other case into the existing key' {
            $IniSection = [ordered]@{
                'mykey' = 'MyNewValue'
            }
            Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content $IniSection -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyKey=MyNewValue\r\nMyKey2=MyValue2\r\n'
            $IniPath | Should -Not -FileContentMatchExactly 'mykey=MyNewValue'
        }
        It 'Should overwrite a section when required' {
            $IniSection = [ordered]@{
                'MyKey' = 'MyNewValue'
                'MyOtherKey' = 'MyOtherValue'
            }
            Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content $IniSection -Overwrite -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyKey=MyNewValue\r\nMyOtherKey=MyOtherValue\r\n'
            $IniPath | Should -Not -FileContentMatch 'MyKey2=MyValue2'
        }
        It 'Should leave a section untouched with empty hashtable input by default' {
            Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content @{} -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyKey=MyValue\r\nMyKey2=MyValue2\r\n'
        }
        It 'Should leave a section untouched with null input by default' {
            Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content $null -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyKey=MyValue\r\nMyKey2=MyValue2\r\n'
        }
        It 'Should overwrite a section to be empty with empty hashtable input when required' {
            Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content @{} -Overwrite -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\n$'
            $IniPath | Should -Not -FileContentMatch 'MyKey=MyValue'
        }
        It 'Should overwrite a section to be empty with null input when required' {
            Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content $null -Overwrite -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\n$'
            $IniPath | Should -Not -FileContentMatch 'MyKey=MyValue'
        }
        It 'Should create a new file if it does not exist when Force is specified' {
            $newIniPath = "$TestDrive\NewIniFile.ini"
            Set-ADTIniSection -FilePath $newIniPath -Section 'NewSection' -Content @{'NewKey' = 'NewValue' } -Force -ErrorAction Stop
            $newIniPath | Should -FileContentMatchMultiline '\[NewSection\]\r\nNewKey=NewValue'
            Remove-Item -Path $newIniPath -Force
        }
        It 'Should handle string / number / bool / null inputs' {
            $IniSection = [ordered]@{
                'StringKey' = 'StringValue'
                'EmptyKey' = ''
                'IntKey' = 123
                'DoubleKey' = 1.23
                'BoolKey' = $true
                'NullKey' = $null
            }
            # A comma-decimal culture shows a number written in the current culture.
            $current = [System.Threading.Thread]::CurrentThread.CurrentCulture
            try
            {
                [System.Threading.Thread]::CurrentThread.CurrentCulture = [System.Globalization.CultureInfo]::GetCultureInfo('de-DE')
                Set-ADTIniSection -FilePath $IniPath -Section 'NewSection' -Content $IniSection -ErrorAction Stop
            }
            finally
            {
                [System.Threading.Thread]::CurrentThread.CurrentCulture = $current
            }
            $IniPath | Should -FileContentMatchMultiline '\[NewSection\]\r\nStringKey=StringValue\r\nEmptyKey=\r\nIntKey=123\r\nDoubleKey=1\.23\r\nBoolKey=True\r\nNullKey=\r\n'
        }
        It 'Writes a value that came from cmdlet output, <Case>' -ForEach @(
            @{ Case = 'merging'; Overwrite = $false }
            @{ Case = 'overwriting'; Overwrite = $true }
        ) {
            # Cmdlet output arrives wrapped in a PSObject. The section writer used to refuse that.
            Set-Content -LiteralPath "$TestDrive\Source.txt" -Value 'FromFile'
            Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content @{ 'MyKey' = (Get-Content -LiteralPath "$TestDrive\Source.txt" -First 1) } -Overwrite:$Overwrite -ErrorAction Stop
            Get-ADTIniValue -FilePath $IniPath -Section 'MySection' -Key 'MyKey' -ErrorAction Stop | Should -BeExactly 'FromFile'
        }
        It 'Adds the section to an existing file that holds no sections' {
            [System.IO.File]::WriteAllText($IniPath, '')
            Set-ADTIniSection -FilePath $IniPath -Section 'NewSection' -Content @{ 'NewKey' = 'NewValue' } -ErrorAction Stop
            $IniPath | Should -FileContentMatchMultiline '\[NewSection\]\r\nNewKey=NewValue'
        }
        It 'Raises a file it cannot write, leaving the section as it was' {
            # Held unshared, the write of the first key fails.
            $holder = [System.IO.File]::Open($IniPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
            try
            {
                $failure = { Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content @{ 'MyKey' = 'MyNewValue' } -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.MethodInvocationException]) -PassThru
                $failure.Exception.InnerException | Should -BeOfType ([System.IO.FileLoadException])
            }
            finally
            {
                $holder.Dispose()
            }
            $IniPath | Should -FileContentMatchMultiline '\[MySection\]\r\nMyKey=MyValue\r\nMyKey2=MyValue2\r\n'
        }
        It 'Creates nothing and reports nothing for a missing file under -WhatIf with -Force' {
            $newIniPath = "$TestDrive\NeverCreated.ini"
            Set-ADTIniSection -FilePath $newIniPath -Section 'NewSection' -Content @{ 'NewKey' = 'NewValue' } -Force -WhatIf -ErrorAction Stop
            $newIniPath | Should -Not -Exist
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
                Set-ADTIniSection -FilePath $name -Section 'Section' -Content @{ Key = 'new' } -Force -ErrorAction Stop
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
                ErrorId = 'ParameterArgumentValidationError,Set-ADTIniSection'
            }
            { Set-ADTIniSection -FilePath $null -Section 'Anything' -Content @{} -ErrorAction Stop } | Should @shouldParams
            { Set-ADTIniSection -FilePath '' -Section 'Anything' -Content @{} -ErrorAction Stop } | Should @shouldParams
            { Set-ADTIniSection -FilePath " `f`n`r`t`v" -Section 'Anything' -Content @{} -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that FilePath exists if Force is not specified' {
            { Set-ADTIniSection -FilePath "$TestDrive\DoesNotExist.ini" -Section 'Anything' -Content @{} -ErrorAction Stop } | Should -Throw -ExceptionType ([System.IO.FileNotFoundException]) -ErrorId 'LiteralPathNotFound,Set-ADTIniSection'
        }
        It 'Should verify that Section is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Set-ADTIniSection'
            }
            { Set-ADTIniSection -FilePath $IniPath -Section $null -Content @{} -ErrorAction Stop } | Should @shouldParams
            { Set-ADTIniSection -FilePath $IniPath -Section '' -Content @{} -ErrorAction Stop } | Should @shouldParams
            { Set-ADTIniSection -FilePath $IniPath -Section " `f`n`r`t`v" -Content @{} -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should accept hashtable input' {
            $IniSection = @{
                'MyKey' = 'MyValue'
            }
            { Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content $IniSection -ErrorAction Stop } | Should -Not -Throw
        }
        It 'Should accept ordered dictionary input' {
            $IniSection = [ordered]@{
                'MyKey' = 'MyValue'
            }
            { Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content $IniSection -ErrorAction Stop } | Should -Not -Throw
        }
        It 'Should accept typed Dictionary input' {
            $IniSection = New-Object 'System.Collections.Generic.Dictionary[string,string]'
            $IniSection.Add('MyKey', 'MyValue')
            { Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content $IniSection -ErrorAction Stop } | Should -Not -Throw
        }
        It 'Should accept empty hashtable as Content' {
            { Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content @{} -ErrorAction Stop } | Should -Not -Throw
        }
        It 'Should throw if Content is not IDictionary' {
            { Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content @('Dude', "Where's", 'My', 'Dictionary') -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentTransformationError,Set-ADTIniSection'
        }
        It 'Should accept null Content' {
            { Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content $null -ErrorAction Stop } | Should -Not -Throw
        }
        It 'Should throw with unexpected dictionary value type System.Array' {
            $IniContent = @{
                'ArrayKey' = @(1..10)
            }
            { Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content $IniContent -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.MethodInvocationException]) -ErrorId 'ArgumentException,Set-ADTIniSection'
        }
        It 'Refuses <Case> holding a line break, writing nothing' -ForEach @(
            @{ Case = 'a value'; Content = @{ 'BrokenKey' = "one`ntwo" } }
            @{ Case = 'a key'; Content = @{ "Broken`nKey" = 'value' } }
        ) {
            { Set-ADTIniSection -FilePath $IniPath -Section 'MySection' -Content $Content -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.MethodInvocationException]) -ErrorId 'ArgumentException,Set-ADTIniSection'
            $IniPath | Should -Not -FileContentMatch 'Broken'
        }
    }
}
