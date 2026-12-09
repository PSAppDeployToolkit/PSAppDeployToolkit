BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # Asking what is mounted goes through Get-WindowsImage, which needs elevation even to answer that
    # nothing is. A runtime skip rather than #Requires -RunAsAdministrator, which fails the container.
    $script:IsElevated = Test-ADTCallerElevated
}
BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Dismount-ADTWimFile' {
    # Mounting an image needs one to mount, and a mounted image is machine state rather than something
    # confined to a test. Only paths and images that are not mounted are asked about here.
    Context 'When nothing is mounted there' -Skip:(!$script:IsElevated) {
        It 'Does not object to a path with no image on it' {
            { Dismount-ADTWimFile -Path "$TestDrive\NotAMountPoint" -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Does not object to an image that is not mounted' {
            { Dismount-ADTWimFile -ImagePath "$TestDrive\NotAnImage.wim" -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Returns nothing' {
            @(Dismount-ADTWimFile -Path "$TestDrive\NotAMountPoint" -ErrorAction Stop).Count | Should -Be 0
        }
    }

    Context 'Prompting' {
        # Driven through a mocked lookup and dismount, as nothing is mounted for real.
        BeforeEach {
            Mock -ModuleName PSAppDeployToolkit Get-ADTMountedWimFile { [pscustomobject]@{ Path = "$TestDrive\Mounted" } }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTCommandWithRetries { }
            Mock -ModuleName PSAppDeployToolkit Remove-Item { }
        }

        It 'Dismounts nothing under -WhatIf, rather than failing' {
            # Get-ADTMountedWimFile takes no -WhatIf, so it can't be passed on to it.
            { Dismount-ADTWimFile -Path "$TestDrive\Mounted" -WhatIf -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTCommandWithRetries -Times 0 -Exactly
        }

        It 'Dismounts under -Confirm:$false, rather than failing' {
            { Dismount-ADTWimFile -Path "$TestDrive\Mounted" -Confirm:$false -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTCommandWithRetries -Times 1 -Exactly
        }

        It 'Takes a relative -<Parameter> from PowerShell''s location, as Mount-ADTWimFile does' -ForEach @(
            @{ Parameter = 'Path'; Name = 'Mounted' }
            @{ Parameter = 'ImagePath'; Name = 'Image.wim' }
        ) {
            # .NET reads a relative path from the process's directory, which PowerShell's location needn't be.
            Push-Location -LiteralPath $TestDrive
            try
            {
                $dismountParams = @{ $Parameter = ".\$Name" }
                Dismount-ADTWimFile @dismountParams -Confirm:$false -ErrorAction Stop
            }
            finally
            {
                Pop-Location
            }
            $expected = [System.IO.Path]::GetFullPath("$TestDrive\$Name")
            Should -Invoke -ModuleName PSAppDeployToolkit Get-ADTMountedWimFile -Times 1 -Exactly -ParameterFilter { $PesterBoundParameters[$Parameter].FullName -eq $expected }
        }
        It 'Looks up a -<Parameter> from Get-ChildItem where it is, wherever PowerShell is' -ForEach @(
            @{ Parameter = 'Path'; Name = 'Listed'; ItemType = 'Directory' }
            @{ Parameter = 'ImagePath'; Name = 'Listed.wim'; ItemType = 'File' }
        ) {
            # Windows PowerShell's listed items give only their name as text.
            $listing = (New-Item -Path "$TestDrive\Listing$Parameter" -ItemType Directory -Force).FullName
            $null = New-Item -Path "$listing\$Name" -ItemType $ItemType -Force
            Push-Location -LiteralPath $TestDrive
            try
            {
                $dismountParams = @{ $Parameter = Get-ChildItem -LiteralPath $listing }
                Dismount-ADTWimFile @dismountParams -Confirm:$false -ErrorAction Stop
            }
            finally
            {
                Pop-Location
            }
            $expected = [System.IO.Path]::GetFullPath("$listing\$Name")
            Should -Invoke -ModuleName PSAppDeployToolkit Get-ADTMountedWimFile -Times 1 -Exactly -ParameterFilter { $PesterBoundParameters[$Parameter].FullName -eq $expected }
        }
    }

    Context 'Input Validation' {
        It 'Requires something to dismount' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Dismount-ADTWimFile) | Should -BeFalse
        }

        It 'Refuses a path and an image together' {
            # They are the two ways of naming the same mount, and one of them has to win.
            { Dismount-ADTWimFile -Path "$TestDrive\A" -ImagePath "$TestDrive\B.wim" -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
