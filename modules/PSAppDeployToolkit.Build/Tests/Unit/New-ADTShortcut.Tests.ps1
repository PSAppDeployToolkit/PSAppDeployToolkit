BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'New-ADTShortcut' {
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
            New-ADTShortcut @shellLinkProperties -ErrorAction Stop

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
        It 'Should return a ShellLinkInfo when -PassThru is provided' {
            New-ADTShortcut @shellLinkProperties -Force -ErrorAction Stop | Should -BeNullOrEmpty

            $output = New-ADTShortcut @shellLinkProperties -Force -PassThru -ErrorAction Stop
            $output | Should -BeOfType ([PSADT.ShortcutManagement.ShellLinkInfo])
        }
    }

    Context 'Internet shortcuts' {
        BeforeEach {
            $script:UrlPath = "$TestDrive\New$([System.Guid]::NewGuid().ToString('N')).url"
        }

        It 'Should create a .url shortcut' {
            # The other supported extension, and a different format: an ini file rather than the COM
            # ShellLink a .lnk is.
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://psappdeploytoolkit.com/' -ErrorAction Stop
            [System.IO.File]::ReadAllLines($script:UrlPath) | Should -Contain '[InternetShortcut]'
            [System.IO.File]::ReadAllLines($script:UrlPath) | Should -Contain 'URL=https://psappdeploytoolkit.com/'
        }

        It 'Should return an InternetShortcutInfo when -PassThru is provided' {
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://psappdeploytoolkit.com/' -PassThru -ErrorAction Stop | Should -BeOfType ([PSADT.ShortcutManagement.InternetShortcutInfo])
        }

        It 'Should write the icon it was given' {
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://psappdeploytoolkit.com/' -IconLocation "$([System.Environment]::SystemDirectory)\shell32.dll" -IconIndex 7 -ErrorAction Stop
            $shortcut = Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop
            $shortcut.IconFile | Should -BeExactly "$([System.Environment]::SystemDirectory)\shell32.dll"
            $shortcut.IconIndex | Should -Be 7
        }

        It 'Should throw when the path already exists and -Force is not specified' {
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://psappdeploytoolkit.com/' -ErrorAction Stop
            { New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://example.invalid/' -ErrorAction Stop } | Should -Throw -ErrorId 'ShortcutPathIsPreExisting,New-ADTShortcut'
        }

        It 'Should replace an existing shortcut when -Force is specified' {
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://psappdeploytoolkit.com/' -ErrorAction Stop
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://example.invalid/' -Force -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop).Url | Should -BeExactly 'https://example.invalid/'
        }
    }

    Context 'Where the shortcut is written' {
        It 'Replaces the shortcut a relative name found, not another the name finds once that is gone' {
            # The name is found in the current folder first and on the PATH after, and replacing deletes the first.
            $here = "$TestDrive\Here"
            $elsewhere = "$TestDrive\Elsewhere"
            $null = New-Item -Path $here, $elsewhere -ItemType Directory -Force
            New-ADTShortcut -LiteralPath "$here\Relative.url" -TargetPath 'https://here.invalid/' -ErrorAction Stop
            New-ADTShortcut -LiteralPath "$elsewhere\Relative.url" -TargetPath 'https://elsewhere.invalid/' -ErrorAction Stop
            $path = $env:PATH
            Push-Location -LiteralPath $here
            try
            {
                $env:PATH = "$path;$elsewhere"
                New-ADTShortcut -LiteralPath 'Relative.url' -TargetPath 'https://replaced.invalid/' -Force -ErrorAction Stop
            }
            finally
            {
                $env:PATH = $path
                Pop-Location
            }
            (Get-ADTShortcut -LiteralPath "$here\Relative.url" -ErrorAction Stop).Url | Should -BeExactly 'https://replaced.invalid/'
            (Get-ADTShortcut -LiteralPath "$elsewhere\Relative.url" -ErrorAction Stop).Url | Should -BeExactly 'https://elsewhere.invalid/'
        }

        It 'Refuses a path that is a directory' {
            # A caller who pointed at a folder rather than a file would otherwise have the folder replaced.
            $directory = "$TestDrive\LooksLikeAShortcut.lnk"
            $null = New-Item -Path $directory -ItemType Directory -Force
            { New-ADTShortcut -LiteralPath $directory -TargetPath 'C:\Windows' -ErrorAction Stop } | Should -Throw -ErrorId 'ShortcutPathInvalid,New-ADTShortcut'
        }

        It 'Refuses a folder that is not there' {
            # Creating it unasked would leave a folder behind if the shortcut then failed to write.
            { New-ADTShortcut -LiteralPath "$TestDrive\NotYetThere\Link.lnk" -TargetPath 'C:\Windows' -ErrorAction Stop } | Should -Throw -ErrorId 'ShortcutPathDirectoryDoesNotExist,New-ADTShortcut'
        }

        It 'Creates the folder when forced' {
            $target = "$TestDrive\MadeForMe$([System.Guid]::NewGuid().ToString('N'))\Link.lnk"
            New-ADTShortcut -LiteralPath $target -TargetPath 'C:\Windows' -Force -ErrorAction Stop
            Test-Path -LiteralPath $target -PathType Leaf | Should -BeTrue
        }

        It 'Lets the failure of a downstream command through as itself, keeping the folder it made, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is neither taken for its own nor met by removing the
            # folder made for the shortcut, which only a failure to write the shortcut should undo.
            $target = "$TestDrive\MadeForMe$([System.Guid]::NewGuid().ToString('N'))\Link.lnk"
            $failure = { New-ADTShortcut -LiteralPath $target -TargetPath 'C:\Windows' -Force -PassThru -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Test-Path -LiteralPath $target -PathType Leaf | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -in 'New-ADTShortcut', 'Set-ADTShortcut') } -Times 0 -Exactly
        }
    }

    Context 'Running as administrator' {
        It 'Marks the shortcut to elevate' {
            # Set in the link's own flags rather than in the command line, so it survives the shortcut
            # being edited by hand afterwards.
            $target = "$TestDrive\Elevated$([System.Guid]::NewGuid().ToString('N')).lnk"
            New-ADTShortcut -LiteralPath $target -TargetPath "$([System.Environment]::SystemDirectory)\cmd.exe" -RunAsAdmin -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $target -ErrorAction Stop).RunAsAdmin | Should -BeTrue
        }

        It 'Leaves it alone when not asked' {
            $target = "$TestDrive\Plain$([System.Guid]::NewGuid().ToString('N')).lnk"
            New-ADTShortcut -LiteralPath $target -TargetPath "$([System.Environment]::SystemDirectory)\cmd.exe" -ErrorAction Stop
            (Get-ADTShortcut -LiteralPath $target -ErrorAction Stop).RunAsAdmin | Should -BeFalse
        }
    }

    Context 'Input Validation' {
        It 'Should throw when the path provided to -LiteralPath already exists and -Force is not specified' {
            New-ADTShortcut @shellLinkProperties -ErrorAction Stop
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath 'test' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.IO.IOException]) -ErrorId 'ShortcutPathIsPreExisting,New-ADTShortcut'
        }
        It 'Should validate that the path provided to -LiteralPath has a valid shortcut extension' {
            { New-ADTShortcut -LiteralPath "$TestDrive\WrongExtension.txt" -TargetPath $shellLinkProperties.TargetPath -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,New-ADTShortcut'
        }
        It 'Should validate that -Hotkey is a valid hotkey' {
            # Named out in full rather than splatted, because the splat already carries a Hotkey and this
            # test is about the one it is given here.
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Hotkey 'NotARealHotkey' -Force -ErrorAction Stop } | Should -Throw -ErrorId 'ExceptionWhenSetting,New-ADTShortcut'
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Hotkey 'Ctrl+Shift+0' -Force -ErrorAction Stop } | Should -Not -Throw
        }
        It 'Should validate that -LiteralPath is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $null -TargetPath $shellLinkProperties.TargetPath -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath '' -TargetPath $shellLinkProperties.TargetPath -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath " `f`n`r`t`v" -TargetPath $shellLinkProperties.TargetPath -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -Arguments is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Arguments $null -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Arguments '' -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Arguments " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -Description is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Description $null -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Description '' -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Description " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -Hotkey is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Hotkey $null -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Hotkey '' -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Hotkey " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -IconIndex is not null' {
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -IconIndex $null -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,New-ADTShortcut'
        }
        It 'Should validate that -IconLocation is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -IconLocation $null -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -IconLocation '' -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -IconLocation " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -TargetPath is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $null -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath '' -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should validate that -WorkingDirectory is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -WorkingDirectory $null -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -WorkingDirectory '' -ErrorAction Stop } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -WorkingDirectory " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
    }
}
