BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Pester's test drive sits under the temporary folder.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'TempIsRedirected', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:TempIsRedirected = InModuleScope -ModuleName PSAppDeployToolkit { Test-ADTPathIsReparsePoint -LiteralPath ([System.IO.Path]::GetTempPath()) -ErrorAction Stop }
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Mount-ADTWimFile' {
    # Contract only. A mounted image is machine state that outlives the run, and mounting one needs an
    # image to mount, so only what is refused before anything is mounted is covered.
    Context 'Input Validation' {
        It 'Refuses an image that is not there' {
            { Mount-ADTWimFile -ImagePath "$TestDrive\NeverExisted.wim" -Path "$TestDrive\MountPoint" -Index 1 -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidImagePathParameterValue,Mount-ADTWimFile'
        }

        It 'Requires an image to mount' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Mount-ADTWimFile) -Parameter Path, Index | Should -BeFalse
        }

        It 'Requires somewhere to mount it' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Mount-ADTWimFile) -Parameter ImagePath, Index | Should -BeFalse
        }

        It 'Requires the image to be chosen by index or by name' {
            # A WIM holds several images, so which one is wanted has to be said one way or the other.
            Test-ADTParameterSetSatisfied -Command (Get-Command Mount-ADTWimFile) -Parameter ImagePath, Path | Should -BeFalse
        }
    }

    Context 'Mount paths that redirect' {
        BeforeAll {
            # A junction standing where the mount point is expected. Creating one needs no privilege, so
            # a standard user can leave it anywhere they can create a subdirectory and have the elevated
            # mount land wherever they chose. Nothing here mounts, so no image is needed.
            $script:JunctionTarget = (New-Item -Path "$TestDrive\JunctionTarget" -ItemType Directory -Force).FullName
            $script:JunctionMountPath = "$TestDrive\JunctionMountPath"
            $null = cmd.exe /c mklink /J "$script:JunctionMountPath" "$script:JunctionTarget"

            # ImagePath is validated before Path is, so it needs a file that exists for the mount path
            # validation to be reached at all. It never has to be a real image, as nothing gets that far.
            $script:DummyImage = "$TestDrive\DummyImage.wim"
            Set-Content -LiteralPath $script:DummyImage -Value 'not an image'
        }

        AfterAll {
            # Removed through cmd.exe so that the link goes and its target stays.
            $null = cmd.exe /c rmdir "$script:JunctionMountPath"
        }

        It 'Refuses a mount path that is a junction' {
            # Test-Path calls a junction a container and Get-ChildItem reads through it to an empty
            # target, so neither the emptiness check nor the create-if-absent check notices one.
            { Mount-ADTWimFile -ImagePath $script:DummyImage -Path $script:JunctionMountPath -Index 1 -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidPathParameterValue,Mount-ADTWimFile'
        }

        It 'Refuses a mount path reached through a junction' {
            # The redirection is the same whether the junction stands at the mount point or above it, and
            # a mount point that does not exist yet is the state this is first checked in.
            { Mount-ADTWimFile -ImagePath $script:DummyImage -Path "$script:JunctionMountPath\Beneath" -Index 1 -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidPathParameterValue,Mount-ADTWimFile'
        }

        It 'Accepts the directory the junction points at' -Skip:$script:TempIsRedirected {
            # The refusal has to be about the redirection rather than about the target being unusable,
            # so the same directory named directly must get past the mount path validation.
            $thrown = { Mount-ADTWimFile -ImagePath $script:DummyImage -Path $script:JunctionTarget -Index 1 -ErrorAction Stop } | Should -Throw -PassThru
            $thrown.FullyQualifiedErrorId | Should -Not -BeLike 'InvalidPathParameterValue*'
        }
    }

    Context 'A mount path that is not empty' -Skip:$script:TempIsRedirected {
        BeforeAll {
            # Nothing is mounted. Reading the image, the mount lookup and the mount are stood in for.
            Mock -ModuleName PSAppDeployToolkit Get-WindowsImage { [pscustomobject]@{ ImageIndex = 1 } }
            Mock -ModuleName PSAppDeployToolkit Get-ADTMountedWimFile { }
            Mock -ModuleName PSAppDeployToolkit Mount-WindowsImage { [pscustomobject]@{ Path = 'Pester' } }
            $script:NotEmptyImage = "$TestDrive\NotEmpty.wim"
            Set-Content -LiteralPath $script:NotEmptyImage -Value 'not an image'

            # Somewhere a junction in the mount path points, with something in it that has to survive.
            $script:Outside = (New-Item -Path "$TestDrive\Outside" -ItemType Directory -Force).FullName
            Set-Content -LiteralPath "$script:Outside\Sentinel.txt" -Value 'keep'
        }

        It 'Refuses it without -Force' {
            $mountPath = (New-Item -Path "$TestDrive\NotEmptyRefused" -ItemType Directory -Force).FullName
            Set-Content -LiteralPath "$mountPath\Leftover.txt" -Value 'x'
            { Mount-ADTWimFile -ImagePath $script:NotEmptyImage -Path $mountPath -Index 1 -ErrorAction Stop } | Should -Throw -ErrorId 'NonEmptyMountPathError,Mount-ADTWimFile'
            Test-Path -LiteralPath "$mountPath\Leftover.txt" | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Mount-WindowsImage -Times 0 -Exactly
        }

        It 'Empties and mounts a relative path in the same place, under PowerShell''s location' {
            # .NET reads a relative path from the process's directory. PowerShell's location can differ.
            $location = (New-Item -Path "$TestDrive\RelativeBase" -ItemType Directory -Force).FullName
            $null = New-Item -Path "$location\Relative" -ItemType Directory -Force
            Set-Content -LiteralPath "$location\Relative\Leftover.txt" -Value 'x'
            Push-Location -LiteralPath $location
            try
            {
                Mount-ADTWimFile -ImagePath $script:NotEmptyImage -Path 'Relative' -Index 1 -Force -ErrorAction Stop
            }
            finally
            {
                Pop-Location
            }
            @(Get-ChildItem -LiteralPath "$location\Relative" -Force).Count | Should -Be 0
            Should -Invoke -ModuleName PSAppDeployToolkit Mount-WindowsImage -Times 1 -Exactly -ParameterFilter { $Path -eq "$location\Relative" }
        }

        It 'Empties it with -Force, taking a junction in it as a link and leaving what it points at' {
            # A read-only file, a subfolder and a junction go too.
            $mountPath = (New-Item -Path "$TestDrive\NotEmptyForced" -ItemType Directory -Force).FullName
            Set-Content -LiteralPath "$mountPath\Leftover.txt" -Value 'x'
            Set-Content -LiteralPath "$mountPath\ReadOnly.txt" -Value 'x'
            (Get-Item -LiteralPath "$mountPath\ReadOnly.txt").Attributes = [System.IO.FileAttributes]::ReadOnly
            $null = New-Item -Path "$mountPath\Subfolder" -ItemType Directory
            Set-Content -LiteralPath "$mountPath\Subfolder\Nested.txt" -Value 'x'
            $null = cmd.exe /c mklink /J "$mountPath\Junction" "$script:Outside"
            try
            {
                Mount-ADTWimFile -ImagePath $script:NotEmptyImage -Path $mountPath -Index 1 -Force -ErrorAction Stop
                @(Get-ChildItem -LiteralPath $mountPath -Force).Count | Should -Be 0
                Test-Path -LiteralPath "$script:Outside\Sentinel.txt" | Should -BeTrue
                Should -Invoke -ModuleName PSAppDeployToolkit Mount-WindowsImage -Times 1 -Exactly
            }
            finally
            {
                # If still there, cmd.exe removes the link and leaves its target.
                if (Test-Path -LiteralPath "$mountPath\Junction")
                {
                    $null = cmd.exe /c rmdir "$mountPath\Junction"
                }
            }
        }
    }

    Context 'Where its paths are taken from' -Skip:$script:TempIsRedirected {
        BeforeAll {
            # Nothing is mounted. Reading the image, the mount lookup and the mount are stood in for.
            Mock -ModuleName PSAppDeployToolkit Get-WindowsImage { [pscustomobject]@{ ImageIndex = 1 } }
            Mock -ModuleName PSAppDeployToolkit Get-ADTMountedWimFile { }
            Mock -ModuleName PSAppDeployToolkit Mount-WindowsImage { [pscustomobject]@{ Path = 'Pester' } }
            $script:WhereImage = "$TestDrive\Where.wim"
            Set-Content -LiteralPath $script:WhereImage -Value 'not an image'
        }

        It 'Empties and mounts a -Path from Get-ChildItem where it is, wherever PowerShell is' {
            # Windows PowerShell's listed items give only their name as text.
            $listing = (New-Item -Path "$TestDrive\Listing" -ItemType Directory -Force).FullName
            $null = New-Item -Path "$listing\Listed" -ItemType Directory -Force
            Set-Content -LiteralPath "$listing\Listed\Leftover.txt" -Value 'x'

            # A folder of that name where PowerShell stands must be left alone.
            $location = (New-Item -Path "$TestDrive\ListingElsewhere" -ItemType Directory -Force).FullName
            $null = New-Item -Path "$location\Listed" -ItemType Directory -Force
            Set-Content -LiteralPath "$location\Listed\Sentinel.txt" -Value 'keep'
            Push-Location -LiteralPath $location
            try
            {
                Mount-ADTWimFile -ImagePath $script:WhereImage -Path (Get-ChildItem -LiteralPath $listing) -Index 1 -Force -ErrorAction Stop
            }
            finally
            {
                Pop-Location
            }
            @(Get-ChildItem -LiteralPath "$listing\Listed" -Force).Count | Should -Be 0
            Test-Path -LiteralPath "$location\Listed\Sentinel.txt" | Should -BeTrue
            $expected = [System.IO.Path]::GetFullPath("$listing\Listed")
            Should -Invoke -ModuleName PSAppDeployToolkit Mount-WindowsImage -Times 1 -Exactly -ParameterFilter { $Path -eq $expected }
        }

        It 'Empties and mounts a -Path .NET listed from the process''s own directory, wherever PowerShell is' {
            # Windows PowerShell can't tell such an item from one made from text.
            $listing = (New-Item -Path "$TestDrive\ProcessListing" -ItemType Directory -Force).FullName
            $null = New-Item -Path "$listing\Listed" -ItemType Directory -Force
            Set-Content -LiteralPath "$listing\Listed\Leftover.txt" -Value 'x'

            # A folder of that name where PowerShell stands must be left alone.
            $location = (New-Item -Path "$TestDrive\ProcessListingElsewhere" -ItemType Directory -Force).FullName
            $null = New-Item -Path "$location\Listed" -ItemType Directory -Force
            Set-Content -LiteralPath "$location\Listed\Sentinel.txt" -Value 'keep'
            $processDirectory = [System.Environment]::CurrentDirectory
            [System.Environment]::CurrentDirectory = $listing
            Push-Location -LiteralPath $location
            try
            {
                Mount-ADTWimFile -ImagePath $script:WhereImage -Path ([System.IO.DirectoryInfo]::new('.').GetDirectories('Listed')[0]) -Index 1 -Force -ErrorAction Stop
            }
            finally
            {
                Pop-Location
                [System.Environment]::CurrentDirectory = $processDirectory
            }
            @(Get-ChildItem -LiteralPath "$listing\Listed" -Force).Count | Should -Be 0
            Test-Path -LiteralPath "$location\Listed\Sentinel.txt" | Should -BeTrue
            $expected = [System.IO.Path]::GetFullPath("$listing\Listed")
            Should -Invoke -ModuleName PSAppDeployToolkit Mount-WindowsImage -Times 1 -Exactly -ParameterFilter { $Path -eq $expected }
        }

        It 'Takes a relative -ImagePath from PowerShell''s location, as Dismount-ADTWimFile does' {
            # .NET reads a relative path from the process's directory. PowerShell's location can differ.
            $location = (New-Item -Path "$TestDrive\ImageBase" -ItemType Directory -Force).FullName
            Set-Content -LiteralPath "$location\Relative.wim" -Value 'not an image'
            Push-Location -LiteralPath $location
            try
            {
                Mount-ADTWimFile -ImagePath '.\Relative.wim' -Path "$TestDrive\ImageBaseMount" -Index 1 -ErrorAction Stop
            }
            finally
            {
                Pop-Location
            }
            $expected = [System.IO.Path]::GetFullPath("$location\Relative.wim")
            Should -Invoke -ModuleName PSAppDeployToolkit Get-WindowsImage -Times 1 -Exactly -ParameterFilter { $ImagePath -eq $expected }
            Should -Invoke -ModuleName PSAppDeployToolkit Mount-WindowsImage -Times 1 -Exactly -ParameterFilter { $ImagePath -eq $expected }
        }

        It 'Takes an -ImagePath from Get-ChildItem where it is, wherever PowerShell is' {
            # Windows PowerShell's listed items give only their name as text.
            $listing = (New-Item -Path "$TestDrive\ImageListing" -ItemType Directory -Force).FullName
            Set-Content -LiteralPath "$listing\Listed.wim" -Value 'not an image'
            Push-Location -LiteralPath $TestDrive
            try
            {
                Mount-ADTWimFile -ImagePath (Get-ChildItem -LiteralPath $listing) -Path "$TestDrive\ImageListingMount" -Index 1 -ErrorAction Stop
            }
            finally
            {
                Pop-Location
            }
            $expected = [System.IO.Path]::GetFullPath("$listing\Listed.wim")
            Should -Invoke -ModuleName PSAppDeployToolkit Mount-WindowsImage -Times 1 -Exactly -ParameterFilter { $ImagePath -eq $expected }
        }

        It 'Hands an active session the full path of a relative -ImagePath' {
            # The session dismounts it at close, when PowerShell may stand elsewhere.
            $script:WhereSession = [pscustomobject]@{ Handed = [System.Collections.Generic.List[System.IO.FileInfo]]::new() }
            $script:WhereSession | Add-Member -MemberType ScriptMethod -Name AddMountedWimFile -Value { $this.Handed.Add($args[0]) }
            Mock -ModuleName PSAppDeployToolkit Test-ADTSessionActive { $true }
            Mock -ModuleName PSAppDeployToolkit Get-ADTSession { $script:WhereSession }
            $location = (New-Item -Path "$TestDrive\SessionBase" -ItemType Directory -Force).FullName
            Set-Content -LiteralPath "$location\Session.wim" -Value 'not an image'
            Push-Location -LiteralPath $location
            try
            {
                Mount-ADTWimFile -ImagePath 'Session.wim' -Path "$TestDrive\SessionBaseMount" -Index 1 -ErrorAction Stop
            }
            finally
            {
                Pop-Location
            }
            $script:WhereSession.Handed.Count | Should -Be 1
            $script:WhereSession.Handed[0].ToString() | Should -BeExactly ([System.IO.Path]::GetFullPath("$location\Session.wim"))
        }
    }

    Context 'Handing back its result' -Skip:$script:TempIsRedirected {
        BeforeAll {
            # Nothing is mounted. Reading the image, the mount lookup and the mount are stood in for.
            Mock -ModuleName PSAppDeployToolkit Get-WindowsImage { [pscustomobject]@{ ImageIndex = 1 } }
            Mock -ModuleName PSAppDeployToolkit Get-ADTMountedWimFile { }
            Mock -ModuleName PSAppDeployToolkit Mount-WindowsImage { [pscustomobject]@{ Path = 'Pester' } }
            $script:HandBackImage = "$TestDrive\HandBack.wim"
            Set-Content -LiteralPath $script:HandBackImage -Value 'not an image'
        }

        It 'Mounts nothing under -WhatIf, rather than failing' {
            # The DISM cmdlets take no -WhatIf to pass on.
            { Mount-ADTWimFile -ImagePath $script:HandBackImage -Path "$TestDrive\HandBackWhatIf" -Index 1 -WhatIf -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Mount-WindowsImage -Times 0 -Exactly
        }

        It 'Mounts under -Confirm:$false, rather than failing' {
            { Mount-ADTWimFile -ImagePath $script:HandBackImage -Path "$TestDrive\HandBackConfirm" -Index 1 -Confirm:$false -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Mount-WindowsImage -Times 1 -Exactly
        }

        It 'Returns nothing unless asked' {
            # Counted rather than piped. Should can't tell a null from nothing.
            @(Mount-ADTWimFile -ImagePath $script:HandBackImage -Path "$TestDrive\HandBackQuietly" -Index 1 -ErrorAction Stop).Count | Should -Be 0
            Should -Invoke -ModuleName PSAppDeployToolkit Mount-WindowsImage -Times 1 -Exactly
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Mount-ADTWimFile -ImagePath $script:HandBackImage -Path "$TestDrive\HandBack$Preference" -Index 1 -PassThru -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Mount-ADTWimFile') } -Times 0 -Exactly
        }
    }
}
