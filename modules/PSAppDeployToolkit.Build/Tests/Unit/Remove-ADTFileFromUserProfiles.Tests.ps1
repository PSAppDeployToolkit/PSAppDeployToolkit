BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

Describe 'Remove-ADTFileFromUserProfiles' {
    BeforeEach {
        # The function has no way to be pointed anywhere other than the real profiles, so the enumeration
        # of them is replaced with profiles rooted under TestDrive. Nothing outside TestDrive is touched.
        $script:ProfileRoot = "$TestDrive\Profiles$([System.Guid]::NewGuid().ToString('N'))"
        $script:Profiles = 1..2 | ForEach-Object {
            $path = "$script:ProfileRoot\User$_"
            $null = New-Item -Path "$path\AppData\Local\Vendor" -ItemType Directory -Force
            Set-Content -LiteralPath "$path\AppData\Local\Vendor\leftover.txt" -Value 'leftover'
            Set-Content -LiteralPath "$path\AppData\Local\Vendor\keep.dat" -Value 'keep'
            [PSADT.AccountManagement.UserProfileInfo]::new(
                [System.Security.Principal.NTAccount]::new("TESTONLY\User$_"),
                [System.Security.Principal.SecurityIdentifier]::new("S-1-5-21-1111111111-2222222222-3333333333-100$_"),
                [System.IO.DirectoryInfo]::new($path))
        }
        Mock -ModuleName PSAppDeployToolkit Get-ADTUserProfiles { return $script:Profiles }
    }

    Context 'Functionality' {
        It 'Removes the file from every profile' {
            Remove-ADTFileFromUserProfiles -Path 'AppData\Local\Vendor\leftover.txt' -ErrorAction Stop
            foreach ($userProfile in $script:Profiles)
            {
                Test-Path -LiteralPath "$($userProfile.ProfilePath.FullName)\AppData\Local\Vendor\leftover.txt" | Should -BeFalse
            }
        }

        It 'Leaves the rest of the profile alone' {
            Remove-ADTFileFromUserProfiles -Path 'AppData\Local\Vendor\leftover.txt' -ErrorAction Stop
            foreach ($userProfile in $script:Profiles)
            {
                Test-Path -LiteralPath "$($userProfile.ProfilePath.FullName)\AppData\Local\Vendor\keep.dat" | Should -BeTrue
            }
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Resolves a wildcard within each profile' {
            Remove-ADTFileFromUserProfiles -Path 'AppData\Local\Vendor\*.txt' -ErrorAction Stop
            Test-Path -LiteralPath "$($script:Profiles[0].ProfilePath.FullName)\AppData\Local\Vendor\leftover.txt" | Should -BeFalse
            Test-Path -LiteralPath "$($script:Profiles[0].ProfilePath.FullName)\AppData\Local\Vendor\keep.dat" | Should -BeTrue
        }

        It 'Removes several paths in the one call' {
            Remove-ADTFileFromUserProfiles -LiteralPath 'AppData\Local\Vendor\leftover.txt', 'AppData\Local\Vendor\keep.dat' -ErrorAction Stop
            @(Get-ChildItem -LiteralPath "$($script:Profiles[0].ProfilePath.FullName)\AppData\Local\Vendor" -File).Count | Should -Be 0
        }

        It 'Leaves a folder alone unless asked to recurse' {
            Remove-ADTFileFromUserProfiles -Path 'AppData\Local\Vendor' -ErrorAction Stop
            Test-Path -LiteralPath "$($script:Profiles[0].ProfilePath.FullName)\AppData\Local\Vendor" | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Removes a folder when asked to recurse' {
            Remove-ADTFileFromUserProfiles -Path 'AppData\Local\Vendor' -Recurse -ErrorAction Stop
            Test-Path -LiteralPath "$($script:Profiles[0].ProfilePath.FullName)\AppData\Local\Vendor" | Should -BeFalse
        }

        It 'Removes only the file a literal path names, not one its brackets would match' {
            # Made with .NET to keep the brackets literal.
            foreach ($userProfile in $script:Profiles)
            {
                [System.IO.File]::WriteAllText("$($userProfile.ProfilePath.FullName)\AppData\Local\Vendor\leftover[1].txt", 'bracketed')
                [System.IO.File]::WriteAllText("$($userProfile.ProfilePath.FullName)\AppData\Local\Vendor\leftover1.txt", 'plain')
            }
            Remove-ADTFileFromUserProfiles -LiteralPath 'AppData\Local\Vendor\leftover[1].txt' -ErrorAction Stop
            foreach ($userProfile in $script:Profiles)
            {
                [System.IO.File]::Exists("$($userProfile.ProfilePath.FullName)\AppData\Local\Vendor\leftover[1].txt") | Should -BeFalse
                [System.IO.File]::Exists("$($userProfile.ProfilePath.FullName)\AppData\Local\Vendor\leftover1.txt") | Should -BeTrue
            }
        }

        It 'Does not object to a path no profile has' {
            # A deployment cleans up after software that may never have run for a given user.
            { Remove-ADTFileFromUserProfiles -Path 'AppData\Local\NeverExisted\nothing.txt' -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Removes nothing with -WhatIf' {
            Remove-ADTFileFromUserProfiles -Path 'AppData\Local\Vendor\leftover.txt' -WhatIf -ErrorAction Stop
            Test-Path -LiteralPath "$($script:Profiles[0].ProfilePath.FullName)\AppData\Local\Vendor\leftover.txt" | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
    }

    Context 'Choosing the profiles' {
        It 'Passes the exclusions on to the profile lookup' {
            # The filtering is the profile lookup's job, so what matters here is that the caller's choices
            # reach it rather than being dropped on the floor.
            Remove-ADTFileFromUserProfiles -Path 'AppData\Local\Vendor\leftover.txt' -ExcludeNTAccount 'TESTONLY\User2' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Get-ADTUserProfiles -ParameterFilter { $ExcludeNTAccount -contains 'TESTONLY\User2' }
        }

        It 'Passes the profile switches on as well' {
            Remove-ADTFileFromUserProfiles -Path 'AppData\Local\Vendor\leftover.txt' -ExcludeDefaultUser -IncludeSystemProfiles -IncludeServiceProfiles -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Get-ADTUserProfiles -ParameterFilter { $ExcludeDefaultUser -and $IncludeSystemProfiles -and $IncludeServiceProfiles }
        }
    }

    Context 'Input Validation' {
        It 'Refuses a wildcard path and a literal one together' {
            { Remove-ADTFileFromUserProfiles -Path 'a' -LiteralPath 'b' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Requires a path' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Remove-ADTFileFromUserProfiles) | Should -BeFalse
        }
    }
}
