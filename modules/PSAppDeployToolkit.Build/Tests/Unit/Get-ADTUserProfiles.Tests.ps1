BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # LocalSystem has no profile of its own here, so it has no loaded hive to read shell folders from.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'CallerIsLocalSystem', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:CallerIsLocalSystem = (Get-ADTCallerSid).IsWellKnown([System.Security.Principal.WellKnownSidType]::LocalSystemSid)
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

Describe 'Get-ADTUserProfiles' {
    Context 'Functionality' {
        BeforeAll {
            $script:Profiles = @(Get-ADTUserProfiles -ErrorAction Stop)
            $callerSid = (Get-ADTCallerSid).Value
            $script:Mine = $script:Profiles | & { process { if ($_.SID.Value.Equals($callerSid)) { return $_ } } } | Select-Object -First 1

            # The profile the filtering tests act on. Deliberately not the caller's: LocalSystem has no
            # ordinary profile and is excluded by default, leaving nothing to act on. Any real profile will
            # do, which means anything but the default template, whose SID is the null one.
            $script:Subject = $script:Profiles | & { process { if (!$_.SID.IsWellKnown([System.Security.Principal.WellKnownSidType]::NullSid)) { return $_ } } } | Select-Object -First 1
        }

        It 'Returns profiles with an account and a path' {
            $script:Profiles.Count | Should -BeGreaterThan 0
            foreach ($userProfile in $script:Profiles)
            {
                $userProfile.NTAccount | Should -Not -BeNullOrEmpty
                $userProfile.SID | Should -BeOfType ([System.Security.Principal.SecurityIdentifier])
                $userProfile.ProfilePath | Should -Not -BeNullOrEmpty
            }
        }

        It 'Includes the account running the test' {
            # Unless that account has no profile to include. LocalSystem's lives under the Windows
            # directory and is a system profile, which this leaves out unless asked for them - so the
            # thing to check there is that it was correctly left out.
            if ((Get-ADTCallerSid).IsWellKnown([System.Security.Principal.WellKnownSidType]::LocalSystemSid))
            {
                $script:Mine | Should -BeNullOrEmpty
                @(Get-ADTUserProfiles -IncludeSystemProfiles -ErrorAction Stop) | & { process { if ($_.SID.Value.Equals('S-1-5-18')) { return $_ } } } | Should -Not -BeNullOrEmpty
                return
            }
            $script:Mine | Should -Not -BeNullOrEmpty
            $script:Mine.ProfilePath | Should -BeExactly ([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::UserProfile))
        }

        It 'Includes the default user unless asked not to' {
            # The default profile is what a first logon is seeded from, so callers copying files into every profile want it, and callers acting on real
            # people do not. Matched on the null SID it is given rather than its name, as real accounts such as defaultuser0 also contain "Default".
            $isDefault = { process { if ($_.SID.IsWellKnown([System.Security.Principal.WellKnownSidType]::NullSid) -and $_.NTAccount.Value.Equals('Default', [System.StringComparison]::Ordinal)) { return $_ } } }
            @($script:Profiles | & $isDefault).Count | Should -Be 1
            @(Get-ADTUserProfiles -ExcludeDefaultUser -ErrorAction Stop | & $isDefault).Count | Should -Be 0
        }

        It 'Leaves the system profiles out unless asked for them' {
            @(Get-ADTUserProfiles -IncludeSystemProfiles -ErrorAction Stop).Count | Should -BeGreaterThan $script:Profiles.Count
        }

        It 'Drops an account named to -ExcludeNTAccount' {
            $remaining = @(Get-ADTUserProfiles -ExcludeNTAccount $script:Subject.NTAccount -ErrorAction Stop)
            $remaining.Count | Should -Be ($script:Profiles.Count - 1)
            $remaining.SID.Value | Should -Not -Contain $script:Subject.SID.Value
        }

        It 'Returns just the profile asked for by -SID' {
            $single = @(Get-ADTUserProfiles -SID $script:Subject.SID -ErrorAction Stop)
            $single.Count | Should -Be 1
            $single[0].SID.Value | Should -BeExactly $script:Subject.SID.Value
        }

        It 'Returns a system profile asked for by -SID' {
            # The kinds left out by default are for listing every profile, not for one asked for by name.
            $system = @(Get-ADTUserProfiles -SID ([System.Security.Principal.SecurityIdentifier]::new('S-1-5-18')) -ErrorAction Stop)
            $system.Count | Should -Be 1
            $system[0].SID.Value | Should -BeExactly 'S-1-5-18'
        }

        It 'Applies a -FilterScript' {
            $script:WantedAccount = $script:Subject.NTAccount
            $filtered = @(Get-ADTUserProfiles -FilterScript { $_.NTAccount -eq $script:WantedAccount } -ErrorAction Stop)
            $filtered.Count | Should -Be 1
        }

        It 'Fills in the shell folder paths only with -LoadProfilePaths' -Skip:$script:CallerIsLocalSystem {
            # Reading a profile's shell folders means reading its registry hive, so it is opt-in and the paths are
            # empty without it. Asked of the caller's own profile alone, whose hive is loaded, so none is mounted.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction { }
            $script:Mine.DesktopPath | Should -BeNullOrEmpty

            $loaded = Get-ADTUserProfiles -SID $script:Mine.SID -LoadProfilePaths -ErrorAction Stop
            $loaded.AppDataPath | Should -Not -BeNullOrEmpty
            $loaded.DesktopPath | Should -Not -BeNullOrEmpty
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction -Times 0 -Exactly
        }

        It 'Rejects a repeated SID' {
            { Get-ADTUserProfiles -SID $script:Subject.SID, $script:Subject.SID -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Hands back nothing when a -SID has no profile, not even the profiles read before it' {
            # Under an -ErrorAction that doesn't stop, a profile read before the missing one isn't written out raw.
            $missing = [System.Security.Principal.SecurityIdentifier]::new('S-1-5-21-1-2-3-999999')
            @(Get-ADTUserProfiles -SID $script:Subject.SID, $missing -ErrorAction SilentlyContinue).Count | Should -Be 0
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTUserProfiles') } -Times 1 -Exactly
        }

        It 'Completes without erroring by default' {
            # A profile it fails on is passed over and only logged, as its own error, whatever -ErrorAction says. The
            # translation logs a SID with no account itself before the enumeration skips it, so that is left out.
            { Get-ADTUserProfiles -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTUserProfiles') } -Times 0 -Exactly
        }

        It 'Completes without erroring for <Switch>' -ForEach @(
            @{ Switch = 'IncludeServiceProfiles' }
            @{ Switch = 'IncludeSystemProfiles' }
            @{ Switch = 'IncludeIISAppPoolProfiles' }
            @{ Switch = 'IncludeEpmProfiles' }
        ) {
            # A service or app pool SID commonly has no account behind it, which the enumeration means to skip once
            # the translation has logged it. Any other failure translating it is only logged, as its own error.
            $splat = @{ $Switch = $true }
            { Get-ADTUserProfiles @splat -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTUserProfiles') } -Times 0 -Exactly
        }

        It 'Returns the system profile and the rest when every kind is included' {
            # Including every kind leaves nothing to exclude, which used to be joined into a pattern from nothing.
            $splat = @{ IncludeSystemProfiles = $true; IncludeServiceProfiles = $true; IncludeIISAppPoolProfiles = $true; IncludeEpmProfiles = $true }
            $all = @(Get-ADTUserProfiles @splat -ErrorAction Stop)
            $all | & { process { if ($_.SID.Value.Equals('S-1-5-18')) { return $_ } } } | Should -Not -BeNullOrEmpty
            $all.Count | Should -BeGreaterThan $script:Profiles.Count
        }

        It 'Lets the failure of a downstream command through as itself, without going on to the next profile' {
            # Not caught as the profile's own failure and passed over, or wrapped by the call that wrote the profile out.
            $script:Ran = 0
            $failure = { Get-ADTUserProfiles -ErrorAction Stop | ForEach-Object { $script:Ran++; throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            $script:Ran | Should -Be 1
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTUserProfiles') } -Times 0 -Exactly
        }

        It 'Lets the failure of a downstream command through as itself, for the Default profile' {
            # The Default profile is written after the rest, outside the catches around its own reading.
            $failure = { Get-ADTUserProfiles -FilterScript { $_.SID.IsWellKnown([System.Security.Principal.WellKnownSidType]::NullSid) } -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTUserProfiles') } -Times 0 -Exactly
        }

        It 'Asks the translation to fail rather than be ignored' {
            # Skipping itself is covered above by the real service and app pool profiles. This pins that
            # it is decided by which failure came back, asserted on the call as the other needs a live DC.
            Mock -ModuleName PSAppDeployToolkit ConvertTo-ADTNTAccountOrSID { [System.Security.Principal.NTAccount]::new('CONTOSO\someone') }
            $null = Get-ADTUserProfiles -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit ConvertTo-ADTNTAccountOrSID -ParameterFilter { $ErrorAction -eq 'Stop' }
            Should -Invoke -ModuleName PSAppDeployToolkit ConvertTo-ADTNTAccountOrSID -ParameterFilter { $ErrorAction -eq 'Ignore' } -Times 0
        }
    }
}
