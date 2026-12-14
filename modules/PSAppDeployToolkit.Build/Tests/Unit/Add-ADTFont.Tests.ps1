BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # A runtime skip rather than #Requires -RunAsAdministrator, which fails the whole container and so
    # fails the build on any session that is not elevated.
    $script:IsElevated = Test-ADTCallerElevated
}
BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Set-ADTPreferenceVariables due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Set-ADTPreferenceVariables { }

    # System paths
    $script:FontsDir = "$env:SystemRoot\Fonts"
    $script:FontRegKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts'

    # The tests' own fonts, under names no installed font has.
    # make_fonts.py beside them builds them, the .otf with CFF outlines.
    $script:TestFontSources = @{
        '.ttf' = "$PSScriptRoot\..\Assets\PSADT Test Font One.ttf"
        '.ttc' = "$PSScriptRoot\..\Assets\PSADT Test Font Collection.ttc"
        '.otf' = "$PSScriptRoot\..\Assets\PSADT Test Font OpenType.otf"
    }

    # Every name a test here gives a font file it installs starts with one of these.
    $script:TestFontFilePattern = '^(PesterTest|DirTest1|DirTest2|MixedTest|NoRecurseRoot|NoRecurseSub|RecurseRoot|RecurseSub|WildcardA|WildcardB|BracketTest)_'

    # Helper function to create a test font file by copying one of the tests' own fonts
    function New-TestFontFile
    {
        param(
            [Parameter(Mandatory)]
            [string]$Extension,
            [string]$SourceFont
        )

        $uniqueName = "PesterTest_$([guid]::NewGuid().ToString('N').Substring(0, 8))$Extension"
        $destPath = Join-Path $TestDrive $uniqueName

        # Find a source font if not specified
        if (-not $SourceFont)
        {
            $SourceFont = $script:TestFontSources[$Extension]
        }

        if (-not $SourceFont -or -not (Test-Path $SourceFont))
        {
            throw "Could not find a test font with extension $Extension"
        }

        Copy-Item -Path $SourceFont -Destination $destPath -Force
        return $destPath
    }

    # Helper function to clean up an installed test font using Remove-ADTFont
    function Remove-TestFont
    {
        param(
            [Parameter(Mandatory)]
            [string]$FontFileName
        )

        # Use Remove-ADTFont to properly clean up the font
        try
        {
            Remove-ADTFont -Name $FontFileName -ErrorAction SilentlyContinue
        }
        catch
        {
            Write-Warning "Error removing font via Remove-ADTFont: $_"
        }

        # Unload every load the font still has. A font without its file stays loaded.
        $fontPath = Join-Path $script:FontsDir $FontFileName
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
                    if ($regKey.GetValue($_) -eq $FontFileName)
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
            if (($value -like 'PSADT Test Font*') -or ((Get-ItemPropertyValue -LiteralPath $script:FontRegKey -Name $value) -match $script:TestFontFilePattern))
            {
                Write-Warning "Removing orphaned registry entry [$value] left behind by an earlier run."
                Remove-ItemProperty -LiteralPath $script:FontRegKey -Name $value -Force
            }
        }
        foreach ($orphan in @(Get-ChildItem -LiteralPath $script:FontsDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match $script:TestFontFilePattern }))
        {
            Write-Warning "Removing orphaned test font [$($orphan.Name)] left behind by an earlier run."
            Remove-TestFont -FontFileName $orphan.Name
        }
    }
}

Describe 'Add-ADTFont' -Skip:(!$script:IsElevated) {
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

    Context 'Single File Installation' {
        BeforeEach {
            # Cleared before every test, letting the clean-up below always read it.
            $script:InstalledFontFile = $null
        }

        AfterEach {
            # Clean up any installed test fonts
            if ($script:InstalledFontFile)
            {
                Remove-TestFont -FontFileName $script:InstalledFontFile
                $script:InstalledFontFile = $null
            }
        }

        It 'Should install a .ttf (TrueType) font file' {
            $testFont = New-TestFontFile -Extension '.ttf'
            $script:InstalledFontFile = Split-Path $testFont -Leaf

            Add-ADTFont -Path $testFont -ErrorAction Stop

            # Verify file was copied to Fonts directory
            Join-Path $script:FontsDir $script:InstalledFontFile | Should -Exist

            # Verify registry entry was created with (TrueType) suffix
            $regKey = Get-Item -LiteralPath $script:FontRegKey
            $regEntry = $regKey.Property | Where-Object {
                $regKey.GetValue($_) -eq $script:InstalledFontFile
            } | Select-Object -First 1

            $regEntry | Should -Not -BeNullOrEmpty
            $regEntry | Should -Match '\(TrueType\)$'
        }

        It 'Should install a .ttc (TrueType Collection) font file' {
            $testFont = New-TestFontFile -Extension '.ttc'
            $script:InstalledFontFile = Split-Path $testFont -Leaf

            Add-ADTFont -Path $testFont -ErrorAction Stop

            # Verify file was copied to Fonts directory
            Join-Path $script:FontsDir $script:InstalledFontFile | Should -Exist

            # Verify registry entry was created with (TrueType) suffix
            $regKey = Get-Item -LiteralPath $script:FontRegKey
            $regEntry = $regKey.Property | Where-Object {
                $regKey.GetValue($_) -eq $script:InstalledFontFile
            } | Select-Object -First 1

            $regEntry | Should -Not -BeNullOrEmpty
            $regEntry | Should -Match '\(TrueType\)$'
        }

        It 'Should install a .otf (OpenType) font file' {
            $testFont = New-TestFontFile -Extension '.otf'
            $script:InstalledFontFile = Split-Path $testFont -Leaf

            Add-ADTFont -Path $testFont -ErrorAction Stop

            # Verify file was copied to Fonts directory
            Join-Path $script:FontsDir $script:InstalledFontFile | Should -Exist

            # Verify registry entry was created with (OpenType) suffix
            $regKey = Get-Item -LiteralPath $script:FontRegKey
            $regEntry = $regKey.Property | Where-Object {
                $regKey.GetValue($_) -eq $script:InstalledFontFile
            } | Select-Object -First 1

            $regEntry | Should -Not -BeNullOrEmpty
            $regEntry | Should -Match '\(OpenType\)$'
        }

        It 'Should not copy file if it already exists in Fonts directory' {
            $testFont = New-TestFontFile -Extension '.ttf'
            $script:InstalledFontFile = Split-Path $testFont -Leaf
            $destPath = Join-Path $script:FontsDir $script:InstalledFontFile

            # Pre-copy the file to Fonts directory, with a date no copy could have
            Copy-Item -Path $testFont -Destination $destPath -Force
            $originalWriteTime = [System.DateTime]::new(2001, 1, 1, 0, 0, 0, [System.DateTimeKind]::Local)
            (Get-Item $destPath).LastWriteTime = $originalWriteTime

            Add-ADTFont -Path $testFont -ErrorAction Stop

            # Verify file was not overwritten (same timestamp)
            (Get-Item $destPath).LastWriteTime | Should -Be $originalWriteTime
        }

        It 'Replaces a different font of the same file name, unloading the old one first' {
            # The old file used to stay, registered under the new font's name.
            $testFont = New-TestFontFile -Extension '.ttf'
            $script:InstalledFontFile = Split-Path $testFont -Leaf
            Add-ADTFont -Path $testFont -ErrorAction Stop
            $regKey = Get-Item -LiteralPath $script:FontRegKey
            $oldName = $regKey.Property | Where-Object { $regKey.GetValue($_) -eq $script:InstalledFontFile } | Select-Object -First 1

            # A different font under the same file name.
            $newFont = Join-Path (New-Item -Path "$TestDrive\Second" -ItemType Directory -Force).FullName $script:InstalledFontFile
            Copy-Item -LiteralPath "$PSScriptRoot\..\Assets\PSADT Test Font Two.ttf" -Destination $newFont
            Add-ADTFont -Path $newFont -ErrorAction Stop

            # The new file is in place, under one registration that isn't the old one.
            (Get-FileHash -LiteralPath (Join-Path $script:FontsDir $script:InstalledFontFile)).Hash | Should -Be (Get-FileHash -LiteralPath $newFont).Hash
            $regKey = Get-Item -LiteralPath $script:FontRegKey
            $names = @($regKey.Property | Where-Object { $regKey.GetValue($_) -eq $script:InstalledFontFile })
            $names.Count | Should -Be 1
            $names[0] | Should -Not -Be $oldName

            # The old file went once the new one was in place.
            Get-ChildItem -LiteralPath $script:FontsDir -Filter "$($script:InstalledFontFile).*.old" | Should -BeNullOrEmpty

            # One removal takes the new font's load, and a second finds nothing.
            $destPath = Join-Path $script:FontsDir $script:InstalledFontFile
            [PSADT.Utilities.FontUtilities]::RemoveFont($destPath)
            $failure = $null
            try
            {
                [PSADT.Utilities.FontUtilities]::RemoveFont($destPath)
            }
            catch [System.ComponentModel.Win32Exception]
            {
                $failure = $_
            }
            $failure | Should -Not -BeNullOrEmpty -Because 'the old font should have been unloaded'
        }

        It 'Unregisters the old font before unloading it when replacing it' {
            # Nothing can then reload it from its registration.
            $testFont = New-TestFontFile -Extension '.ttf'
            $script:InstalledFontFile = Split-Path $testFont -Leaf
            Add-ADTFont -Path $testFont -ErrorAction Stop
            $script:ReplacedFontPath = Join-Path $script:FontsDir $script:InstalledFontFile
            $newFont = Join-Path (New-Item -Path "$TestDrive\Third" -ItemType Directory -Force).FullName $script:InstalledFontFile
            Copy-Item -LiteralPath "$PSScriptRoot\..\Assets\PSADT Test Font Two.ttf" -Destination $newFont
            $script:LoadedWhenUnregistered = $null
            Mock -ModuleName PSAppDeployToolkit Remove-ADTRegistryKey {
                # Unloading succeeds only if the old font is still loaded.
                try
                {
                    [PSADT.Utilities.FontUtilities]::RemoveFont($script:ReplacedFontPath)
                    $script:LoadedWhenUnregistered = $true
                }
                catch [System.ComponentModel.Win32Exception]
                {
                    $script:LoadedWhenUnregistered = $false
                }
                Remove-ItemProperty -LiteralPath $script:FontRegKey -Name $Name -Force
            }

            Add-ADTFont -Path $newFont -ErrorAction Stop

            # The stand-in records what it found for checking here.
            $script:LoadedWhenUnregistered | Should -BeTrue -Because 'the old font should still be loaded when its registration goes'
            Should -Invoke -ModuleName PSAppDeployToolkit Remove-ADTRegistryKey -Times 1 -Exactly
            $regKey = Get-Item -LiteralPath $script:FontRegKey
            @($regKey.Property | Where-Object { $regKey.GetValue($_) -eq $script:InstalledFontFile }).Count | Should -Be 1
        }

        It 'Puts the old font back when its replacement cannot be copied in' {
            $testFont = New-TestFontFile -Extension '.ttf'
            $script:InstalledFontFile = Split-Path $testFont -Leaf
            Add-ADTFont -Path $testFont -ErrorAction Stop
            $regKey = Get-Item -LiteralPath $script:FontRegKey
            $oldName = $regKey.Property | Where-Object { $regKey.GetValue($_) -eq $script:InstalledFontFile } | Select-Object -First 1
            $script:ReplacedFontPath = Join-Path $script:FontsDir $script:InstalledFontFile
            $oldHash = (Get-FileHash -LiteralPath $script:ReplacedFontPath).Hash
            $newFont = Join-Path (New-Item -Path "$TestDrive\Fourth" -ItemType Directory -Force).FullName $script:InstalledFontFile
            Copy-Item -LiteralPath "$PSScriptRoot\..\Assets\PSADT Test Font Two.ttf" -Destination $newFont

            # The swap fails once the old font is unloaded and moved aside.
            Mock -ModuleName PSAppDeployToolkit Copy-Item { throw 'The copy failed.' } -ParameterFilter { $Destination -eq $script:ReplacedFontPath }
            { Add-ADTFont -Path $newFont -ErrorAction Stop } | Should -Throw

            # The old file, its registration and its load are as they were.
            (Get-FileHash -LiteralPath $script:ReplacedFontPath).Hash | Should -Be $oldHash
            Get-ChildItem -LiteralPath $script:FontsDir -Filter "$($script:InstalledFontFile).*.old" | Should -BeNullOrEmpty
            (Get-Item -LiteralPath $script:FontRegKey).GetValue($oldName) | Should -Be $script:InstalledFontFile
            [PSADT.Utilities.FontUtilities]::RemoveFont($script:ReplacedFontPath)
        }

        It 'Should skip unsupported file types with exception' {
            # A name the sweep takes, in case a regression copies the file.
            $unsupportedName = "PesterTest_$([guid]::NewGuid().ToString('N').Substring(0, 8)).txt"
            $unsupportedFile = Join-Path $TestDrive $unsupportedName
            Set-Content -Path $unsupportedFile -Value 'not a font'

            # Should throw
            { Add-ADTFont -Path $unsupportedFile -ErrorAction Stop } | Should -Throw -ErrorId 'FontFileUnsupportedExtensionError,Add-ADTFont'

            # File should not be in Fonts directory
            Join-Path $script:FontsDir $unsupportedName | Should -Not -Exist
        }
    }

    Context 'Directory Processing' {
        BeforeEach {
            $script:TestFontDir = Join-Path $TestDrive 'FontDir'
            New-Item -Path $script:TestFontDir -ItemType Directory -Force | Out-Null
            $script:InstalledFontFiles = @()
        }

        AfterEach {
            # Clean up any installed test fonts
            foreach ($fontFile in $script:InstalledFontFiles)
            {
                Remove-TestFont -FontFileName $fontFile
            }
            $script:InstalledFontFiles = @()

            # Clean up test directory
            if (Test-Path $script:TestFontDir)
            {
                Remove-Item -Path $script:TestFontDir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }

        It 'Should install all font files from a directory' {
            # Create test fonts in directory
            $font1 = New-TestFontFile -Extension '.ttf'
            $font1Name = "DirTest1_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            Copy-Item $font1 (Join-Path $script:TestFontDir $font1Name)
            $script:InstalledFontFiles += $font1Name

            $font2 = New-TestFontFile -Extension '.ttf'
            $font2Name = "DirTest2_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            Copy-Item $font2 (Join-Path $script:TestFontDir $font2Name)
            $script:InstalledFontFiles += $font2Name

            Add-ADTFont -Path $script:TestFontDir -ErrorAction Stop

            # Verify both fonts were installed
            Join-Path $script:FontsDir $font1Name | Should -Exist
            Join-Path $script:FontsDir $font2Name | Should -Exist
        }

        It 'Should only process font files when directory contains mixed file types' {
            # Create a font file
            $font = New-TestFontFile -Extension '.ttf'
            $fontName = "MixedTest_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            Copy-Item $font (Join-Path $script:TestFontDir $fontName)
            $script:InstalledFontFiles += $fontName

            # Create non-font files, under names the sweep takes in case a regression copies them
            $readmeName = "MixedTest_$([guid]::NewGuid().ToString('N').Substring(0, 8)).txt"
            $configName = "MixedTest_$([guid]::NewGuid().ToString('N').Substring(0, 8)).xml"
            Set-Content -Path (Join-Path $script:TestFontDir $readmeName) -Value 'test'
            Set-Content -Path (Join-Path $script:TestFontDir $configName) -Value '<config/>'

            Add-ADTFont -Path $script:TestFontDir -ErrorAction Stop

            # Font should be installed
            Join-Path $script:FontsDir $fontName | Should -Exist

            # Non-fonts should not be installed
            Join-Path $script:FontsDir $readmeName | Should -Not -Exist
            Join-Path $script:FontsDir $configName | Should -Not -Exist
        }

        It 'Should handle empty directory without error' {
            $emptyDir = Join-Path $TestDrive 'EmptyFontDir'
            New-Item -Path $emptyDir -ItemType Directory -Force | Out-Null

            { Add-ADTFont -Path $emptyDir -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Installs a font from a folder whose names hold brackets' {
            # A variable font names its axes in brackets.
            $bracketDir = [System.IO.Directory]::CreateDirectory((Join-Path $script:TestFontDir 'Fonts [2024]')).FullName
            $fontName = "BracketTest_$([guid]::NewGuid().ToString('N').Substring(0, 8))[wdth,wght].ttf"
            [System.IO.File]::Copy((New-TestFontFile -Extension '.ttf'), (Join-Path $bracketDir $fontName))
            $script:InstalledFontFiles += $fontName

            Add-ADTFont -Path ([System.Management.Automation.WildcardPattern]::Escape($bracketDir)) -ErrorAction Stop

            Test-Path -LiteralPath (Join-Path $script:FontsDir $fontName) | Should -BeTrue
        }
    }

    Context 'Recursive Processing' {
        BeforeEach {
            $script:TestFontDir = Join-Path $TestDrive 'RecurseFontDir'
            $script:SubDir = Join-Path $script:TestFontDir 'SubFolder'
            New-Item -Path $script:SubDir -ItemType Directory -Force | Out-Null
            $script:InstalledFontFiles = @()
        }

        AfterEach {
            foreach ($fontFile in $script:InstalledFontFiles)
            {
                Remove-TestFont -FontFileName $fontFile
            }
            $script:InstalledFontFiles = @()

            if (Test-Path $script:TestFontDir)
            {
                Remove-Item -Path $script:TestFontDir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }

        It 'Should install fonts from subdirectories with -Recurse' {
            # Create font in root directory
            $font1 = New-TestFontFile -Extension '.ttf'
            $font1Name = "RecurseRoot_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            Copy-Item $font1 (Join-Path $script:TestFontDir $font1Name)
            $script:InstalledFontFiles += $font1Name

            # Create font in subdirectory
            $font2 = New-TestFontFile -Extension '.ttf'
            $font2Name = "RecurseSub_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            Copy-Item $font2 (Join-Path $script:SubDir $font2Name)
            $script:InstalledFontFiles += $font2Name

            Add-ADTFont -Path $script:TestFontDir -Recurse -ErrorAction Stop

            # Both fonts should be installed
            Join-Path $script:FontsDir $font1Name | Should -Exist
            Join-Path $script:FontsDir $font2Name | Should -Exist
        }

        It 'Should not process subdirectories without -Recurse' {
            # Create font in root directory
            $font1 = New-TestFontFile -Extension '.ttf'
            $font1Name = "NoRecurseRoot_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            Copy-Item $font1 (Join-Path $script:TestFontDir $font1Name)
            $script:InstalledFontFiles += $font1Name

            # Create font in subdirectory
            $font2 = New-TestFontFile -Extension '.ttf'
            $font2Name = "NoRecurseSub_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            Copy-Item $font2 (Join-Path $script:SubDir $font2Name)
            # Don't add to cleanup list since it shouldn't be installed

            Add-ADTFont -Path $script:TestFontDir -ErrorAction Stop

            # Root font should be installed
            Join-Path $script:FontsDir $font1Name | Should -Exist

            # Subdirectory font should NOT be installed
            Join-Path $script:FontsDir $font2Name | Should -Not -Exist
        }
    }

    Context 'Wildcard Support' {
        BeforeEach {
            $script:TestFontDir = Join-Path $TestDrive 'WildcardFontDir'
            New-Item -Path $script:TestFontDir -ItemType Directory -Force | Out-Null
            $script:InstalledFontFiles = @()
        }

        AfterEach {
            foreach ($fontFile in $script:InstalledFontFiles)
            {
                Remove-TestFont -FontFileName $fontFile
            }
            $script:InstalledFontFiles = @()

            if (Test-Path $script:TestFontDir)
            {
                Remove-Item -Path $script:TestFontDir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }

        It 'Should process wildcard paths (*.ttf)' {
            # Create .ttf files
            $font1 = New-TestFontFile -Extension '.ttf'
            $font1Name = "WildcardA_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            Copy-Item $font1 (Join-Path $script:TestFontDir $font1Name)
            $script:InstalledFontFiles += $font1Name

            $font2 = New-TestFontFile -Extension '.ttf'
            $font2Name = "WildcardB_$([guid]::NewGuid().ToString('N').Substring(0, 8)).ttf"
            Copy-Item $font2 (Join-Path $script:TestFontDir $font2Name)
            $script:InstalledFontFiles += $font2Name

            # Create a non-matching file
            Set-Content -Path (Join-Path $script:TestFontDir 'notafont.txt') -Value 'test'

            Add-ADTFont -Path (Join-Path $script:TestFontDir '*.ttf') -ErrorAction Stop

            # .ttf files should be installed
            Join-Path $script:FontsDir $font1Name | Should -Exist
            Join-Path $script:FontsDir $font2Name | Should -Exist
        }
    }

    Context 'Pipeline Input' {
        AfterEach {
            foreach ($fontFile in $script:InstalledFontFiles)
            {
                Remove-TestFont -FontFileName $fontFile
            }
            $script:InstalledFontFiles = @()
        }

        It 'Should accept multiple paths via pipeline' {
            $script:InstalledFontFiles = @()

            $font1 = New-TestFontFile -Extension '.ttf'
            $font1Name = Split-Path $font1 -Leaf
            $script:InstalledFontFiles += $font1Name

            $font2 = New-TestFontFile -Extension '.ttf'
            $font2Name = Split-Path $font2 -Leaf
            $script:InstalledFontFiles += $font2Name

            @($font1, $font2) | Add-ADTFont -ErrorAction Stop

            Join-Path $script:FontsDir $font1Name | Should -Exist
            Join-Path $script:FontsDir $font2Name | Should -Exist
        }

        It 'Should accept array of paths' {
            $script:InstalledFontFiles = @()

            $font1 = New-TestFontFile -Extension '.ttf'
            $font1Name = Split-Path $font1 -Leaf
            $script:InstalledFontFiles += $font1Name

            $font2 = New-TestFontFile -Extension '.ttf'
            $font2Name = Split-Path $font2 -Leaf
            $script:InstalledFontFiles += $font2Name

            Add-ADTFont -Path @($font1, $font2) -ErrorAction Stop

            Join-Path $script:FontsDir $font1Name | Should -Exist
            Join-Path $script:FontsDir $font2Name | Should -Exist
        }
    }

    Context 'Error Handling' {
        It 'Should throw error for non-existent path' {
            { Add-ADTFont -Path 'C:\NonExistent\Font.ttf' -ErrorAction Stop } | Should -Throw -ErrorId 'PathNotFound,Add-ADTFont'
        }

        It 'Should continue with -ErrorAction SilentlyContinue when a file fails' {
            $script:InstalledFontFiles = @()

            # Create a valid font
            $validFont = New-TestFontFile -Extension '.ttf'
            $validFontName = Split-Path $validFont -Leaf
            $script:InstalledFontFiles += $validFontName

            # This should not throw and should install the valid font
            { Add-ADTFont -Path @('C:\NonExistent\Font.ttf', $validFont) -ErrorAction SilentlyContinue } | Should -Not -Throw

            # Valid font should still be installed
            Join-Path $script:FontsDir $validFontName | Should -Exist

            # Cleanup
            Remove-TestFont -FontFileName $validFontName
        }
    }

    Context 'Font Registration' {
        BeforeEach {
            # Cleared before every test, letting the clean-up below always read it.
            $script:InstalledFontFile = $null
        }

        AfterEach {
            if ($script:InstalledFontFile)
            {
                Remove-TestFont -FontFileName $script:InstalledFontFile
                $script:InstalledFontFile = $null
            }
        }

        It 'Should register font with system and create registry entry' {
            $testFont = New-TestFontFile -Extension '.ttf'
            $script:InstalledFontFile = Split-Path $testFont -Leaf
            $destPath = Join-Path $script:FontsDir $script:InstalledFontFile

            Add-ADTFont -Path $testFont -ErrorAction Stop

            # Verify the font was registered with the system
            # We can verify this by checking the file exists and registry entry was created
            $destPath | Should -Exist

            $regKey = Get-Item -LiteralPath $script:FontRegKey
            $regEntry = $regKey.Property | Where-Object {
                $regKey.GetValue($_) -eq $script:InstalledFontFile
            }
            $regEntry | Should -Not -BeNullOrEmpty

            # A removal succeeding shows the font was loaded.
            { [PSADT.Utilities.FontUtilities]::RemoveFont($destPath) } | Should -Not -Throw
        }

        It 'Keeps the registration a font already has' {
            # Windows names a collection for all its faces, where the font's own title names one.
            $testFont = New-TestFontFile -Extension '.ttf'
            $script:InstalledFontFile = Split-Path $testFont -Leaf
            Add-ADTFont -Path $testFont -ErrorAction Stop
            $regKey = Get-Item -LiteralPath $script:FontRegKey
            foreach ($name in @($regKey.Property | Where-Object { $regKey.GetValue($_) -eq $script:InstalledFontFile }))
            {
                Remove-ItemProperty -LiteralPath $script:FontRegKey -Name $name
            }
            $windowsName = "PSADT Test Font One & PSADT Test Face $([System.Guid]::NewGuid().ToString('N')) (TrueType)"
            $null = New-ItemProperty -LiteralPath $script:FontRegKey -Name $windowsName -Value $script:InstalledFontFile -PropertyType String -Force

            Add-ADTFont -Path $testFont -ErrorAction Stop

            $regKey = Get-Item -LiteralPath $script:FontRegKey
            $names = @($regKey.Property | Where-Object { $regKey.GetValue($_) -eq $script:InstalledFontFile })
            $names.Count | Should -Be 1
            $names[0] | Should -BeExactly $windowsName
        }

        It 'Loads a registered font whose file had gone' {
            # The registration stays, though the file is unloaded and deleted.
            $testFont = New-TestFontFile -Extension '.ttf'
            $script:InstalledFontFile = Split-Path $testFont -Leaf
            $destPath = Join-Path $script:FontsDir $script:InstalledFontFile
            Add-ADTFont -Path $testFont -ErrorAction Stop
            $loaded = $true
            while ($loaded)
            {
                try
                {
                    [PSADT.Utilities.FontUtilities]::RemoveFont($destPath)
                }
                catch [System.ComponentModel.Win32Exception]
                {
                    $loaded = $false
                }
            }
            Remove-Item -LiteralPath $destPath -Force

            Add-ADTFont -Path $testFont -ErrorAction Stop

            # The font is loaded again.
            { [PSADT.Utilities.FontUtilities]::RemoveFont($destPath) } | Should -Not -Throw
        }

        It 'Loads a font once, however often it is added' {
            $testFont = New-TestFontFile -Extension '.ttf'
            $script:InstalledFontFile = Split-Path $testFont -Leaf
            $destPath = Join-Path $script:FontsDir $script:InstalledFontFile

            Add-ADTFont -Path $testFont -ErrorAction Stop
            Add-ADTFont -Path $testFont -ErrorAction Stop

            # One removal takes the only load, and a second finds nothing.
            [PSADT.Utilities.FontUtilities]::RemoveFont($destPath)
            $failure = $null
            try
            {
                [PSADT.Utilities.FontUtilities]::RemoveFont($destPath)
            }
            catch [System.ComponentModel.Win32Exception]
            {
                $failure = $_
            }
            $failure | Should -Not -BeNullOrEmpty -Because 'the font should have been loaded only once'
        }
    }
}
