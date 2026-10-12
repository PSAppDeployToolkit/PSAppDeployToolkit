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
            New-ADTShortcut @shellLinkProperties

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
            New-ADTShortcut @shellLinkProperties -Force | Should -BeNullOrEmpty

            $output = New-ADTShortcut @shellLinkProperties -Force -PassThru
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
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://psappdeploytoolkit.com/'
            [System.IO.File]::ReadAllLines($script:UrlPath) | Should -Contain '[InternetShortcut]'
            [System.IO.File]::ReadAllLines($script:UrlPath) | Should -Contain 'URL=https://psappdeploytoolkit.com/'
        }

        It 'Should return an InternetShortcutInfo when -PassThru is provided' {
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://psappdeploytoolkit.com/' -PassThru | Should -BeOfType ([PSADT.ShortcutManagement.InternetShortcutInfo])
        }

        It 'Should write the icon it was given' {
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://psappdeploytoolkit.com/' -IconLocation "$([System.Environment]::SystemDirectory)\shell32.dll" -IconIndex 7
            $shortcut = Get-ADTShortcut -LiteralPath $script:UrlPath
            $shortcut.IconFile | Should -BeExactly "$([System.Environment]::SystemDirectory)\shell32.dll"
            $shortcut.IconIndex | Should -Be 7
        }

        It 'Should throw when the path already exists and -Force is not specified' {
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://psappdeploytoolkit.com/'
            { New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://example.invalid/' } | Should -Throw -ErrorId 'ShortcutPathIsPreExisting,New-ADTShortcut'
        }

        It 'Should replace an existing shortcut when -Force is specified' {
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://psappdeploytoolkit.com/'
            New-ADTShortcut -LiteralPath $script:UrlPath -TargetPath 'https://example.invalid/' -Force
            (Get-ADTShortcut -LiteralPath $script:UrlPath).Url | Should -BeExactly 'https://example.invalid/'
        }
    }

    Context 'Where the shortcut is written' {
        It 'Refuses a path that is a directory' {
            # A caller who pointed at a folder rather than a file would otherwise have the folder replaced.
            $directory = "$TestDrive\LooksLikeAShortcut.lnk"
            $null = New-Item -Path $directory -ItemType Directory -Force
            { New-ADTShortcut -LiteralPath $directory -TargetPath 'C:\Windows' } | Should -Throw -ErrorId 'ShortcutPathInvalid,New-ADTShortcut'
        }

        It 'Refuses a folder that is not there' {
            # Creating it unasked would leave a folder behind if the shortcut then failed to write.
            { New-ADTShortcut -LiteralPath "$TestDrive\NotYetThere\Link.lnk" -TargetPath 'C:\Windows' } | Should -Throw -ErrorId 'ShortcutPathDirectoryDoesNotExist,New-ADTShortcut'
        }

        It 'Creates the folder when forced' {
            $target = "$TestDrive\MadeForMe$([System.Guid]::NewGuid().ToString('N'))\Link.lnk"
            New-ADTShortcut -LiteralPath $target -TargetPath 'C:\Windows' -Force
            Test-Path -LiteralPath $target -PathType Leaf | Should -BeTrue
        }
    }

    Context 'Running as administrator' {
        It 'Marks the shortcut to elevate' {
            # Set in the link's own flags rather than in the command line, so it survives the shortcut
            # being edited by hand afterwards.
            $target = "$TestDrive\Elevated$([System.Guid]::NewGuid().ToString('N')).lnk"
            New-ADTShortcut -LiteralPath $target -TargetPath "$([System.Environment]::SystemDirectory)\cmd.exe" -RunAsAdmin
            (Get-ADTShortcut -LiteralPath $target).RunAsAdmin | Should -BeTrue
        }

        It 'Leaves it alone when not asked' {
            $target = "$TestDrive\Plain$([System.Guid]::NewGuid().ToString('N')).lnk"
            New-ADTShortcut -LiteralPath $target -TargetPath "$([System.Environment]::SystemDirectory)\cmd.exe"
            (Get-ADTShortcut -LiteralPath $target).RunAsAdmin | Should -BeFalse
        }
    }

    Context 'Input Validation' {
        It 'Should throw when the path provided to -LiteralPath already exists and -Force is not specified' {
            New-ADTShortcut @shellLinkProperties
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath 'test' } | Should -Throw -ExceptionType ([System.IO.IOException]) -ErrorId 'ShortcutPathIsPreExisting,New-ADTShortcut'
        }
        It 'Should validate that the path provided to -LiteralPath has a valid shortcut extension' {
            { New-ADTShortcut -LiteralPath "$TestDrive\WrongExtension.txt" } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,New-ADTShortcut'
        }
        It 'Should validate that -Hotkey is a valid hotkey' {
            # Named out in full rather than splatted, because the splat already carries a Hotkey and this
            # test is about the one it is given here.
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Hotkey 'NotARealHotkey' -Force } | Should -Throw -ErrorId 'ExceptionWhenSetting,New-ADTShortcut'
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $shellLinkProperties.TargetPath -Hotkey 'Ctrl+Shift+0' -Force } | Should -Not -Throw
        }
        It 'Should validate that -LiteralPath is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $null } | Should @shouldParams
            { New-ADTShortcut -LiteralPath '' } | Should @shouldParams
            { New-ADTShortcut -LiteralPath " `f`n`r`t`v" } | Should @shouldParams
        }
        It 'Should validate that -Arguments is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Arguments $null } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Arguments '' } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Arguments " `f`n`r`t`v" } | Should @shouldParams
        }
        It 'Should validate that -Description is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Description $null } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Description '' } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Description " `f`n`r`t`v" } | Should @shouldParams
        }
        It 'Should validate that -Hotkey is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Hotkey $null } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Hotkey '' } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -Hotkey " `f`n`r`t`v" } | Should @shouldParams
        }
        It 'Should validate that -IconIndex is not null' {
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -IconIndex $null } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,New-ADTShortcut'
        }
        It 'Should validate that -IconLocation is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -IconLocation $null } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -IconLocation '' } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -IconLocation " `f`n`r`t`v" } | Should @shouldParams
        }
        It 'Should validate that -TargetPath is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath $null } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath '' } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -TargetPath " `f`n`r`t`v" } | Should @shouldParams
        }
        It 'Should validate that -WorkingDirectory is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,New-ADTShortcut'
            }
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -WorkingDirectory $null } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -WorkingDirectory '' } | Should @shouldParams
            { New-ADTShortcut -LiteralPath $shellLinkProperties.LiteralPath -WorkingDirectory " `f`n`r`t`v" } | Should @shouldParams
        }
    }
}
