BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # A caller running as SYSTEM runs the stub as the signed-in user instead.
    $script:CallerIsLocalSystem = (Get-ADTCallerSid).IsWellKnown([System.Security.Principal.WellKnownSidType]::LocalSystemSid)

    # Where local time is universal time, the two can't be told apart.
    $script:LocalTimeIsUniversal = [System.TimeZoneInfo]::Local.GetUtcOffset([System.DateTime]::UtcNow) -eq [System.TimeSpan]::Zero
}
BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Set-ADTActiveSetup' {
    BeforeAll {
        # Every registry path the module builds is rewritten to sit under TestRegistry, so the machine's
        # own Active Setup registrations are neither read nor written.
        Mock -ModuleName PSAppDeployToolkit Convert-ADTRegistryPath {
            $output = & (Get-Command -Source PSAppDeployToolkit -CommandType Function -Name 'Convert-ADTRegistryPath') @PesterBoundParameters
            return $output -replace '^Microsoft\.PowerShell\.Core\\Registry::', "Microsoft.PowerShell.Core\Registry::$((Get-PSDrive -Name TestRegistry).Root)\"
        }

        # The caller's own profile, whose hive is loaded already, so a purge mounts nothing for it.
        $script:CallerSid = Get-ADTCallerSid
        $script:CallerProfile = [PSADT.AccountManagement.UserProfileInfo]::new(
            $script:CallerSid.Translate([System.Security.Principal.NTAccount]),
            $script:CallerSid,
            [System.IO.DirectoryInfo]::new($env:USERPROFILE))
    }

    BeforeEach {
        $script:Key = "ADTTestOnly$([System.Guid]::NewGuid().ToString('N'))"
        $script:MachineKey = "TestRegistry:\HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Active Setup\Installed Components\$script:Key"
        $script:StubPath = "$TestDrive\Stub$([System.Guid]::NewGuid().ToString('N')).vbs"
        Set-Content -LiteralPath $script:StubPath -Value "' a stub"
    }

    Context 'Registering a stub' {
        # -NoExecute throughout, so the stub is registered for future logons rather than being run now.
        It 'Creates the machine registration' {
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            Test-Path -LiteralPath $script:MachineKey | Should -BeTrue
        }

        It 'Records what Active Setup needs to run it' {
            # Windows compares Version against the per-user copy and runs StubPath when they differ, so a
            # registration missing either of them never fires.
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            $values = (Get-Item -LiteralPath $script:MachineKey).GetValueNames()
            $values | Should -Contain 'StubPath'
            $values | Should -Contain 'Version'
            $values | Should -Contain 'IsInstalled'
        }

        It 'Marks the registration as installed' {
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            (Get-Item -LiteralPath $script:MachineKey).GetValue('IsInstalled') | Should -Be 1
        }

        It 'Marks it as not installed when disabled' {
            # Disabling is how a deployment stops a registration from firing without removing it.
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -DisableActiveSetup -ErrorAction Stop
            (Get-Item -LiteralPath $script:MachineKey).GetValue('IsInstalled') | Should -Be 0
        }

        It 'Takes the version it was given' {
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -Version '1,2,3,4' -ErrorAction Stop
            (Get-Item -LiteralPath $script:MachineKey).GetValue('Version') | Should -BeExactly '1,2,3,4'
        }

        It 'Stamps a Gregorian version under a culture with another calendar' {
            # Thai's Buddhist calendar puts the year 543 ahead of the Gregorian.
            $culture = [System.Threading.Thread]::CurrentThread.CurrentCulture
            try
            {
                [System.Threading.Thread]::CurrentThread.CurrentCulture = [System.Globalization.CultureInfo]::GetCultureInfo('th-TH')
                Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            }
            finally
            {
                [System.Threading.Thread]::CurrentThread.CurrentCulture = $culture
            }
            (Get-Item -LiteralPath $script:MachineKey).GetValue('Version') | Should -Match "^$([System.DateTime]::UtcNow.ToString('yy', [System.Globalization.CultureInfo]::InvariantCulture))\d{2},\d{4},\d{4}$"
        }

        It 'Stamps the version from universal time' -Skip:$script:LocalTimeIsUniversal {
            # Local time repeats an hour when daylight saving ends. That could stamp a lower version.
            $before = [System.DateTime]::UtcNow.ToString('yyMM,ddHH', [System.Globalization.CultureInfo]::InvariantCulture)
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            $after = [System.DateTime]::UtcNow.ToString('yyMM,ddHH', [System.Globalization.CultureInfo]::InvariantCulture)
            (Get-Item -LiteralPath $script:MachineKey).GetValue('Version').Substring(0, 9) | Should -BeIn $before, $after
        }

        It 'Stamps a default version above the one already registered' {
            # A stamp from a local time ahead of UTC can be later than the time now.
            $null = New-Item -Path $script:MachineKey -Force
            $null = New-ItemProperty -LiteralPath $script:MachineKey -Name Version -Value '9912,3123,5959' -PropertyType String -Force
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            (Get-Item -LiteralPath $script:MachineKey).GetValue('Version') | Should -BeExactly '9912,3123,5960'
        }

        It 'Registers a .cmd stub that cmd.exe runs when its path holds <Case>' -ForEach @(
            @{ Case = 'parentheses'; Folder = 'Paren(x86)' }
            @{ Case = 'an ampersand and spaces'; Folder = 'A & B' }
        ) {
            # Carets used to be put inside the quotes, where cmd.exe keeps them as part of the path.
            $folder = (New-Item -Path "$TestDrive\$Folder" -ItemType Directory -Force).FullName
            $marker = "$TestDrive\Ran$([System.Guid]::NewGuid().ToString('N')).txt"
            $stub = "$folder\Stub.cmd"
            Set-Content -LiteralPath $stub -Value "@echo ran %*> `"$marker`"" -Encoding Ascii
            Set-ADTActiveSetup -StubExePath $stub -ArgumentList '/x' -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop

            # Run the registered command line the way Active Setup would.
            $commandLine = (Get-Item -LiteralPath $script:MachineKey).GetValue('StubPath') -replace '^"[^"]+"\s+'
            Start-Process -FilePath "$([System.Environment]::SystemDirectory)\cmd.exe" -ArgumentList $commandLine -WindowStyle Hidden -Wait
            Test-Path -LiteralPath $marker | Should -BeTrue
        }

        It 'Registers a stub whose path names a variable holding parentheses, unchecked' {
            # Such a variable wasn't recognised. The path was checked as written and refused.
            Set-ADTActiveSetup -StubExePath '%ProgramFiles(x86)%\ADTNoSuchVendor\stub.exe' -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            (Get-Item -LiteralPath $script:MachineKey).GetValue('StubPath', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) | Should -BeExactly '"%ProgramFiles(x86)%\ADTNoSuchVendor\stub.exe"'
        }

        It 'Refuses a version with an octet too large to compare' {
            { Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -Version '20240101123045' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.ArgumentException]) -ErrorId 'InvalidVersionParameterValue,Set-ADTActiveSetup'
            Test-Path -LiteralPath $script:MachineKey | Should -BeFalse
        }

        It 'Registers nothing with -WhatIf' {
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -WhatIf -ErrorAction Stop
            Test-Path -LiteralPath $script:MachineKey | Should -BeFalse
        }
    }

    Context 'Copying a stub the session ships' {
        BeforeAll {
            # A session whose Files folder holds the stub, standing in for a real deployment.
            $script:Files = (New-Item -Path "$TestDrive\Files" -ItemType Directory -Force).FullName
            Set-Content -LiteralPath "$script:Files\Shipped.vbs" -Value "' a shipped stub"
            Mock -ModuleName PSAppDeployToolkit Test-ADTSessionActive { $true }
            Mock -ModuleName PSAppDeployToolkit Get-ADTSession { [pscustomobject]@{ InstallName = 'ShippedStub'; DirFiles = $script:Files } }
        }

        It 'Copies it to where an environment variable in the path points' {
            # The copy used to treat the variable's name as a folder under the current location.
            $env:ADTTESTSTUBDEST = "$TestDrive\Expanded"
            Push-Location -LiteralPath $TestDrive
            try
            {
                Set-ADTActiveSetup -StubExePath '%ADTTESTSTUBDEST%\Shipped.vbs' -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            }
            finally
            {
                Pop-Location
                $env:ADTTESTSTUBDEST = $null
            }
            Test-Path -LiteralPath "$TestDrive\Expanded\Shipped.vbs" -PathType Leaf | Should -BeTrue
        }

        It 'Copies a stub from a folder whose name holds brackets' {
            # The copy read the shipped path as a wildcard, which matched nothing.
            $script:BracketedFiles = (New-Item -Path "$TestDrive\Files [x64]" -ItemType Directory -Force).FullName
            Set-Content -LiteralPath "$script:BracketedFiles\Bracketed.vbs" -Value "' a shipped stub"
            Mock -ModuleName PSAppDeployToolkit Get-ADTSession { [pscustomobject]@{ InstallName = 'ShippedStub'; DirFiles = $script:BracketedFiles } }
            Set-ADTActiveSetup -StubExePath "$TestDrive\Bracketed\Bracketed.vbs" -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            Test-Path -LiteralPath "$TestDrive\Bracketed\Bracketed.vbs" -PathType Leaf | Should -BeTrue
        }

        It 'Copies and registers nothing with -WhatIf, rather than failing' {
            # The copy honoured -WhatIf, then the check for the copied file failed.
            { Set-ADTActiveSetup -StubExePath "$TestDrive\WhatIf\Shipped.vbs" -Key $script:Key -Description 'Test only' -NoExecute -WhatIf -ErrorAction Stop } | Should -Not -Throw
            Test-Path -LiteralPath "$TestDrive\WhatIf\Shipped.vbs" | Should -BeFalse
            Test-Path -LiteralPath $script:MachineKey | Should -BeFalse
        }
    }

    Context 'Purging a registration' {
        BeforeAll {
            # The caller's own profile alone, whose hive is always loaded.
            Mock -ModuleName PSAppDeployToolkit Get-ADTUserProfiles {
                $sid = Get-ADTCallerSid
                return [PSADT.AccountManagement.UserProfileInfo]::new($sid.Translate([System.Security.Principal.NTAccount]), $sid, [System.IO.DirectoryInfo]::new($env:USERPROFILE))
            }
        }

        It 'Removes the machine registration' {
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            Set-ADTActiveSetup -Key $script:Key -PurgeActiveSetupKey -ErrorAction Stop
            Test-Path -LiteralPath $script:MachineKey | Should -BeFalse
        }

        It 'Removes the registration from each user profile' {
            # Windows copies the registration into each user's hive at logon, Version included.
            Mock -ModuleName PSAppDeployToolkit Get-ADTUserProfiles { return $script:CallerProfile }

            # The caller's own SID resolves to HKEY_CURRENT_USER, not HKEY_USERS.
            $userKey = "TestRegistry:\HKEY_CURRENT_USER\Software\Microsoft\Active Setup\Installed Components\$script:Key"
            $null = New-Item -Path $userKey -Force
            $null = New-ItemProperty -LiteralPath $userKey -Name 'Version' -Value '1,0,0,0'
            Set-ADTActiveSetup -Key $script:Key -PurgeActiveSetupKey -ErrorAction Stop
            Test-Path -LiteralPath $userKey | Should -BeFalse
        }

        It 'Removes the machine registration when there are no user profiles' {
            # A machine still in OOBE has no profiles besides the Default User, which a purge skips.
            Mock -ModuleName PSAppDeployToolkit Get-ADTUserProfiles { }
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            Set-ADTActiveSetup -Key $script:Key -PurgeActiveSetupKey -ErrorAction Stop
            Test-Path -LiteralPath $script:MachineKey | Should -BeFalse
        }

        It 'Does not object when there is nothing registered' {
            # Purging a registration that never existed logs no error.
            { Set-ADTActiveSetup -Key $script:Key -PurgeActiveSetupKey -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Removes nothing with -WhatIf' {
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop
            Set-ADTActiveSetup -Key $script:Key -PurgeActiveSetupKey -WhatIf -ErrorAction Stop
            Test-Path -LiteralPath $script:MachineKey | Should -BeTrue
        }
    }

    Context 'Running the stub for the current user' -Skip:$script:CallerIsLocalSystem {
        BeforeEach {
            # A stand-in for starting the stub, answering like a successful run.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { if ($PesterBoundParameters['PassThru']) { [PSADT.ProcessManagement.ProcessResult]::new(0, $null, $null, $null) } }
        }

        It 'Hands back the stub''s result with -PassThru, just the once' {
            $result = @(Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -PassThru -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([PSADT.ProcessManagement.ProcessResult])
            $result[0].ExitCode | Should -Be 0
        }

        It 'Runs the stub when the user''s recorded version has an octet too large to compare' {
            # Reading such a version used to throw, after the machine's registration was written.
            $userKey = "TestRegistry:\HKEY_CURRENT_USER\Software\Microsoft\Active Setup\Installed Components\$script:Key"
            $null = New-Item -Path $userKey -Force
            $null = New-ItemProperty -LiteralPath $userKey -Name Version -Value '99999999999,0,0,0' -PropertyType String
            Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -Version '1,0,0,0' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly
        }

        It 'Expands environment variables for a <Extension> stub, as the run as SYSTEM does' -ForEach @(
            @{ Extension = '.vbs' }
            @{ Extension = '.exe' }
        ) {
            # A .vbs stub is run with arguments, and an .exe one without.
            $stub = "$TestDrive\Stub$([System.Guid]::NewGuid().ToString('N'))$Extension"
            Set-Content -LiteralPath $stub -Value 'a stub'
            Set-ADTActiveSetup -StubExePath $stub -Key $script:Key -Description 'Test only' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ExpandEnvironmentVariables }
        }

        It 'Hands back nothing without -PassThru' {
            @(Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -ErrorAction Stop).Count | Should -Be 0
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly
        }

        It 'Releases the stub''s result when it cannot record the run' {
            # A stand-in records its own release in place of a real result.
            $handedBack = [System.Collections.Generic.List[System.Object]]::new()
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess {
                $result = [pscustomobject]@{ ExitCode = 0; Disposed = $false }
                $result | Add-Member -MemberType ScriptMethod -Name Dispose -Value { $this.Disposed = $true }
                $handedBack.Add($result)
                $result
            }.GetNewClosure()

            # Only the per-user write fails, the machine's goes through.
            Mock -ModuleName PSAppDeployToolkit Set-ADTRegistryKey { & (Get-Command -Source PSAppDeployToolkit -CommandType Function -Name 'Set-ADTRegistryKey') @PesterBoundParameters }
            Mock -ModuleName PSAppDeployToolkit Set-ADTRegistryKey { throw 'A registry failure.' } -ParameterFilter { $LiteralPath -like '*HKEY_CURRENT_USER*' }
            @(Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -PassThru -ErrorAction SilentlyContinue).Count | Should -Be 0
            $handedBack.Count | Should -Be 1
            $handedBack[0].Disposed | Should -BeTrue
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Test only' -PassThru -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Set-ADTActiveSetup') } -Times 0 -Exactly
        }
    }

    Context 'Input Validation' {
        It 'Requires a key to register under' {
            # Description is mandatory outside a session. Only the key is left out.
            Test-ADTParameterSetSatisfied -Command (Get-Command Set-ADTActiveSetup) -Parameter StubExePath, NoExecute, Description | Should -BeFalse
            Test-ADTParameterSetSatisfied -Command (Get-Command Set-ADTActiveSetup) -Parameter StubExePath, NoExecute, Description, Key | Should -BeTrue
        }

        It 'Requires a stub to register' {
            # Description is mandatory outside a session. Only the stub is left out.
            Test-ADTParameterSetSatisfied -Command (Get-Command Set-ADTActiveSetup) -Parameter Key, Description | Should -BeFalse
            Test-ADTParameterSetSatisfied -Command (Get-Command Set-ADTActiveSetup) -Parameter Key, Description, StubExePath | Should -BeTrue
        }

        It 'Refuses a stub that is not there' {
            { Set-ADTActiveSetup -StubExePath "$TestDrive\NeverExisted.vbs" -Key $script:Key -Description 'Test only' -NoExecute -ErrorAction Stop } | Should -Throw -ErrorId 'ActiveSetupFileNotFound,Set-ADTActiveSetup'
        }

        It 'Refuses an execution policy it does not know' {
            { Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Pester' -NoExecute -ExecutionPolicy 'Whatever' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentTransformationError,Set-ADTActiveSetup'
        }

        It 'Refuses a purge alongside a registration' {
            # Purging and registering are opposite requests, and one of them has to win.
            { Set-ADTActiveSetup -StubExePath $script:StubPath -Key $script:Key -Description 'Pester' -PurgeActiveSetupKey -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Set-ADTActiveSetup'
        }
    }
}
