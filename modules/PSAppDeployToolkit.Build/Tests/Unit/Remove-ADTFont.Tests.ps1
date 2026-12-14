BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # A runtime skip rather than #Requires -RunAsAdministrator, which fails the whole container and so
    # fails the build on any session that is not elevated.
    $script:IsElevated = Test-ADTCallerElevated

    # The test drive lives under the temporary folder.
    $script:TempOnFontsDrive = [System.IO.Path]::GetPathRoot([System.IO.Path]::GetTempPath()) -eq [System.IO.Path]::GetPathRoot("$env:SystemRoot\Fonts")
}
BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Set-ADTPreferenceVariables due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Set-ADTPreferenceVariables { }

    # System paths
    $script:FontsDir = "$env:SystemRoot\Fonts"
    $script:FontRegKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts'

    # Helper function to create and install a test font
    function Install-TestFont
    {
        param(
            [Parameter(Mandatory)]
            [string]$Extension,

            [Parameter(Mandatory = $false)]
            [int]$Skip = 0
        )

        $uniqueName = "PesterRemoveTest_$([guid]::NewGuid().ToString('N').Substring(0, 8))$Extension"

        # One of the tests' own fonts, under a name no installed font has.
        # Skip picks the second TrueType font, named differently.
        $sourceFont = switch ($Extension)
        {
            '.ttf'
            {
                @("$PSScriptRoot\..\Assets\PSADT Test Font One.ttf", "$PSScriptRoot\..\Assets\PSADT Test Font Two.ttf")[$Skip]
            }
            '.ttc'
            {
                "$PSScriptRoot\..\Assets\PSADT Test Font Collection.ttc"
            }
            '.otf'
            {
                "$PSScriptRoot\..\Assets\PSADT Test Font OpenType.otf"
            }
        }

        if (-not $sourceFont)
        {
            throw "Could not find a test font with extension $Extension"
        }

        # Copy to TestDrive first
        $testDrivePath = Join-Path $TestDrive $uniqueName
        Copy-Item -Path $sourceFont -Destination $testDrivePath -Force

        # Install using Add-ADTFont
        Add-ADTFont -Path $testDrivePath -ErrorAction Stop

        # Get the registry name that was created
        $regKey = Get-Item -LiteralPath $script:FontRegKey
        $registryName = $regKey.Property | Where-Object {
            $regKey.GetValue($_) -eq $uniqueName
        } | Select-Object -First 1

        return @{
            FileName     = $uniqueName
            RegistryName = $registryName
            FilePath     = Join-Path $script:FontsDir $uniqueName
            SourcePath   = $sourceFont
        }
    }

    # Helper function to verify font is completely removed
    function Test-FontRemoved
    {
        param(
            [Parameter(Mandatory)]
            [string]$FileName,
            [string]$RegistryName
        )

        $result = @{
            FileRemoved     = -not (Test-Path -LiteralPath (Join-Path $script:FontsDir $FileName))
            RegistryRemoved = $true
        }

        if ($RegistryName)
        {
            try
            {
                Get-ItemProperty -Path $script:FontRegKey -Name $RegistryName -ErrorAction Stop | Out-Null
                $result.RegistryRemoved = $false
            }
            catch
            {
                $result.RegistryRemoved = $true
            }
        }

        return $result
    }

    # Cleanup helper for fonts that may have been partially installed
    function Remove-TestFontForce
    {
        param(
            [Parameter(Mandatory)]
            [string]$FileName
        )

        # Try to remove using Remove-ADTFont first
        try
        {
            Remove-ADTFont -Name $FileName -ErrorAction SilentlyContinue
        }
        catch
        {
            Write-Warning "Error removing font via Remove-ADTFont: $_"
        }

        # Unload every load the font still has. A font without its file stays loaded.
        $fontPath = Join-Path $script:FontsDir $FileName
        $loaded = $true
        while ($loaded)
        {
            try
            {
                [PSADT.Utilities.FontUtilities]::RemoveFont($fontPath)
            }
            catch [System.ComponentModel.Win32Exception]
            {
                $loaded = $false
            }
        }

        # Fallback: If file still exists, force remove it. Reported rather than swallowed, because a
        # silent failure here is what left orphaned fonts behind across earlier runs.
        if (Test-Path -LiteralPath $fontPath)
        {
            try
            {
                Remove-Item -LiteralPath $fontPath -Force -ErrorAction Stop
            }
            catch
            {
                Write-Warning "Could not remove test font [$fontPath]: $($_.Exception.Message)"
            }
        }

        # Fallback: If registry entry still exists, remove it
        try
        {
            $regKey = Get-Item -LiteralPath $script:FontRegKey -ErrorAction SilentlyContinue
            if ($regKey)
            {
                $regKey.Property | ForEach-Object {
                    if ($regKey.GetValue($_) -eq $FileName)
                    {
                        Remove-ItemProperty -Path $script:FontRegKey -Name $_ -Force -ErrorAction SilentlyContinue
                    }
                }
            }
        }
        catch
        {
            Write-Warning "Error removing registry entry: $_"
        }
    }

    # Clears what earlier runs left, touching only the tests' own fonts.
    function Remove-OrphanedTestFont
    {
        foreach ($value in @((Get-Item -LiteralPath $script:FontRegKey -ErrorAction SilentlyContinue).Property))
        {
            if (($value -like 'PSADT Test Font*') -or ((Get-ItemPropertyValue -LiteralPath $script:FontRegKey -Name $value) -match '^PesterRemoveTest_'))
            {
                Write-Warning "Removing orphaned registry entry [$value] left behind by an earlier run."
                Remove-ItemProperty -LiteralPath $script:FontRegKey -Name $value -Force
            }
        }
        foreach ($orphan in @(Get-ChildItem -LiteralPath $script:FontsDir -Filter 'PesterRemoveTest_*' -ErrorAction SilentlyContinue))
        {
            Write-Warning "Removing orphaned test font [$($orphan.Name)] left behind by an earlier run."
            Remove-TestFontForce -FileName $orphan.Name
        }
    }
}

Describe 'Remove-ADTFont' -Skip:(!$script:IsElevated) {
    # Swept before as well as after: a run that fails part way would otherwise leave its fonts installed
    # for good, which is how orphans accumulated in the Fonts directory over earlier sessions.
    BeforeAll {
        # Runs at once take turns over fonts registered under shared names.
        $script:FontLock = $null
        $script:FontLock = Enter-ADTTestLock -Name 'Global\PSADT.Tests.Fonts'
        Remove-OrphanedTestFont
    }

    AfterAll {
        # A run that never got the lock leaves the fonts to the run that has it.
        if ($script:FontLock)
        {
            try
            {
                Remove-OrphanedTestFont
            }
            finally
            {
                Exit-ADTTestLock -Lock $script:FontLock
            }
        }
    }

    Context 'Removal by Filename' {
        BeforeEach {
            $script:TestFont = Install-TestFont -Extension '.ttf'
        }

        AfterEach {
            # Force cleanup in case test failed
            if ($script:TestFont)
            {
                Remove-TestFontForce -FileName $script:TestFont.FileName
                $script:TestFont = $null
            }
        }

        It 'Should remove font by filename' {
            # Verify font is installed before removal
            $script:TestFont.FilePath | Should -Exist

            Remove-ADTFont -Name $script:TestFont.FileName -ErrorAction Stop

            # Verify font is completely removed
            $result = Test-FontRemoved -FileName $script:TestFont.FileName -RegistryName $script:TestFont.RegistryName
            $result.FileRemoved | Should -BeTrue
            $result.RegistryRemoved | Should -BeTrue
        }

        It 'Unloads the font before deleting its file' {
            # A stand-in for the deletion fails while the font is still loaded.
            Mock -ModuleName PSAppDeployToolkit Remove-Item {
                # Unloading succeeds only if the font is still loaded.
                try
                {
                    [PSADT.Utilities.FontUtilities]::RemoveFont($PesterBoundParameters['LiteralPath'])
                }
                catch [System.ComponentModel.Win32Exception]
                {
                    [System.IO.File]::Delete($PesterBoundParameters['LiteralPath'])
                    return
                }
                throw 'The font was still loaded when its file was deleted.'
            }
            $script:TestFont.FilePath | Should -Exist

            Remove-ADTFont -Name $script:TestFont.FileName -ErrorAction Stop

            Should -Invoke -ModuleName PSAppDeployToolkit Remove-Item -Times 1 -Exactly
            $script:TestFont.FilePath | Should -Not -Exist
        }

        It 'Should find registry entry by searching value data' {
            # Verify registry entry exists with filename as value
            $regKey = Get-Item -LiteralPath $script:FontRegKey
            $matchingEntry = $regKey.Property | Where-Object {
                $regKey.GetValue($_) -eq $script:TestFont.FileName
            }
            $matchingEntry | Should -Not -BeNullOrEmpty

            Remove-ADTFont -Name $script:TestFont.FileName -ErrorAction Stop

            # Registry entry should be removed
            $regKey = Get-Item -LiteralPath $script:FontRegKey
            $matchingEntry = $regKey.Property | Where-Object {
                $regKey.GetValue($_) -eq $script:TestFont.FileName
            }
            $matchingEntry | Should -BeNullOrEmpty
        }
    }

    Context 'Removal by Registry Name' {
        BeforeEach {
            $script:TestFont = Install-TestFont -Extension '.ttf'
        }

        AfterEach {
            if ($script:TestFont)
            {
                Remove-TestFontForce -FileName $script:TestFont.FileName
                $script:TestFont = $null
            }
        }

        It 'Should remove font by registry name (e.g., "Font Name (TrueType)")' {
            # The tests' own fonts always register under a name.
            $script:TestFont.RegistryName | Should -Not -BeNullOrEmpty
            $script:TestFont.FilePath | Should -Exist

            Remove-ADTFont -Name $script:TestFont.RegistryName -ErrorAction Stop

            # Verify font is completely removed
            $result = Test-FontRemoved -FileName $script:TestFont.FileName -RegistryName $script:TestFont.RegistryName
            $result.FileRemoved | Should -BeTrue
            $result.RegistryRemoved | Should -BeTrue
        }

        It 'Should resolve filename from registry value data' {
            $script:TestFont.RegistryName | Should -Not -BeNullOrEmpty

            # Verify we can look up the filename from registry name
            $fileName = Get-ItemProperty -Path $script:FontRegKey -Name $script:TestFont.RegistryName |
                Select-Object -ExpandProperty $script:TestFont.RegistryName

            $fileName | Should -Be $script:TestFont.FileName

            Remove-ADTFont -Name $script:TestFont.RegistryName -ErrorAction Stop

            $script:TestFont.FilePath | Should -Not -Exist
        }
    }

    Context 'Font Not Found Scenarios' {
        It 'Should handle non-existent font gracefully' {
            $nonExistentFont = "NonExistent_$([guid]::NewGuid().ToString('N')).ttf"

            # Should not throw, just log warning
            { Remove-ADTFont -Name $nonExistentFont -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Should handle non-existent registry name gracefully' {
            $nonExistentRegName = "NonExistent Font $([guid]::NewGuid().ToString('N')) (TrueType)"

            # Should not throw, just log warning
            { Remove-ADTFont -Name $nonExistentRegName -ErrorAction Stop } | Should -Not -Throw
        }
    }

    Context 'Multiple Fonts' {
        BeforeEach {
            $script:TestFonts = @()
            $script:TestFonts += Install-TestFont -Extension '.ttf'
            $script:TestFonts += Install-TestFont -Extension '.ttf'
        }

        AfterEach {
            foreach ($font in $script:TestFonts)
            {
                Remove-TestFontForce -FileName $font.FileName
            }
            $script:TestFonts = @()
        }

        It 'Should remove multiple fonts via array input' {
            # Verify fonts are installed
            $script:TestFonts[0].FilePath | Should -Exist
            $script:TestFonts[1].FilePath | Should -Exist

            Remove-ADTFont -Name @($script:TestFonts[0].FileName, $script:TestFonts[1].FileName) -ErrorAction Stop

            # Both should be removed
            $script:TestFonts[0].FilePath | Should -Not -Exist
            $script:TestFonts[1].FilePath | Should -Not -Exist
        }

        It 'Should remove multiple fonts via pipeline' {
            # Verify fonts are installed
            $script:TestFonts[0].FilePath | Should -Exist
            $script:TestFonts[1].FilePath | Should -Exist

            @($script:TestFonts[0].FileName, $script:TestFonts[1].FileName) | Remove-ADTFont -ErrorAction Stop

            # Both should be removed
            $script:TestFonts[0].FilePath | Should -Not -Exist
            $script:TestFonts[1].FilePath | Should -Not -Exist
        }
    }

    Context 'Error Handling' {
        BeforeEach {
            $script:TestFont = Install-TestFont -Extension '.ttf'
        }

        AfterEach {
            if ($script:TestFont)
            {
                Remove-TestFontForce -FileName $script:TestFont.FileName
                $script:TestFont = $null
            }
        }

        It 'Removes the fonts named alongside one that is not installed' {
            $script:TestFonts = @()
            $script:TestFonts += $script:TestFont
            # Use Skip 1 to get a different source font with different internal title
            $script:TestFonts += Install-TestFont -Extension '.ttf' -Skip 1

            $nonExistentFont = "NonExistent_$([guid]::NewGuid().ToString('N')).ttf"

            # A name that is not installed is passed over without an error.
            { Remove-ADTFont -Name @($script:TestFonts[0].FileName, $nonExistentFont, $script:TestFonts[1].FileName) -ErrorAction Stop } | Should -Not -Throw

            # Valid fonts should be removed
            $script:TestFonts[0].FilePath | Should -Not -Exist
            $script:TestFonts[1].FilePath | Should -Not -Exist

            # Cleanup
            Remove-TestFontForce -FileName $script:TestFonts[1].FileName
        }
    }

    Context 'A registration naming a file outside the Fonts folder' {
        It 'Leaves the file where it is' -Skip:(!$script:TempOnFontsDrive) {
            # A relative name that climbs out of the Fonts folder.
            $outside = New-Item -Path "$TestDrive\Outside.ttf" -ItemType File -Force
            $root = [System.IO.Path]::GetPathRoot($script:FontsDir)
            $climb = '..\' * $script:FontsDir.Substring($root.Length).Split('\').Count
            $registryName = "PSADT Test Font Outside $([System.Guid]::NewGuid().ToString('N'))"
            $null = New-ItemProperty -LiteralPath $script:FontRegKey -Name $registryName -Value ($climb + $outside.FullName.Substring($root.Length)) -PropertyType String -Force
            try
            {
                Remove-ADTFont -Name $registryName -ErrorAction Stop
                $outside.FullName | Should -Exist
            }
            finally
            {
                Remove-ItemProperty -LiteralPath $script:FontRegKey -Name $registryName -ErrorAction SilentlyContinue
            }
        }
    }

    Context 'Font Unregistration' {
        BeforeEach {
            $script:TestFont = Install-TestFont -Extension '.ttf'
        }

        AfterEach {
            if ($script:TestFont)
            {
                Remove-TestFontForce -FileName $script:TestFont.FileName
                $script:TestFont = $null
            }
        }

        It 'Should unregister font from system successfully' {
            $script:TestFont.FilePath | Should -Exist

            Remove-ADTFont -Name $script:TestFont.FileName -ErrorAction Stop

            # Font should be completely removed
            $script:TestFont.FilePath | Should -Not -Exist
        }

        It 'Should handle missing file gracefully' {
            # The file goes while its font is still loaded.
            $script:TestFont.RegistryName | Should -Not -BeNullOrEmpty
            Remove-Item -LiteralPath $script:TestFont.FilePath -Force -ErrorAction Stop
            $script:TestFont.FilePath | Should -Not -Exist
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
            try
            {
                # This should not throw even if the file is already gone
                { Remove-ADTFont -Name $script:TestFont.FileName -ErrorAction Stop } | Should -Not -Throw
                (Test-FontRemoved -FileName $script:TestFont.FileName -RegistryName $script:TestFont.RegistryName).RegistryRemoved | Should -BeTrue
            }
            finally
            {
                # Windows can't unload a font without its file.
                Copy-Item -LiteralPath $script:TestFont.SourcePath -Destination $script:TestFont.FilePath
            }
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Warning') -and ($Message -like '*already gone*') } -Times 1 -Exactly

            # The load outlived its file and can go now.
            { [PSADT.Utilities.FontUtilities]::RemoveFont($script:TestFont.FilePath) } | Should -Not -Throw
        }

        It 'Unregisters a font whose file is gone, given its registration' {
            [System.IO.File]::Delete($script:TestFont.FilePath)
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
            try
            {
                Remove-ADTFont -Name $script:TestFont.RegistryName -ErrorAction Stop
                (Test-FontRemoved -FileName $script:TestFont.FileName -RegistryName $script:TestFont.RegistryName).RegistryRemoved | Should -BeTrue
            }
            finally
            {
                # Windows can't unload a font without its file.
                Copy-Item -LiteralPath $script:TestFont.SourcePath -Destination $script:TestFont.FilePath
            }
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Warning') -and ($Message -like '*already gone*') } -Times 1 -Exactly

            # The load outlived its file and can go now.
            { [PSADT.Utilities.FontUtilities]::RemoveFont($script:TestFont.FilePath) } | Should -Not -Throw
        }

        It 'Logs success with no warning for a font whose file is there' {
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
            Remove-ADTFont -Name $script:TestFont.FileName -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like 'Successfully uninstalled font*' } -Times 1 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Warning' } -Times 0 -Exactly
        }

        It 'Unloads every load of a font loaded twice' {
            # A load of its own on top of the one Add-ADTFont made.
            $null = [PSADT.Utilities.FontUtilities]::AddFont($script:TestFont.FilePath)
            Remove-ADTFont -Name $script:TestFont.FileName -ErrorAction Stop
            $script:TestFont.FilePath | Should -Not -Exist

            # Without its file any removal fails, loaded or not.
            Copy-Item -LiteralPath $script:TestFont.SourcePath -Destination $script:TestFont.FilePath

            # Nothing is left loaded for a further removal to take.
            $failure = $null
            try
            {
                [PSADT.Utilities.FontUtilities]::RemoveFont($script:TestFont.FilePath)
            }
            catch [System.ComponentModel.Win32Exception]
            {
                $failure = $_
            }
            $failure | Should -Not -BeNullOrEmpty -Because 'every load of the font should have been removed'
        }

        It 'Removes a font file that was never loaded or registered' {
            # As Add-ADTFont leaves a copy when the font won't load.
            $fileName = "PesterRemoveTest_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            $filePath = Join-Path $script:FontsDir $fileName
            Copy-Item -LiteralPath "$PSScriptRoot\..\Assets\PSADT Test Font One.ttf" -Destination $filePath -ErrorAction Stop
            try
            {
                { Remove-ADTFont -Name $fileName -ErrorAction Stop } | Should -Not -Throw
                $filePath | Should -Not -Exist
            }
            finally
            {
                if (Test-Path -LiteralPath $filePath)
                {
                    Remove-Item -LiteralPath $filePath -Force
                }
            }
        }

        It 'Removes a registration whose file was never there' {
            # Never loaded either, leaving no resource to remove.
            $fileName = "PesterRemoveTest_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            $registryName = 'PSADT Test Font Missing (TrueType)'
            $null = New-ItemProperty -LiteralPath $script:FontRegKey -Name $registryName -Value $fileName -PropertyType String -Force
            { Remove-ADTFont -Name $fileName -ErrorAction Stop } | Should -Not -Throw
            (Get-Item -LiteralPath $script:FontRegKey).GetValue($registryName) | Should -BeNullOrEmpty
        }

        It 'Takes a font registered by its full path elsewhere from that path, leaving its file' {
            # Its registration used to be joined onto the Fonts folder.
            # The font isn't loaded, keeping other processes' use of fonts out of this.
            Mock -ModuleName PSAppDeployToolkit Join-Path { Microsoft.PowerShell.Management\Join-Path @PesterBoundParameters }
            Mock -ModuleName PSAppDeployToolkit Join-Path { } -ParameterFilter { [PSADT.FileSystem.FileSystemUtilities]::IsPathFullyQualified($ChildPath) }
            $filePath = Join-Path $TestDrive "PesterRemoveTest_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            Copy-Item -LiteralPath "$PSScriptRoot\..\Assets\PSADT Test Font One.ttf" -Destination $filePath -ErrorAction Stop
            $registryName = 'PSADT Test Font Elsewhere (TrueType)'
            $null = New-ItemProperty -LiteralPath $script:FontRegKey -Name $registryName -Value $filePath -PropertyType String -Force
            try
            {
                Remove-ADTFont -Name $registryName -ErrorAction Stop
                Should -Invoke -ModuleName PSAppDeployToolkit Join-Path -Times 0 -Exactly -ParameterFilter { [PSADT.FileSystem.FileSystemUtilities]::IsPathFullyQualified($ChildPath) }
                (Get-Item -LiteralPath $script:FontRegKey).GetValue($registryName) | Should -BeNullOrEmpty
                $filePath | Should -Exist
            }
            finally
            {
                # Whatever the outcome, nothing of the test's is left registered.
                Remove-ItemProperty -LiteralPath $script:FontRegKey -Name $registryName -Force -ErrorAction SilentlyContinue
            }
        }
    }

    Context 'Sequence Verification' {
        BeforeEach {
            $script:TestFont = Install-TestFont -Extension '.ttf'
        }

        AfterEach {
            if ($script:TestFont)
            {
                Remove-TestFontForce -FileName $script:TestFont.FileName
                $script:TestFont = $null
            }
        }

        It 'Unloads, deletes and unregisters the font' {
            # Verifies the font was unloaded, its file deleted and its registration removed.

            $script:TestFont.FilePath | Should -Exist
            $script:TestFont.RegistryName | Should -Not -BeNullOrEmpty

            Remove-ADTFont -Name $script:TestFont.FileName -ErrorAction Stop

            # All three should be cleaned up
            $script:TestFont.FilePath | Should -Not -Exist

            # Registry entry should be gone
            $regKey = Get-Item -LiteralPath $script:FontRegKey
            $matchingEntry = $regKey.Property | Where-Object {
                $regKey.GetValue($_) -eq $script:TestFont.FileName
            }
            $matchingEntry | Should -BeNullOrEmpty

            # Nothing is left loaded for a further removal to take.
            $thrown = { [PSADT.Utilities.FontUtilities]::RemoveFont($script:TestFont.FilePath) } | Should -Throw -PassThru
            $thrown.Exception.InnerException | Should -BeOfType ([System.ComponentModel.Win32Exception])
        }

        It 'Unregisters the font before unloading it' {
            # Nothing can then reload it from its registration.
            Mock -ModuleName PSAppDeployToolkit Remove-ADTRegistryKey {
                # Unloading succeeds only if the font is still loaded.
                try
                {
                    [PSADT.Utilities.FontUtilities]::RemoveFont($script:TestFont.FilePath)
                }
                catch [System.ComponentModel.Win32Exception]
                {
                    throw 'The font was unloaded before its registration was removed.'
                }
                Remove-ItemProperty -LiteralPath $script:FontRegKey -Name $Name -Force
            }

            Remove-ADTFont -Name $script:TestFont.FileName -ErrorAction Stop

            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ADTRegistryKey -Times 1 -Exactly
            (Get-Item -LiteralPath $script:FontRegKey).GetValue($script:TestFont.RegistryName) | Should -BeNullOrEmpty
            $script:TestFont.FilePath | Should -Not -Exist
        }
    }
}
