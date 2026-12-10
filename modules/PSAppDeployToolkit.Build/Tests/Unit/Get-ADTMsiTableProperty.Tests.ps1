BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

Describe 'Get-ADTMsiTableProperty' {
    Context 'Functionality' {
        BeforeAll {
            # The package committed for these tests, rather than whichever one the Windows Installer cache
            # happens to hold. That one differs from machine to machine and needs elevation to read, so what
            # was actually under test varied by host and skipped silently where it could not be reached.
            $script:MsiPath = "$PSScriptRoot\..\Assets\PSAppDeployToolkit Test MSI.msi"
            $script:Properties = Get-ADTMsiTableProperty -LiteralPath $script:MsiPath -ErrorAction Stop
        }

        It 'Reads the Property table into a read-only dictionary' {
            # A dictionary rather than a PSCustomObject, so a caller can ask ContainsKey rather than having
            # to poke at PSObject.Properties.
            $script:Properties | Should -BeOfType ([System.Collections.Generic.IReadOnlyDictionary[System.String, System.Object]])
            $script:Properties.Count | Should -BeGreaterThan 0
            { $script:Properties.Add('Anything', 'value') } | Should -Throw -ErrorId 'MethodCountCouldNotFindBest'
        }

        It 'Carries the identifying properties every package has' {
            # ProductCode and ProductName are what the toolkit matches an installed application on, so an
            # MSI without them would be unusable to it.
            $script:Properties.ProductCode | Should -Not -BeNullOrEmpty
            $script:Properties.ProductName | Should -Not -BeNullOrEmpty
        }

        It 'Returns a product code shaped like a GUID' {
            { [System.Guid]::new($script:Properties.ProductCode) } | Should -Not -Throw
        }

        It 'Reads the summary information instead with -GetSummaryInformation' {
            # A different stream entirely, so the switch has to change what comes back rather than adding to
            # it: a table read hands over a dictionary, where this hands over the summary object itself.
            # Revision number is where the summary stream keeps the package code.
            $summary = Get-ADTMsiTableProperty -LiteralPath $script:MsiPath -GetSummaryInformation -ErrorAction Stop
            $summary | Should -BeOfType ([PSADT.WindowsInstaller.MsiSummaryInfo])
            $summary.RevisionNumber | Should -Not -BeNullOrEmpty
            ($summary | Get-Member -MemberType Property).Name | Should -Not -Contain 'ProductCode'
        }

        It 'Reads a named table' {
            (Get-ADTMsiTableProperty -LiteralPath $script:MsiPath -Table 'Property' -ErrorAction Stop).ProductCode | Should -BeExactly $script:Properties.ProductCode
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Get-ADTMsiTableProperty -LiteralPath $script:MsiPath -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTMsiTableProperty') } -Times 0 -Exactly
        }

        It 'Reads a package given relative to PowerShell''s location' {
            # The process's own directory used to be where the path was opened.
            $folder = New-Item -Path "$TestDrive\Relative" -ItemType Directory -Force
            Copy-Item -LiteralPath $script:MsiPath -Destination "$($folder.FullName)\Package.msi"
            $processDirectory = [System.Environment]::CurrentDirectory
            Push-Location -LiteralPath $folder.FullName
            try
            {
                [System.Environment]::CurrentDirectory = [System.IO.Path]::GetTempPath()
                (Get-ADTMsiTableProperty -LiteralPath '.\Package.msi' -ErrorAction Stop).ProductCode | Should -BeExactly $script:Properties.ProductCode
            }
            finally
            {
                [System.Environment]::CurrentDirectory = $processDirectory
                Pop-Location
            }
        }

        It 'Rejects a file that is not an MSI' {
            $plain = "$TestDrive\notanmsi.msi"
            Set-Content -LiteralPath $plain -Value 'not a windows installer database'
            { Get-ADTMsiTableProperty -LiteralPath $plain -ErrorAction Stop } | Should -Throw -ErrorId 'FileLoadException,Get-ADTMsiTableProperty'
        }

        It 'Rejects a file that does not exist' {
            { Get-ADTMsiTableProperty -LiteralPath "$TestDrive\missing.msi" -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidPathParameterValue,Get-ADTMsiTableProperty'
        }

        It 'Rejects -Table alongside -GetSummaryInformation' {
            { Get-ADTMsiTableProperty -LiteralPath $script:MsiPath -Table 'Property' -GetSummaryInformation -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }

    Context 'Packages whose property names repeat' {
        BeforeAll {
            # A copy of the committed package carrying one extra row whose name differs from an existing one
            # only by a trailing space. The installer keeps the two apart, property names being whatever the
            # database says they are, but they are read with that whitespace removed and so arrive as one.
            $script:DuplicateMsiPath = "$TestDrive\duplicate.msi"
            Copy-Item -LiteralPath $script:MsiPath -Destination $script:DuplicateMsiPath
            Set-ItemProperty -LiteralPath $script:DuplicateMsiPath -Name IsReadOnly -Value $false

            $installer = New-Object -ComObject WindowsInstaller.Installer
            try
            {
                # msiOpenDatabaseModeTransact, so the change is written back to the copy on commit.
                $database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($script:DuplicateMsiPath, 1))
                $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @('INSERT INTO `Property` (`Property`, `Value`) VALUES (''ProductName '', ''A repeated name'')'))
                $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
                $null = $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
                $null = $database.GetType().InvokeMember('Commit', 'InvokeMethod', $null, $database, $null)
            }
            finally
            {
                foreach ($comObject in $view, $database, $installer)
                {
                    if ($comObject)
                    {
                        $null = [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($comObject)
                    }
                }
            }
        }

        It 'Reads the package anyway, keeping the last row read' {
            # The repeat used to take the whole table with it, so nothing at all could be read from a package
            # like this - not the name that repeated, and not any of the other properties either.
            $properties = Get-ADTMsiTableProperty -LiteralPath $script:DuplicateMsiPath -ErrorAction Stop
            $properties.ProductName | Should -BeExactly 'A repeated name'
            $properties.ProductCode | Should -BeExactly $script:Properties.ProductCode
        }

        It 'Refuses the package with -NoClobber' {
            { Get-ADTMsiTableProperty -LiteralPath $script:DuplicateMsiPath -NoClobber -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidDataException,Get-ADTMsiTableProperty'
        }

        It 'Names what repeated when it refuses' {
            # A caller who asked to be told needs to know which property it was, the refusal otherwise being
            # no more use than the one it replaced.
            { Get-ADTMsiTableProperty -LiteralPath $script:DuplicateMsiPath -NoClobber -ErrorAction Stop } | Should -Throw -ExpectedMessage '*ProductName*'
        }

        It 'Reads a package whose names are unique with -NoClobber' {
            # The switch has to be free to leave on, or a caller wanting it has to know in advance which
            # packages can stand it.
            (Get-ADTMsiTableProperty -LiteralPath $script:MsiPath -NoClobber -ErrorAction Stop).ProductCode | Should -BeExactly $script:Properties.ProductCode
        }

        It 'Rejects -NoClobber alongside -GetSummaryInformation' {
            # Summary information is a different stream with no table to key on, so the two cannot go together.
            { Get-ADTMsiTableProperty -LiteralPath $script:MsiPath -GetSummaryInformation -NoClobber -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }

    Context 'Tables with no rows' {
        BeforeAll {
            # A copy of the committed package carrying a two-column table that holds nothing.
            $script:EmptyTableMsiPath = "$TestDrive\emptytable.msi"
            Copy-Item -LiteralPath "$PSScriptRoot\..\Assets\PSAppDeployToolkit Test MSI.msi" -Destination $script:EmptyTableMsiPath
            Set-ItemProperty -LiteralPath $script:EmptyTableMsiPath -Name IsReadOnly -Value $false

            $installer = New-Object -ComObject WindowsInstaller.Installer
            try
            {
                # msiOpenDatabaseModeTransact writes the change back to the copy on commit.
                $database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($script:EmptyTableMsiPath, 1))
                $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @('CREATE TABLE `Empty` (`Name` CHAR(72) NOT NULL, `Value` CHAR(0) PRIMARY KEY `Name`)'))
                $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
                $null = $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
                $null = $database.GetType().InvokeMember('Commit', 'InvokeMethod', $null, $database, $null)
            }
            finally
            {
                foreach ($comObject in $view, $database, $installer)
                {
                    if ($comObject)
                    {
                        $null = [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($comObject)
                    }
                }
            }
        }

        It 'Writes nothing for a table with no rows' {
            @(Get-ADTMsiTableProperty -LiteralPath $script:EmptyTableMsiPath -Table 'Empty' -ErrorAction Stop).Count | Should -Be 0
        }
    }
}
