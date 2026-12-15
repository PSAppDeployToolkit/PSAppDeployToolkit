BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # LocalSystem has no profile here to read shell folders from.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'CallerIsLocalSystem', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:CallerIsLocalSystem = (Get-ADTCallerSid).IsWellKnown([System.Security.Principal.WellKnownSidType]::LocalSystemSid)

    # Other service accounts' own profiles are left out by default too.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'CallerIsServiceAccount', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:CallerIsServiceAccount = (Get-ADTCallerSid).Value -match '^S-1-5-(19|20|80|82|110)(-|$)'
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

        It 'Includes the account running the test' -Skip:$script:CallerIsServiceAccount {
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
            # The Default profile seeds first logons, and some callers want it.
            # Matched on its null SID, not a name real accounts can share.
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

        It 'Fills in the shell folder paths only with -LoadProfilePaths' -Skip:($script:CallerIsLocalSystem -or $script:CallerIsServiceAccount) {
            # Shell folder paths are opt-in and empty without it.
            # Asked of the caller's own profile alone, whose hive is loaded.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction { }
            $script:Mine.DesktopPath | Should -BeNullOrEmpty

            $loaded = Get-ADTUserProfiles -SID $script:Mine.SID -LoadProfilePaths -ErrorAction Stop
            $loaded.AppDataPath | Should -Not -BeNullOrEmpty
            $loaded.DesktopPath | Should -Not -BeNullOrEmpty
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction -Times 0 -Exactly
        }

        It 'Reads the Default profile''s paths from its own hive' {
            # They used to come from HKU\.DEFAULT, the system account's hive.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction { }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction { $UserProfiles } -ParameterFilter { $UserProfiles[0].SID.IsWellKnown([System.Security.Principal.WellKnownSidType]::NullSid) }
            $default = @(Get-ADTUserProfiles -LoadProfilePaths -FilterScript { $_.SID.IsWellKnown([System.Security.Principal.WellKnownSidType]::NullSid) } -ErrorAction Stop)
            $default.Count | Should -Be 1
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction -Times 1 -Exactly -ParameterFilter { $UserProfiles[0].SID.IsWellKnown([System.Security.Principal.WellKnownSidType]::NullSid) }
        }

        It 'Keeps the Default profile when its hive yields nothing' {
            # A hive that couldn't be read used to drop the profile.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction { }
            $default = @(Get-ADTUserProfiles -LoadProfilePaths -FilterScript { $_.SID.IsWellKnown([System.Security.Principal.WellKnownSidType]::NullSid) } -ErrorAction Stop)
            $default.Count | Should -Be 1
            $default[0].ProfilePath | Should -Not -BeNullOrEmpty
        }

        It 'Keeps a profile when its hive yields nothing' -Skip:($script:CallerIsLocalSystem -or $script:CallerIsServiceAccount) {
            # A hive that couldn't be read used to drop the profile.
            Mock -ModuleName PSAppDeployToolkit Test-Path { $false } -ParameterFilter { $LiteralPath -like 'Microsoft.PowerShell.Core\Registry::HKEY_USERS\*' }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction { }
            $kept = @(Get-ADTUserProfiles -SID $script:Mine.SID -LoadProfilePaths -ErrorAction Stop)
            $kept.Count | Should -Be 1
            $kept[0].ProfilePath | Should -Not -BeNullOrEmpty
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction -Times 1 -Exactly
        }

        It 'Reads the Default profile''s hive whatever -WhatIf says' {
            # Reading the Default profile's hive ignores -WhatIf.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction { }
            $null = Get-ADTUserProfiles -LoadProfilePaths -FilterScript { $_.SID.IsWellKnown([System.Security.Principal.WellKnownSidType]::NullSid) } -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction -Times 1 -Exactly -ParameterFilter { $UserProfiles[0].SID.IsWellKnown([System.Security.Principal.WellKnownSidType]::NullSid) -and $PesterBoundParameters.ContainsKey('WhatIf') -and !$PesterBoundParameters['WhatIf'] }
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
            # A failed profile is passed over and logged, whatever -ErrorAction says.
            # The translation's own log of an accountless SID is left out.
            { Get-ADTUserProfiles -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTUserProfiles') } -Times 0 -Exactly
        }

        It 'Completes without erroring for <Switch>' -ForEach @(
            @{ Switch = 'IncludeServiceProfiles' }
            @{ Switch = 'IncludeSystemProfiles' }
            @{ Switch = 'IncludeIISAppPoolProfiles' }
            @{ Switch = 'IncludeEpmProfiles' }
        ) {
            # Accountless service SIDs are skipped, and other failures only logged.
            $splat = @{ $Switch = $true }
            { Get-ADTUserProfiles @splat -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTUserProfiles') } -Times 0 -Exactly
        }

        It 'Returns the system profile and the rest when every kind is included' {
            # Including every kind leaves nothing to exclude. That used to make a pattern from nothing.
            $splat = @{ IncludeSystemProfiles = $true; IncludeServiceProfiles = $true; IncludeIISAppPoolProfiles = $true; IncludeEpmProfiles = $true }
            $all = @(Get-ADTUserProfiles @splat -ErrorAction Stop)
            $all | & { process { if ($_.SID.Value.Equals('S-1-5-18')) { return $_ } } } | Should -Not -BeNullOrEmpty
            $all.Count | Should -BeGreaterThan $script:Profiles.Count
        }

        It 'Lets the failure of a downstream command through as itself, without going on to the next profile' {
            # Not passed over as the profile's failure, nor wrapped by the call writing the profile.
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
