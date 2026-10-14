BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Get-ADTShortcut' {
    BeforeAll {
        $hotkeyString = 'CTRL+SHIFT+F'
        $shellLinkProperties = @{
            FilePath = "$TestDrive\Shortcut.lnk"
            Arguments = 'Arguments'
            Description = 'Description'
            Hotkey = [PSADT.ShortcutManagement.ShortcutHotkey]::Parse($hotkeyString)
            IconIndex = 5
            IconLocation = (Join-Path -Path $PSHOME -ChildPath (('powershell.exe', 'pwsh.exe')[$PSVersionTable.PSEdition.Equals('Core')]))
            TargetPath = "$TestDrive\TargetPath"
            WindowStyle = [PSADT.ShortcutManagement.ShortcutWindowStyle]::MinimizedNoActivate
            WorkingDirectory = 'WorkingDirectory'
        }

        $shell = New-Object -ComObject WScript.Shell
        try
        {
            # Create a .lnk "ShellLink" shortcut file to test against
            $shortcut = $shell.CreateShortcut($shellLinkProperties.FilePath)
            try
            {
                $shortcut.Arguments = $shellLinkProperties.Arguments
                $shortcut.Description = $shellLinkProperties.Description
                $shortcut.Hotkey = $shellLinkProperties.Hotkey.ToString()
                $shortcut.IconLocation = "$($shellLinkProperties.IconLocation),$($shellLinkProperties.IconIndex)"
                $shortcut.TargetPath = $shellLinkProperties.TargetPath
                $shortcut.WindowStyle = $shellLinkProperties.WindowStyle.value__
                $shortcut.WorkingDirectory = $shellLinkProperties.WorkingDirectory
                $shortcut.Save()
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

        Copy-Item -LiteralPath $shellLinkProperties.FilePath -Destination "$TestDrive\WrongExtension.txt"

        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }

    Context 'Functionality' {
        It 'Should return a ShellLinkInfo' {
            $returnedShortcut = Get-ADTShortcut -LiteralPath $shellLinkProperties.FilePath -ErrorAction Stop
            $returnedShortcut | Should -BeOfType ([PSADT.ShortcutManagement.ShellLinkInfo])
            $returnedShortcut.FilePath | Should -Be $shellLinkProperties.FilePath
            $returnedShortcut.Arguments | Should -Be $shellLinkProperties.Arguments
            $returnedShortcut.Description | Should -Be $shellLinkProperties.Description
            # Validate that the Parse() and ToString() methods of the ShortcutHotkey class don't alter the provided hotkey string
            $shellLinkProperties.Hotkey.ToString() | Should -Be $hotkeyString
            $returnedShortcut.Hotkey | Should -Be $shellLinkProperties.Hotkey
            $returnedShortcut.IconLocation | Should -Be $shellLinkProperties.IconLocation
            $returnedShortcut.IconIndex | Should -Be $shellLinkProperties.IconIndex
            $returnedShortcut.WindowStyle | Should -Be $shellLinkProperties.WindowStyle
            $returnedShortcut.WorkingDirectory | Should -Be $shellLinkProperties.WorkingDirectory
        }

        It 'Should fail with the reason the shortcut could not be read, and log which shortcut it was' {
            # Zeros where a shell link's header should be. The log message used to read a variable that is never set,
            # which under the module's strict mode threw in place of this failure.
            $path = "$TestDrive\Corrupt.lnk"
            [System.IO.File]::WriteAllBytes($path, [System.Byte[]]::new(64))
            { Get-ADTShortcut -LiteralPath $path -ErrorAction Stop } | Should -Throw -ErrorId 'COMException,Get-ADTShortcut'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Message -join "`n").StartsWith("Failed to read the shortcut [$path].") } -Times 1 -Exactly
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Get-ADTShortcut -LiteralPath $shellLinkProperties.FilePath -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTShortcut') } -Times 0 -Exactly
        }
    }

    Context 'Internet shortcuts' {
        BeforeAll {
            # Written out by hand rather than with New-ADTShortcut, so that what is read back is compared
            # against something this module had no part in producing. A .url is an ini file, not the COM
            # ShellLink a .lnk is, and comes back as a different type entirely.
            $script:UrlPath = "$TestDrive\Internet.url"
            [System.IO.File]::WriteAllLines($script:UrlPath, [System.String[]]@(
                    '[InternetShortcut]'
                    'URL=https://psappdeploytoolkit.com/'
                    "IconFile=$([System.Environment]::SystemDirectory)\shell32.dll"
                    'IconIndex=7'
                    'Desc=The toolkit'
                ))
        }

        It 'Should return an InternetShortcutInfo' {
            Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop | Should -BeOfType ([PSADT.ShortcutManagement.InternetShortcutInfo])
        }

        It 'Should report the address it points at' {
            (Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop).Url | Should -BeExactly 'https://psappdeploytoolkit.com/'
        }

        It 'Should report the icon' {
            $shortcut = Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop
            $shortcut.IconFile | Should -BeExactly "$([System.Environment]::SystemDirectory)\shell32.dll"
            $shortcut.IconIndex | Should -Be 7
        }

        It 'Should report the description' {
            # Held as Desc in the file rather than as Description, so the mapping is worth pinning.
            (Get-ADTShortcut -LiteralPath $script:UrlPath -ErrorAction Stop).Description | Should -BeExactly 'The toolkit'
        }
    }

    Context 'Input Validation' {
        It 'Should validate that the path provided to -LiteralPath exists' {
            { Get-ADTShortcut -LiteralPath "$TestDrive\DoesNotExist.lnk" -ErrorAction Stop } | Should -Throw -ExceptionType ([System.IO.FileNotFoundException]) -ErrorId 'LiteralPathNotFound,Get-ADTShortcut'
        }
        It 'Should validate that the path provided to -LiteralPath has a valid shortcut extension' {
            { Get-ADTShortcut -LiteralPath "$TestDrive\WrongExtension.txt" -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,Get-ADTShortcut'
        }
        It 'Should validate that -LiteralPath is not null, empty, or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Get-ADTShortcut'
            }
            { Get-ADTShortcut -LiteralPath $null -ErrorAction Stop } | Should @shouldParams
            { Get-ADTShortcut -LiteralPath '' -ErrorAction Stop } | Should @shouldParams
            { Get-ADTShortcut -LiteralPath " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
    }
}
