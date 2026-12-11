BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Set-ADTShortcut' {
    BeforeAll {
        $hotkeyString = 'CTRL+SHIFT+F'
        [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'shellLinkProperties', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
        $shellLinkProperties = @{
            LiteralPath = "$TestDrive\Shortcut.lnk"
            Arguments = 'Arguments'
            Description = 'Description'
            Hotkey = [PSADT.ShortcutManagement.ShortcutHotkey]::Parse($hotkeyString)
            IconIndex = 5
            IconLocation = (Join-Path -Path $PSHOME -ChildPath (('powershell.exe', 'pwsh.exe')[$PSVersionTable.PSEdition.Equals('Core')]))
            TargetPath = "$TestDrive\TargetPath"
            WindowStyle = [PSADT.ShortcutManagement.ShortcutWindowStyle]::MinimizedNoActivate
            WorkingDirectory = 'WorkingDirectory'
        }

        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }

    Context 'Functionality' {
        It 'Should create a .lnk shortcut' {
            Set-ADTShortcut @shellLinkProperties -Force -ErrorAction Stop

            $shell = New-Object -ComObject WScript.Shell
            try
            {
                $shortcut = $shell.CreateShortcut($shellLinkProperties.LiteralPath)
                try
                {
                    $shortcut.Arguments | Should -Be $shellLinkProperties.Arguments
                    $shortcut.Description | Should -Be $shellLinkProperties.Description
                    $shortcut.Hotkey | Should -Be $shellLinkProperties.Hotkey.ToString()
                    $shortcut.IconLocation | Should -Be "$($shellLinkProperties.IconLocation),$($shellLinkProperties.IconIndex)"
                    $shortcut.TargetPath | Should -Be $shellLinkProperties.TargetPath
                    $shortcut.WindowStyle | Should -Be $shellLinkProperties.WindowStyle.value__
                    $shortcut.WorkingDirectory | Should -Be $shellLinkProperties.WorkingDirectory
                }
                finally
                {
                    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($shortcut)
                }
            }
            finally
            {
                [System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
            }
        }
        It 'Asks once to create a <Extension> shortcut that is not there' -ForEach @(
            @{ Extension = '.lnk'; TargetPath = "$env:SystemRoot\System32\cmd.exe" }
            @{ Extension = '.url'; TargetPath = 'https://github.com/PSAppDeployToolkit' }
        ) {
            $records = Set-ADTShortcut -LiteralPath "$TestDrive\AskOnce$Extension" -TargetPath $TargetPath -Force -Verbose -ErrorAction Stop 4>&1
            $asked = @($records | Where-Object { ($_ -is [System.Management.Automation.VerboseRecord]) -and ($_.Message -match '^Performing the operation "(Modify shortcut|Create shortcut file)"') })
            $asked.Count | Should -Be 1
            $asked[0].Message | Should -BeLike 'Performing the operation "Create shortcut file"*'
        }

        It 'Should return a ShellLinkInfo when -PassThru is provided' {
            @(Set-ADTShortcut @shellLinkProperties -Force -ErrorAction Stop).Count | Should -Be 0

            $output = @(Set-ADTShortcut @shellLinkProperties -PassThru -ErrorAction Stop)
            $output.Count | Should -Be 1
            $output[0] | Should -BeOfType ([PSADT.ShortcutManagement.ShellLinkInfo])
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Set-ADTShortcut @shellLinkProperties -Force -PassThru -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Set-ADTShortcut') } -Times 0 -Exactly
        }
    }

    Context 'Relative paths' {
        It 'Makes a relative path where PowerShell is, not changing a shortcut of that name on PATH' {
            # A shortcut of the same name in a PATH folder used to be changed instead.
            $name = "PesterShortcut_$([System.Guid]::NewGuid().ToString('N')).url"
            $onPath = (New-Item -Path "$TestDrive\OnPath" -ItemType Directory -Force).FullName
            $here = (New-Item -Path "$TestDrive\Here" -ItemType Directory -Force).FullName
            [System.IO.File]::WriteAllLines("$onPath\$name", [System.String[]]@('[InternetShortcut]', 'URL=https://psappdeploytoolkit.com/'))
            $savedPath = $env:PATH
            Push-Location -LiteralPath $here
            try
            {
                $env:PATH = "$onPath;$savedPath"
                Set-ADTShortcut -LiteralPath $name -TargetPath 'https://github.com/PSAppDeployToolkit' -Force -ErrorAction Stop
            }
            finally
            {
                $env:PATH = $savedPath
                Pop-Location
            }
            (Get-ADTShortcut -LiteralPath "$onPath\$name" -ErrorAction Stop).Url | Should -BeExactly 'https://psappdeploytoolkit.com/'
            (Get-ADTShortcut -LiteralPath "$here\$name" -ErrorAction Stop).Url | Should -BeExactly 'https://github.com/PSAppDeployToolkit'
        }
    }

    Context 'Internet shortcuts' {
        BeforeEach {
            $script:UrlPath = "$TestDrive\Set$([System.Guid]::NewGuid().ToString('N')).url"
            [System.IO.File]::WriteAllLines($script:UrlPath, [System.String[]]@(
                    '[InternetShortcut]'
                    'URL=https://psappdeploytoolkit.com/'
                ))
        }

        It 'Should change the address it points at' {
            Set-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://github.com/PSAppDeployToolkit' -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop).Url | Should -BeExactly 'https://github.com/PSAppDeployToolkit'
        }

        It 'Should change the icon' {
            Set-ADTShortcut -LiteralPath $script:UrlPath -IconLocation "$([System.Environment]::SystemDirectory)\shell32.dll" -IconIndex 7 -ErrorAction Stop
            $shortcut = Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop
            $shortcut.IconFile | Should -BeExactly "$([System.Environment]::SystemDirectory)\shell32.dll"
            $shortcut.IconIndex | Should -Be 7
        }

        It 'Should change the description' {
            Set-ADTShortcut -LiteralPath $script:UrlPath -Description 'The toolkit' -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop).Description | Should -BeExactly 'The toolkit'
        }

        It 'Should leave the address alone when changing something else' {
            # Each setting is written back into the same file, so one of them must not lose the others.
            Set-ADTShortcut -LiteralPath $script:UrlPath -Description 'The toolkit' -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop).Url | Should -BeExactly 'https://psappdeploytoolkit.com/'
        }

        It 'Should ignore a property a .url has no place for' {
            # Arguments belong to a .lnk. Accepting and dropping them keeps a caller from having to know
            # which extension they are working with, so what matters is that nothing else is disturbed.
            Set-ADTShortcut -LiteralPath $script:UrlPath -Arguments 'these go nowhere' -ErrorAction Stop
            [System.IO.File]::ReadAllText($script:UrlPath) | Should -Not -BeLike '*these go nowhere*'
            (Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop).Url | Should -BeExactly 'https://psappdeploytoolkit.com/'
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # A .url is handed back from a branch of its own. It is tried apart from the .lnk.
            $failure = { Set-ADTShortcut -LiteralPath $script:UrlPath -Description 'The toolkit' -PassThru -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Set-ADTShortcut') } -Times 0 -Exactly
        }
    }

    Context 'Clearing a property of a .lnk' {
        BeforeEach {
            # Built with every property set, so that clearing one of them is visible and the others can be
            # checked to have survived.
            $script:LinkPath = "$TestDrive\Clear$([System.Guid]::NewGuid().ToString('N')).lnk"
            New-ADTShortcut -LiteralPath $script:LinkPath -TargetPath "$([System.Environment]::SystemDirectory)\cmd.exe" -Arguments '/c echo hello' -Description 'A description' -WorkingDirectory ([System.Environment]::SystemDirectory) -IconLocation "$([System.Environment]::SystemDirectory)\shell32.dll" -IconIndex 3 -WindowStyle Maximized -RunAsAdmin -Hotkey 'CTRL+SHIFT+F' -Force -ErrorAction Stop
        }

        It 'Empties -<Property>' -ForEach @(
            @{ Property = 'Arguments' }
            @{ Property = 'Description' }
            @{ Property = 'WorkingDirectory' }
            @{ Property = 'Hotkey' }
        ) {
            (Get-ADTShortcut -LiteralPath $script:LinkPath -ErrorAction Stop).$Property | Should -Not -BeNullOrEmpty
            Set-ADTShortcut -LiteralPath $script:LinkPath -Clear $Property -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:LinkPath -ErrorAction Stop).$Property | Should -BeNullOrEmpty
        }

        It 'Returns -WindowStyle to normal' {
            # There is no absent window style, so clearing it means the default a shortcut is created with.
            Set-ADTShortcut -LiteralPath $script:LinkPath -Clear WindowStyle -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:LinkPath -ErrorAction Stop).WindowStyle | Should -Be ([PSADT.ShortcutManagement.ShortcutWindowStyle]::Normal)
        }

        It 'Stops it running as administrator' {
            Set-ADTShortcut -LiteralPath $script:LinkPath -Clear RunAsAdmin -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:LinkPath -ErrorAction Stop).RunAsAdmin | Should -BeFalse
        }

        It 'Sets it to run as administrator' {
            Set-ADTShortcut -LiteralPath $script:LinkPath -RunAsAdmin:$false -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:LinkPath -ErrorAction Stop).RunAsAdmin | Should -BeFalse
            Set-ADTShortcut -LiteralPath $script:LinkPath -RunAsAdmin -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:LinkPath -ErrorAction Stop).RunAsAdmin | Should -BeTrue
        }

        It 'Returns -IconIndex to the first icon' {
            Set-ADTShortcut -LiteralPath $script:LinkPath -Clear IconIndex -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:LinkPath -ErrorAction Stop).IconIndex | Should -Be 0
        }

        It 'Leaves the properties it was not asked about alone' {
            Set-ADTShortcut -LiteralPath $script:LinkPath -Clear Description -ErrorAction Stop
            $shortcut = Get-ADTShortcut -LiteralPath $script:LinkPath -ErrorAction Stop
            $shortcut.Arguments | Should -BeExactly '/c echo hello'
            # Compared without regard to case, since the shell normalises the casing of what it stores.
            $shortcut.TargetPath | Should -Be "$([System.Environment]::SystemDirectory)\cmd.exe"
        }

        It 'Empties -IconLocation' {
            Set-ADTShortcut -LiteralPath $script:LinkPath -Clear IconLocation -ErrorAction Stop
            $shortcut = Get-ADTShortcut -LiteralPath $script:LinkPath -ErrorAction Stop
            $shortcut.HasIconLocation | Should -BeFalse
            $shortcut.IconLocation | Should -BeNullOrEmpty
            $shortcut.IconIndex | Should -BeNullOrEmpty
        }
    }

    Context 'Clearing a property of a .url' {
        BeforeEach {
            $script:UrlPath = "$TestDrive\Clear$([System.Guid]::NewGuid().ToString('N')).url"
            [System.IO.File]::WriteAllLines($script:UrlPath, [System.String[]]@(
                    '[InternetShortcut]'
                    'URL=https://psappdeploytoolkit.com/'
                ))
            Set-ADTShortcut -LiteralPath $script:UrlPath -Description 'A description' -IconLocation "$([System.Environment]::SystemDirectory)\shell32.dll" -IconIndex 3 -Hotkey 'CTRL+SHIFT+G' -ErrorAction Stop
        }

        It 'Empties -<Property>' -ForEach @(
            @{ Property = 'Description'; Reported = 'Description' }
            @{ Property = 'IconLocation'; Reported = 'IconFile' }
            @{ Property = 'Hotkey'; Reported = 'Hotkey' }
        ) {
            (Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop).$Reported | Should -Not -BeNullOrEmpty
            Set-ADTShortcut -LiteralPath $script:UrlPath -Clear $Property -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop).$Reported | Should -BeNullOrEmpty
        }

        It 'Leaves the address alone when clearing something else' {
            Set-ADTShortcut -LiteralPath $script:UrlPath -Clear Description -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop).Url | Should -BeExactly 'https://psappdeploytoolkit.com/'
        }

        It 'Empties -IconIndex without disturbing the icon' {
            # An internet shortcut holds no index until one is asked for, so clearing it reads as it did
            # then rather than as the first icon. The icon file it indexes into is left where it is.
            Set-ADTShortcut -LiteralPath $script:UrlPath -Clear IconIndex -ErrorAction Stop
            $shortcut = Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop
            $shortcut.IconIndex | Should -BeNullOrEmpty
            $shortcut.IconFile | Should -BeExactly "$([System.Environment]::SystemDirectory)\shell32.dll"
        }

        It 'Writes no <Key> for a property it has nowhere to put' -ForEach @(
            @{ Splat = @{ WorkingDirectory = 'C:\Windows\System32' }; Key = 'WorkingDirectory' }
            @{ Splat = @{ WindowStyle = 'Maximized' }; Key = 'ShowCommand' }
        ) {
            # Nothing launches from a directory and the browser opens through the URL handler, so neither
            # means anything here. Accepted and dropped, rather than written to a key the shell refuses.
            $splat = $Splat
            Set-ADTShortcut -LiteralPath $script:UrlPath @splat -ErrorAction Stop
            [System.IO.File]::ReadAllLines($script:UrlPath) | Should -Not -Contain "$Key="
            [System.IO.File]::ReadAllText($script:UrlPath) | Should -Not -BeLike "*$Key=*"
            (Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop).Url | Should -BeExactly 'https://psappdeploytoolkit.com/'
        }
    }

    Context 'Changing a shortcut it was handed' {
        BeforeEach {
            $script:PipedPath = "$TestDrive\Piped$([System.Guid]::NewGuid().ToString('N')).lnk"
            New-ADTShortcut -LiteralPath $script:PipedPath -TargetPath "$([System.Environment]::SystemDirectory)\cmd.exe" -Description 'Before' -Force -ErrorAction Stop
        }

        It 'Takes a shortcut off the pipeline' {
            # Reading a shortcut, deciding from what it says, and writing it back is the ordinary way round,
            # and it saves the caller having to carry the path alongside.
            Get-ADTShortcut -LiteralPath $script:PipedPath -ErrorAction Stop | Set-ADTShortcut -Description 'After' -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:PipedPath -ErrorAction Stop).Description | Should -BeExactly 'After'
        }

        It 'Resolves a path taken off the pipeline by property name' {
            # A path bound from the pipeline arrives with its item, after the begin block.
            Push-Location -LiteralPath (Split-Path -Path $script:PipedPath -Parent)
            try
            {
                [pscustomobject]@{ LiteralPath = Split-Path -Path $script:PipedPath -Leaf } | Set-ADTShortcut -Description 'After' -ErrorAction Stop
            }
            finally
            {
                Pop-Location
            }
            (Get-ADTShortcut -LiteralPath $script:PipedPath -ErrorAction Stop).Description | Should -BeExactly 'After'
        }

        It 'Takes one as -InputObject' {
            Set-ADTShortcut -InputObject (Get-ADTShortcut -LiteralPath $script:PipedPath -ErrorAction Stop) -Description 'After' -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:PipedPath -ErrorAction Stop).Description | Should -BeExactly 'After'
        }

        # Handing the shortcut over only names it, changing nothing.
        It 'Should validate that at least one property is modified for one given as -InputObject' {
            $info = Get-ADTShortcut -LiteralPath $script:PipedPath -ErrorAction Stop
            { Set-ADTShortcut -InputObject $info -ErrorAction Stop } | Should -Throw -ExceptionType ([System.InvalidOperationException]) -ErrorId 'FunctionCalledWithInsufficientParameters,Set-ADTShortcut'
        }

        It 'Should validate that at least one property is modified for one taken off the pipeline' {
            { Get-ADTShortcut -LiteralPath $script:PipedPath -ErrorAction Stop | Set-ADTShortcut -ErrorAction Stop } | Should -Throw -ExceptionType ([System.InvalidOperationException]) -ErrorId 'FunctionCalledWithInsufficientParameters,Set-ADTShortcut'
        }
    }
    Context 'Input Validation' {
        It 'Should throw when the path provided to -LiteralPath does not exists and -Force is not specified' {
            { Set-ADTShortcut -LiteralPath "$TestDrive\DoesNotExist.lnk" -TargetPath 'test' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.IO.FileNotFoundException]) -ErrorId 'LiteralPathNotFound,Set-ADTShortcut'
        }
        It 'Should validate that -TargetPath is specified when creating a new shortcut' {
            { Set-ADTShortcut -LiteralPath "$TestDrive\DoesNotExist.lnk" -Description 'test' -Force -ErrorAction Stop } | Should -Throw -ExceptionType ([System.InvalidOperationException]) -ErrorId 'NoTargetPathForNonPreExistingShortcut,Set-ADTShortcut'
        }
        It 'Should not throw when the path provided to -LiteralPath does not exist and -Force is specified' {
            { Set-ADTShortcut -LiteralPath "$TestDrive\DoesNotExist.lnk" -TargetPath 'test' -Force -ErrorAction Stop } | Should -Not -Throw
        }
        It 'Should validate that the path provided to -LiteralPath has a valid shortcut extension' {
            { Set-ADTShortcut -LiteralPath "$TestDrive\WrongExtension.txt" -Force -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,Set-ADTShortcut'
        }
        It 'Should validate that at least one property is modified' {
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -ErrorAction Stop } | Should -Throw -ExceptionType ([System.InvalidOperationException]) -ErrorId 'FunctionCalledWithInsufficientParameters,Set-ADTShortcut'
        }
        It 'Should not count -<Parameter> as a change' -ForEach @(
            @{ Parameter = 'Verbose' }
            @{ Parameter = 'WhatIf' }
            @{ Parameter = 'Force' }
            @{ Parameter = 'PassThru' }
        ) {
            $splat = @{ $Parameter = $true }
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath @splat -ErrorAction Stop } | Should -Throw -ExceptionType ([System.InvalidOperationException]) -ErrorId 'FunctionCalledWithInsufficientParameters,Set-ADTShortcut'
        }
        It 'Should validate that -Hotkey is a valid hotkey' {
            Set-ADTShortcut @shellLinkProperties -Force -ErrorAction Stop
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Hotkey 'NotARealHotkey' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.SetValueInvocationException]) -ErrorId 'ExceptionWhenSetting,Set-ADTShortcut'
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Hotkey 'Ctrl+Shift+0' -ErrorAction Stop } | Should -Not -Throw
        }
        It 'Should validate that -LiteralPath is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Set-ADTShortcut'
            }
            { Set-ADTShortcut -LiteralPath $null -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath '' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -Arguments is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Set-ADTShortcut'
            }
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Arguments $null -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Arguments '' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Arguments " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -Description is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Set-ADTShortcut'
            }
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Description $null -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Description '' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Description " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -Hotkey is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Set-ADTShortcut'
            }
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Hotkey $null -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Hotkey '' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Hotkey " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -IconIndex is not null' {
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -IconIndex $null -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,Set-ADTShortcut'
        }
        It 'Should validate that -IconLocation is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Set-ADTShortcut'
            }
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -IconLocation $null -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -IconLocation '' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -IconLocation " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -TargetPath is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Set-ADTShortcut'
            }
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $null -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath '' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -WorkingDirectory is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Set-ADTShortcut'
            }
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -WorkingDirectory $null -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -WorkingDirectory '' -ErrorAction Stop } | Should @shouldParams
            { Set-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -WorkingDirectory " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
    }
}
