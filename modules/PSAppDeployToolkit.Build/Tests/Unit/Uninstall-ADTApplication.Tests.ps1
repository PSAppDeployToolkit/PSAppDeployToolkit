BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # Installing and removing a Windows Installer product needs elevation. Removal via an uninstall program
    # does not, as its entries are written under the current user's own hive, which is one of the three the
    # search covers.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'IsElevated', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:IsElevated = Test-ADTCallerElevated
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # The uninstall program the entries name, spelled out in full for every test but the one covering an
    # uninstall string that does not say where its program lives.
    $script:CmdPath = [System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'cmd.exe')

    # An uninstall program that runs and does nothing, for the tests that need one present but not taken.
    $script:NoOpCommand = "$script:CmdPath /c exit 0"

    # A package built for this: one feature, one component, no files, and a single empty registry key. It
    # installs and removes cleanly, which is what makes it safe to hand to Windows Installer here. Anything
    # already on the machine would mean changing software somebody is using.
    $script:Package = "$PSScriptRoot\..\Assets\PSAppDeployToolkit Test MSI.msi"

    # Read from the package rather than written down, so that rebuilding it does not silently leave these
    # tests asserting against a product that no longer exists.
    $script:Properties = Get-ADTMsiTableProperty -LiteralPath $script:Package -Table Property -ErrorAction Stop
    $script:ProductCode = $script:Properties['ProductCode']
    $script:ProductName = $script:Properties['ProductName']

    # The package is 32-bit, so its key lands in the WOW6432Node view of the registry. It is authored with
    # a Registry row of '+', which by design leaves the key behind when the product is removed, so the
    # cleanup has to take it away itself.
    $script:ProductKey = 'HKLM:\SOFTWARE\WOW6432Node\PSAppDeployToolkit TEST Reg'

    function Test-ProductInstalled
    {
        [CmdletBinding()]
        [OutputType([System.Boolean])]
        param
        (
        )

        return !!(Get-ADTApplication -ProductCode $script:ProductCode -InformationAction SilentlyContinue -ErrorAction Stop)
    }

    function Remove-TestProduct
    {
        [CmdletBinding()]
        param
        (
        )

        # By product code rather than by path, and quietly, since it runs as cleanup after tests that have
        # already removed the product themselves.
        if (Test-ProductInstalled)
        {
            $null = Start-ADTMsiProcess -Action Uninstall -ProductCode $script:ProductCode -NoDesktopRefresh -InformationAction SilentlyContinue -ErrorAction Stop
        }
    }
}

AfterAll {
    Remove-ADTTestApplicationEntries
    Import-ADTModuleUnderTest -Force
}

Describe 'Uninstall-ADTApplication' {
    Context 'Removing an application with an uninstall program' {
        AfterEach {
            Remove-ADTTestApplicationEntries
        }

        It 'Runs the quiet uninstall string and the application is gone' {
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = Get-ADTTestUninstallCommand -Name $name }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeFalse
            Get-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop | Should -BeNullOrEmpty
        }

        It 'Hands back what the uninstall program did on request' {
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = Get-ADTTestUninstallCommand -Name $name }
            $result = Uninstall-ADTApplication -Name $name -NameMatch Exact -PassThru -ErrorAction Stop
            $result | Should -BeOfType ([PSADT.ProcessManagement.ProcessResult])
            $result.ExitCode | Should -Be 0
        }

        It 'Lets the failure of a downstream command through as itself, without removing the next application, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $names = (New-ADTTestApplicationName), (New-ADTTestApplicationName)
            foreach ($name in $names)
            {
                New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = Get-ADTTestUninstallCommand -Name $name }
            }
            $script:Ran = 0
            $failure = { Uninstall-ADTApplication -Name $names -NameMatch Exact -PassThru -ErrorAction $Preference | ForEach-Object { $script:Ran++; throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            $script:Ran | Should -Be 1
            @($names | Where-Object { Test-ADTTestApplicationEntry -Name $_ }).Count | Should -Be 1
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Uninstall-ADTApplication') } -Times 0 -Exactly
        }

        It 'Leaves the application alone for -WhatIf' {
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = Get-ADTTestUninstallCommand -Name $name }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -WhatIf -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeTrue
        }

        It 'Falls back to the uninstall string when there is no quiet one' {
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ UninstallString = Get-ADTTestUninstallCommand -Name $name }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeFalse
        }

        It 'Prefers the quiet uninstall string when both are there' {
            # The plain string is the one that removes the entry and the quiet one does nothing, so the
            # entry surviving is what proves which of the two was taken.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = $script:NoOpCommand; UninstallString = Get-ADTTestUninstallCommand -Name $name }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeTrue
        }

        It 'Takes the plain uninstall string on request' {
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = $script:NoOpCommand; UninstallString = Get-ADTTestUninstallCommand -Name $name }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ForceUninstallString -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeFalse
        }

        It 'Leaves an application carrying no uninstall string alone' {
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Message -join [System.Environment]::NewLine).Contains('No UninstallString found') } -Times 1 -Exactly
        }

        It 'Resolves a program name that a PowerShell alias also answers to' {
            # `sc` is Set-Content's alias, and an alias reports no source at all, so looking the name up
            # without restricting it to applications hands the launcher an empty path. Asserted through a
            # mock because no program that shares a name with an alias can perform an uninstall.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = 'sc query' }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -ParameterFilter { $FilePath.EndsWith('sc.exe', [System.StringComparison]::OrdinalIgnoreCase) } -Times 1 -Exactly
        }

        It 'Runs an uninstall string whose program path holds an environment variable' {
            # The console check read the path before expanding it. That stopped the removal.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = '"%SystemRoot%\System32\cmd.exe" /c exit 0' }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -ParameterFilter { $CreateNoWindow -and ($FilePath -eq '%SystemRoot%\System32\cmd.exe') } -Times 1 -Exactly
        }

        It 'Finds the uninstall program on the path when the string does not qualify it' {
            # A registry command line need not say where its program lives, and most name only msiexec. The
            # record hands the name over as it was written, so this is resolved against the search path -
            # which is what lets a portable install's uninstaller be found where a fixed directory would not.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = Get-ADTTestUninstallCommand -Name $name -Unqualified }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeFalse
        }

        It 'Removes an application handed to it down the pipeline' {
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = Get-ADTTestUninstallCommand -Name $name }
            Get-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop | Uninstall-ADTApplication -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeFalse
        }

        It 'Replaces the arguments the uninstall string carried' {
            # The registry says to do nothing and the caller says to remove the entry, so the entry going
            # away is what proves the supplied arguments were used in place of the ones on the entry.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = $script:NoOpCommand }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ArgumentList '/c', 'reg.exe', 'delete', (Get-ADTTestApplicationKeyPath -Name $name -Native), '/f' -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeFalse
        }

        It 'Adds to the arguments the uninstall string carried' {
            # The entry supplies an incomplete command and the caller completes it, passed as one string so
            # that it is parsed into arguments rather than handed over whole.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = "$script:CmdPath /c reg.exe delete" }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -AdditionalArgumentList "`"$(Get-ADTTestApplicationKeyPath -Name $name -Native)`" /f" -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeFalse
        }

        It 'Appends several arguments to the ones the uninstall string carried' {
            # More than one addition is appended as given, where a single one is parsed first, so the two
            # are separate paths through the same switch.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = "$script:CmdPath /c reg.exe delete" }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -AdditionalArgumentList (Get-ADTTestApplicationKeyPath -Name $name -Native), '/f' -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeFalse
        }

        It 'Supplies arguments for an uninstall string that carried none' {
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = $script:CmdPath }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -AdditionalArgumentList '/c', 'reg.exe', 'delete', (Get-ADTTestApplicationKeyPath -Name $name -Native), '/f' -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeFalse
        }

        It 'Runs an uninstall program that takes no arguments' {
            # An uninstall string naming a program and nothing else has no arguments to pass on, which is
            # its own path. whoami reports and exits, so the entry is expected to survive its own removal.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = [System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'whoami.exe') }
            $result = Uninstall-ADTApplication -Name $name -NameMatch Exact -PassThru -ErrorAction Stop
            $result.ExitCode | Should -Be 0
            Test-ADTTestApplicationEntry -Name $name | Should -BeTrue
        }

        It 'Runs an uninstall program that is a batch file' {
            # A batch file has no executable header. Its extension decides instead.
            $name = New-ADTTestApplicationName
            $batch = [System.IO.Path]::Combine($TestDrive, "$name.cmd")
            [System.IO.File]::WriteAllText($batch, "@reg.exe delete `"$(Get-ADTTestApplicationKeyPath -Name $name -Native)`" /f`r`n")
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = "`"$batch`"" }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeFalse
        }

        It 'Judges a <Extension> file with no header to read by its extension' -ForEach @(
            @{ Extension = '.cmd'; Hidden = $true }
            @{ Extension = '.txt'; Hidden = $false }
        ) {
            # A batch file runs in a console like a console program. Anything else is left alone.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $name = New-ADTTestApplicationName
            $file = [System.IO.Path]::Combine($TestDrive, "$name$Extension")
            [System.IO.File]::WriteAllText($file, "@exit /b 0`r`n")
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = "`"$file`"" }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -ParameterFilter { ($FilePath -eq $file) -and ([System.Boolean]$CreateNoWindow -eq $Hidden) } -Times 1 -Exactly
        }

        It 'Objects to an exit code nobody said was acceptable' {
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = "$script:CmdPath /c exit 3" }
            { Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop } | Should -Throw -ErrorId 'ProcessExitCodeError,Uninstall-ADTApplication'
        }

        It 'Ends the deployment with the uninstall program''s exit code under -ExitOnProcessFailure' {
            # The v4 template runs with -ErrorAction Stop.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = "$script:CmdPath /c exit 3" }
            $deploy = "$TestDrive\Deploy$([System.Guid]::NewGuid().ToString('N'))"
            $null = New-Item -Path "$deploy\Files" -ItemType Directory -Force
            $session = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'UninstallSession' -DeployMode Silent -ScriptDirectory $deploy -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
            try
            {
                Uninstall-ADTApplication -Name $name -NameMatch Exact -ExitOnProcessFailure -ErrorAction Stop
                $session.IsClosed() | Should -BeTrue
                Should -Invoke -ModuleName PSAppDeployToolkit Exit-ADTInvocation -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 3 }
            }
            finally
            {
                # A failed test can leave the session open.
                if (Test-ADTSessionActive)
                {
                    Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
                }
            }
        }

        It 'Accepts an exit code the caller declared through -<Parameter>' -ForEach @(
            @{ Parameter = 'SuccessExitCodes' }
            @{ Parameter = 'RebootExitCodes' }
            @{ Parameter = 'IgnoreExitCodes' }
        ) {
            # The same non-zero exit, declared three different ways. Asked to stop on error, so the call
            # returning at all is what says the code was accepted rather than objected to.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = "$script:CmdPath /c exit 3" }
            $declaration = @{ $Parameter = 3 }
            $result = Uninstall-ADTApplication -Name $name -NameMatch Exact -PassThru -ErrorAction Stop @declaration
            $result.ExitCode | Should -Be 3
        }

        It 'Surfaces a failure to start the uninstall program' {
            # An entry left behind by something that removed its own uninstaller, which is the state a
            # half-removed application leaves the registry in.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = "$([System.IO.Path]::Combine($TestDrive, 'no-such-uninstaller.exe')) /S" }
            { Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop } | Should -Throw -ErrorId 'FileNotFoundException,Uninstall-ADTApplication'
            Test-ADTTestApplicationEntry -Name $name | Should -BeTrue
        }

        It 'Leaves it alone when only Windows Installer products were asked for' {
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = Get-ADTTestUninstallCommand -Name $name }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ApplicationType MSI -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeTrue
        }

        It 'Says there is no product code when a Windows Installer entry carries none' {
            # A product code comes from the entry's own name, so an entry claiming Windows Installer under a
            # name that is not a GUID leaves nothing to hand to msiexec.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ UninstallString = Get-ADTTestUninstallCommand -Name $name; WindowsInstaller = 1 }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Message -join [System.Environment]::NewLine).Contains('No ProductCode found') } -Times 1 -Exactly
        }
    }

    Context 'Removing an application that asks not to be removed' {
        AfterEach {
            Remove-ADTTestApplicationEntries
        }

        It 'Leaves an application flagged <Flag> alone' -ForEach @(
            @{ Flag = 'NoRemove'; Expected = 'flagged as [NoRemove]' }
            @{ Flag = 'SystemComponent'; Expected = 'No applications found for removal' }
        ) {
            # The two flags are refused at different points, which is what the expected message records: a
            # NoRemove application is found and then skipped, where a SystemComponent one is never returned
            # by the search at all.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = Get-ADTTestUninstallCommand -Name $name; $Flag = 1 }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Message -join [System.Environment]::NewLine).Contains($Expected) } -Times 1 -Exactly
        }

        It 'Leaves an application flagged SystemComponent alone when handed one' {
            # The search hides these unless it is forced, so the only way to arrive holding one is to force
            # the search and then not the removal, which a caller filtering for itself would do.
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = Get-ADTTestUninstallCommand -Name $name; SystemComponent = 1 }
            Get-ADTApplication -Name $name -NameMatch Exact -Force -ErrorAction Stop | Uninstall-ADTApplication -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Message -join [System.Environment]::NewLine).Contains('flagged as [SystemComponent]') } -Times 1 -Exactly
        }

        It 'Removes an application flagged <Flag> on -Force' -ForEach @(
            @{ Flag = 'NoRemove' }
            @{ Flag = 'SystemComponent' }
        ) {
            $name = New-ADTTestApplicationName
            New-ADTTestApplicationEntry -Name $name -Values @{ QuietUninstallString = Get-ADTTestUninstallCommand -Name $name; $Flag = 1 }
            Uninstall-ADTApplication -Name $name -NameMatch Exact -Force -ErrorAction Stop
            Test-ADTTestApplicationEntry -Name $name | Should -BeFalse
        }
    }

    Context 'Removing a Windows Installer product' -Skip:(!$script:IsElevated) {
        BeforeAll {
            # Elevated runs take turns over the test product. It installs under one product code.
            $script:ProductLock = $null
            $script:ProductLock = Enter-ADTTestLock -Name 'Global\PSADT.Tests.MsiProduct'

            # Keep the desktop refresh from starting the client in the signed-in user's session.
            Mock -ModuleName PSAppDeployToolkit Update-ADTDesktop { }
        }

        BeforeEach {
            if (!(Test-ProductInstalled))
            {
                Start-ADTMsiProcess -Action Install -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
            }
        }

        AfterAll {
            # Whatever is left installed here goes, and the key the package leaves behind goes with it.
            # Removed whether or not it was already there, as nothing but this package ever creates it:
            # keeping one that pre-existed would mean a run that once leaked the key leaks it for good.
            # A run that never got the lock leaves the product to the run that has it.
            if ($script:ProductLock)
            {
                try
                {
                    Remove-TestProduct
                    if (Test-Path -LiteralPath $script:ProductKey)
                    {
                        Remove-Item -LiteralPath $script:ProductKey -Recurse -Force
                    }
                }
                finally
                {
                    Exit-ADTTestLock -Lock $script:ProductLock
                }
            }
        }

        It 'Removes the product it was asked for by name' {
            Uninstall-ADTApplication -Name $script:ProductName -NameMatch Exact -ErrorAction Stop
            Test-ProductInstalled | Should -BeFalse
        }

        It 'Removes the product it was asked for by product code' {
            Uninstall-ADTApplication -ProductCode $script:ProductCode -ErrorAction Stop
            Test-ProductInstalled | Should -BeFalse
        }

        It 'Removes the product handed to it down the pipeline' {
            Get-ADTApplication -ProductCode $script:ProductCode -ErrorAction Stop | Uninstall-ADTApplication -ErrorAction Stop
            Test-ProductInstalled | Should -BeFalse
        }

        It 'Reports what Windows Installer did on request' {
            $result = Uninstall-ADTApplication -ProductCode $script:ProductCode -PassThru -ErrorAction Stop
            $result | Should -BeOfType ([PSADT.ProcessManagement.ProcessResult])
            $result.ExitCode | Should -Be 0
        }

        It 'Leaves the product in place for -WhatIf' {
            Uninstall-ADTApplication -ProductCode $script:ProductCode -WhatIf -ErrorAction Stop
            Test-ProductInstalled | Should -BeTrue
        }
    }

    Context 'When nothing matches' {
        BeforeAll {
            $script:Absent = "ADTNoSuchApplication$([System.Guid]::NewGuid().ToString('N'))"

            # Stand in for both removals, keeping a broken match from uninstalling anything.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            Mock -ModuleName PSAppDeployToolkit Start-ADTMsiProcess { }
        }

        It 'Removes nothing and says nothing' {
            @(Uninstall-ADTApplication -Name $script:Absent -ErrorAction Stop).Count | Should -Be 0
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMsiProcess -Times 0 -Exactly
        }

        It 'Does not object' {
            # A deployment uninstalls a previous version that may never have been there.
            { Uninstall-ADTApplication -Name $script:Absent -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMsiProcess -Times 0 -Exactly
        }

        It 'Finds nothing to remove for a product code nothing carries' {
            { Uninstall-ADTApplication -ProductCode ([System.Guid]::NewGuid()) -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMsiProcess -Times 0 -Exactly
        }

        It 'Finds nothing to remove for a filter that matches nothing' {
            { Uninstall-ADTApplication -FilterScript { $false } -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMsiProcess -Times 0 -Exactly
        }

        It 'Accepts matching a name by <Mode>' -ForEach @(
            @{ Mode = 'Contains' }
            @{ Mode = 'Exact' }
            @{ Mode = 'Wildcard' }
            @{ Mode = 'Regex' }
        ) {
            { Uninstall-ADTApplication -Name $script:Absent -NameMatch $Mode -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMsiProcess -Times 0 -Exactly
        }
    }

    Context 'Input Validation' {
        BeforeAll {
            # Stand in for both removals, keeping a broken refusal from uninstalling anything.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            Mock -ModuleName PSAppDeployToolkit Start-ADTMsiProcess { }
        }

        It 'Refuses a way of matching it does not know' {
            { Uninstall-ADTApplication -Name 'Anything' -NameMatch 'Fuzzy' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Refuses an application type it does not know' {
            { Uninstall-ADTApplication -Name 'Anything' -ApplicationType 'MSP' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Refuses a product code that is not a GUID' {
            { Uninstall-ADTApplication -ProductCode 'not-a-guid' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Refuses a search alongside an application it was handed' {
            # The two parameter sets are the two ways of naming what to remove, and mixing them would
            # leave it ambiguous which one won.
            $application = [PSADT.AppManagement.InstalledApplication]::new('Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\SOFTWARE\PSADTTestNoSuchApp', 'Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\SOFTWARE', 'PSADTTestNoSuchApp', $null, $null, 'PSADTTestNoSuchApp', [NullString]::Value, [NullString]::Value, [NullString]::Value, $null, $null, $null, [NullString]::Value, $null, $null, $false, $false, $false, $null)
            { Uninstall-ADTApplication -Name 'Anything' -InstalledApplication $application -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Uninstall-ADTApplication'
        }

        It 'Insists on being told what to remove' {
            # Nothing named and nothing piped would otherwise mean every application on the machine.
            { Uninstall-ADTApplication -ErrorAction Stop } | Should -Throw -ErrorId 'NullParameterValue,Uninstall-ADTApplication'
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMsiProcess -Times 0 -Exactly
        }
    }
}
