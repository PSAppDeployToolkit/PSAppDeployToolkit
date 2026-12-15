BeforeDiscovery {
    # Read the v3 front end without running it.
    $frontend = [System.Management.Automation.Language.Parser]::ParseFile([System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, '..', '..', '..', 'PSAppDeployToolkit', 'opt', 'Frontend', 'v3', 'AppDeployToolkit', 'AppDeployToolkitMain.ps1')), [ref]$null, [ref]$null)

    # Each wrapper with a try anywhere in it.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'Wrappers', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:Wrappers = $frontend.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false) | & {
        process
        {
            if ($_.Body.Find({ $args[0] -is [System.Management.Automation.Language.TryStatementAst] }, $true))
            {
                @{ Name = $_.Name }
            }
        }
    }

    # An ARM64 Windows has an ARM64 cmd.exe, which v3 names Unknown.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'SystemIsArm64', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:SystemIsArm64 = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq [System.Runtime.InteropServices.Architecture]::Arm64
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # Read the v3 front end without running it.
    $script:Frontend = [System.Management.Automation.Language.Parser]::ParseFile([System.IO.Path]::Combine((Get-Module -Name PSAppDeployToolkit).ModuleBase, 'opt', 'Frontend', 'v3', 'AppDeployToolkit', 'AppDeployToolkitMain.ps1'), [ref]$null, [ref]$null)
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}

Describe 'AppDeployToolkitMain.ps1' {
    Context 'Compatibility wrappers' {
        It 'Writes what <Name> hands back after its catch' -ForEach $script:Wrappers {
            # Output written inside any try reaches its catch on a downstream failure.
            $function = $script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq $Name) }, $false)
            $unassigned = $function.Body.FindAll({
                    param ($ast)
                    if ($ast -isnot [System.Management.Automation.Language.TryStatementAst])
                    {
                        return $false
                    }

                    # An inner try's output goes to the outer one.
                    for ($parent = $ast.Parent; $parent -ne $function.Body; $parent = $parent.Parent)
                    {
                        if ($parent -is [System.Management.Automation.Language.TryStatementAst])
                        {
                            return $false
                        }
                    }
                    return !(($ast.Parent -is [System.Management.Automation.Language.AssignmentStatementAst]) -and ($ast.Parent.Right -eq $ast))
                }, $true)
            @($unassigned).Count | Should -Be 0
        }
    }

    Context 'Execute-Process' {
        BeforeAll {
            # Define Execute-Process and Execute-MSI to stand for every wrapper, with the Exit-Script they can end on.
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Execute-Process') }, $false).Extent.Text))
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Execute-MSI') }, $false).Extent.Text))
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Execute-MSP') }, $false).Extent.Text))
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Exit-Script') }, $false).Extent.Text))

            # Its deprecation warning reads a switch the front end defines.
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }
            Mock Start-ADTProcess { [PSADT.ProcessManagement.ProcessResult]::new(0) }
            Mock Start-ADTMsiProcess { [PSADT.ProcessManagement.ProcessResult]::new(0) }
            Mock Start-ADTMspProcess { }
        }

        It 'Hands Start-<Target> a call it binds for <Case>, as v3.10.2 settled it' -ForEach @(
            @{ Case = '-WindowStyle Normal with -CreateNoWindow'; Command = 'Execute-Process'; Target = 'ADTProcess'; Arguments = @{ Path = 'cmd.exe'; WindowStyle = 'Normal'; CreateNoWindow = $true }; Present = @('CreateNoWindow'); Absent = @('WindowStyle') }
            @{ Case = '-WindowStyle Hidden with -CreateNoWindow'; Command = 'Execute-Process'; Target = 'ADTProcess'; Arguments = @{ Path = 'cmd.exe'; WindowStyle = 'Hidden'; CreateNoWindow = $true }; Present = @('WindowStyle'); Absent = @('CreateNoWindow') }
            @{ Case = '-WindowStyle with -CreateNoWindow through the shell'; Command = 'Execute-Process'; Target = 'ADTProcess'; Arguments = @{ Path = 'cmd.exe'; WindowStyle = 'Normal'; CreateNoWindow = $true; UseShellExecute = $true }; Present = @('WindowStyle'); Absent = @('CreateNoWindow') }
            @{ Case = '-NoWait with -IgnoreExitCodes'; Command = 'Execute-Process'; Target = 'ADTProcess'; Arguments = @{ Path = 'cmd.exe'; NoWait = $true; IgnoreExitCodes = '1,2' }; Present = @('NoWait'); Absent = @('IgnoreExitCodes') }
            @{ Case = '-NoWait with -IgnoreExitCodes'; Command = 'Execute-MSI'; Target = 'ADTMsiProcess'; Arguments = @{ Path = 'Package.msi'; NoWait = $true; IgnoreExitCodes = '1,2' }; Present = @('NoWait'); Absent = @('IgnoreExitCodes') }
        ) {
            # v4 keeps each pair in sets of their own, where v3.10.2 had no sets at all.
            $Arguments.Path = [System.IO.Path]::Combine([System.Environment]::SystemDirectory, $Arguments.Path)
            { & $Command @Arguments } | Should -Not -Throw
            Should -Invoke "Start-$Target" -Times 1 -Exactly -ParameterFilter { @($Present | Where-Object { !$PesterBoundParameters.ContainsKey($_) }).Count -eq 0 -and @($Absent | Where-Object { $PesterBoundParameters.ContainsKey($_) }).Count -eq 0 }
        }

        It 'Lets the failure of a downstream command through as itself, under -ContinueOnError <ContinueOnError>' -ForEach @(
            @{ ContinueOnError = $true }
            @{ ContinueOnError = $false }
        ) {
            # Caught inside the wrapper, the failure was relabelled or dropped.
            $failure = { Execute-Process -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'cmd.exe')) -PassThru -ContinueOnError $ContinueOnError | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }

        It 'Ends on a failing exit code only with -ExitOnProcessFailure <ExitOnProcessFailure>, whatever -ContinueOnError <ContinueOnError> says' -ForEach @(
            @{ ContinueOnError = $false; ExitOnProcessFailure = $true }
            @{ ContinueOnError = $true; ExitOnProcessFailure = $true }
            @{ ContinueOnError = $false; ExitOnProcessFailure = $false }
            @{ ContinueOnError = $true; ExitOnProcessFailure = $false }
        ) {
            # In v3.10.2 -ContinueOnError covered only a process that couldn't run.
            Mock Start-ADTProcess { Write-Error -Exception ([PSADT.ProcessManagement.ProcessException]::new('A failing exit code.', [PSADT.ProcessManagement.ProcessResult]::new(1603))) }
            Mock Exit-Script { }
            Execute-Process -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'cmd.exe')) -ContinueOnError $ContinueOnError -ExitOnProcessFailure $ExitOnProcessFailure
            $exits = if ($ExitOnProcessFailure)
            {
                1
            }
            else
            {
                0
            }
            Should -Invoke Exit-Script -Times $exits -Exactly -ParameterFilter { $ExitCode -eq 1603 }
        }

        It 'Starts a <Command> -NoWait launch without judging its exit code, under -ExitOnProcessFailure <ExitOnProcessFailure>' -ForEach @(
            @{ Command = 'Execute-Process'; Path = 'cmd.exe'; Target = 'Start-ADTProcess'; ExitOnProcessFailure = $true }
            @{ Command = 'Execute-Process'; Path = 'cmd.exe'; Target = 'Start-ADTProcess'; ExitOnProcessFailure = $false }
            @{ Command = 'Execute-MSI'; Path = 'Package.msi'; Target = 'Start-ADTMsiProcess'; ExitOnProcessFailure = $true }
            @{ Command = 'Execute-MSI'; Path = 'Package.msi'; Target = 'Start-ADTMsiProcess'; ExitOnProcessFailure = $false }
        ) {
            # No -NoWait parameter set takes -ExitOnProcessFailure.
            & $Command -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, $Path)) -NoWait -ExitOnProcessFailure $ExitOnProcessFailure
            Should -Invoke $Target -Times 1 -Exactly -ParameterFilter { $NoWait -and !$PesterBoundParameters.ContainsKey('ExitOnProcessFailure') -and !$PesterBoundParameters.ContainsKey('ErrorAction') }
        }
        It 'Only logs <Case>, as v3.10.2 did' -ForEach @(
            @{ Case = 'exit code 1605 from msiexec'; Path = 'msiexec.exe'; Code = 1605 }
            @{ Case = 'an update wusa finds not applicable'; Path = 'wusa.exe'; Code = -2145124329 }
            @{ Case = 'exit code 17025 from fullfile'; Path = 'fullfile.exe'; Code = 17025 }
        ) {
            # A stand-in that fails the exit code without throwing.
            Mock Start-ADTProcess { Write-Error -Exception ([PSADT.ProcessManagement.ProcessException]::new('A failing exit code.', [PSADT.ProcessManagement.ProcessResult]::new($Code))); [PSADT.ProcessManagement.ProcessResult]::new($Code) }
            Mock Exit-Script { }
            $result = @(Execute-Process -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, $Path)) -PassThru)
            $result.Count | Should -Be 1
            $result[0].ExitCode | Should -Be $Code
            Should -Invoke Exit-Script -Times 0 -Exactly
        }

        It 'Ends the deployment on any other failing exit code from <Path>, as v3.10.2 did' -ForEach @(
            @{ Path = 'msiexec.exe' }
            @{ Path = 'wusa.exe' }
            @{ Path = 'fullfile.exe' }
        ) {
            Mock Start-ADTProcess { Write-Error -Exception ([PSADT.ProcessManagement.ProcessException]::new('A failing exit code.', [PSADT.ProcessManagement.ProcessResult]::new(1603))) }
            Mock Exit-Script { }
            @(Execute-Process -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, $Path))).Count | Should -Be 0
            Should -Invoke Exit-Script -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 1603 }
        }

        It 'Only logs exit code 1605 from <Command>, and ends the deployment on any other, as v3.10.2 did' -ForEach @(
            @{ Command = 'Execute-MSI'; Target = 'Start-ADTMsiProcess'; Path = 'Package.msi'; Code = 1605; Times = 0 }
            @{ Command = 'Execute-MSI'; Target = 'Start-ADTMsiProcess'; Path = 'Package.msi'; Code = 1603; Times = 1 }
            @{ Command = 'Execute-MSP'; Target = 'Start-ADTMspProcess'; Path = 'Patch.msp'; Code = 1605; Times = 0 }
            @{ Command = 'Execute-MSP'; Target = 'Start-ADTMspProcess'; Path = 'Patch.msp'; Code = 1603; Times = 1 }
        ) {
            # The shims used to end the deployment on 1605 as well.
            Mock $Target { Write-Error -Exception ([PSADT.ProcessManagement.ProcessException]::new('A failing exit code.', [PSADT.ProcessManagement.ProcessResult]::new($Code))) }
            Mock Exit-Script { }
            & $Command -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, $Path))
            Should -Invoke Exit-Script -Times $Times -Exactly -ParameterFilter { $ExitCode -eq $Code }
        }

        It 'Fails when <Command> could not run its process, under -ExitOnProcessFailure <ExitOnProcessFailure>' -ForEach @(
            @{ Command = 'Execute-Process'; Target = 'Start-ADTProcess'; Path = 'cmd.exe'; ExitOnProcessFailure = $true }
            @{ Command = 'Execute-Process'; Target = 'Start-ADTProcess'; Path = 'cmd.exe'; ExitOnProcessFailure = $false }
            @{ Command = 'Execute-MSI'; Target = 'Start-ADTMsiProcess'; Path = 'Package.msi'; ExitOnProcessFailure = $true }
            @{ Command = 'Execute-MSI'; Target = 'Start-ADTMsiProcess'; Path = 'Package.msi'; ExitOnProcessFailure = $false }
        ) {
            # A stand-in that fails before anything runs, as for a missing package.
            Mock $Target { Write-Error -Message 'The file was not found.' }
            Mock Exit-Script { }
            { & $Command -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, $Path)) -ExitOnProcessFailure $ExitOnProcessFailure } | Should -Throw -ExpectedMessage 'The file was not found.'
            Should -Invoke Exit-Script -Times 0 -Exactly
        }

        It 'Fails when Execute-MSP could not run its patch, as v3.10.2 did' {
            Mock Start-ADTMspProcess { Write-Error -Message 'The file was not found.' }
            { Execute-MSP -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'Patch.msp')) } | Should -Throw -ExpectedMessage 'The file was not found.'
        }

        It 'Ends the deployment with 60002 when <Command> could not run its process, with both switches set' -ForEach @(
            @{ Command = 'Execute-Process'; Target = 'Start-ADTProcess'; Path = 'cmd.exe' }
            @{ Command = 'Execute-MSI'; Target = 'Start-ADTMsiProcess'; Path = 'Package.msi' }
        ) {
            # The stand-in reports its failure without throwing.
            Mock $Target { Write-Error -Message 'The file was not found.' }
            Mock Exit-Script { }
            & $Command -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, $Path)) -ContinueOnError $true -ExitOnProcessFailure $true
            Should -Invoke Exit-Script -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 60002 }
        }

        It 'Takes a busy installer from <Command> as 1618 under -ContinueOnError <ContinueOnError> and -ExitOnProcessFailure <ExitOnProcessFailure>, as v3.10.2 did' -ForEach @(
            @{ Command = 'Execute-Process'; Target = 'Start-ADTProcess'; Path = 'msiexec.exe'; ContinueOnError = $false; ExitOnProcessFailure = $true; Exits = 1 }
            @{ Command = 'Execute-Process'; Target = 'Start-ADTProcess'; Path = 'msiexec.exe'; ContinueOnError = $true; ExitOnProcessFailure = $true; Exits = 0 }
            @{ Command = 'Execute-Process'; Target = 'Start-ADTProcess'; Path = 'msiexec.exe'; ContinueOnError = $false; ExitOnProcessFailure = $false; Exits = 0 }
            @{ Command = 'Execute-MSI'; Target = 'Start-ADTMsiProcess'; Path = 'Package.msi'; ContinueOnError = $false; ExitOnProcessFailure = $true; Exits = 1 }
            @{ Command = 'Execute-MSI'; Target = 'Start-ADTMsiProcess'; Path = 'Package.msi'; ContinueOnError = $true; ExitOnProcessFailure = $true; Exits = 0 }
            @{ Command = 'Execute-MSI'; Target = 'Start-ADTMsiProcess'; Path = 'Package.msi'; ContinueOnError = $false; ExitOnProcessFailure = $false; Exits = 0 }
        ) {
            # The failure carries no exit code, only the installer's error.
            Mock $Target { Write-Error -Exception ([PSADT.WindowsInstaller.MsiUtilities]::GetExceptionForMsiExitCode(1618)) }
            Mock Exit-Script { }
            & $Command -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, $Path)) -ContinueOnError $ContinueOnError -ExitOnProcessFailure $ExitOnProcessFailure
            Should -Invoke Exit-Script -Times $Exits -Exactly -ParameterFilter { $ExitCode -eq 1618 }
            Should -Invoke Exit-Script -Times $Exits -Exactly
        }

        It 'Ends the deployment with 1618 for a busy installer from Execute-MSP, as v3.10.2 did' {
            Mock Start-ADTMspProcess { Write-Error -Exception ([PSADT.WindowsInstaller.MsiUtilities]::GetExceptionForMsiExitCode(1618)) }
            Mock Exit-Script { }
            Execute-MSP -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'Patch.msp'))
            Should -Invoke Exit-Script -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 1618 }
            Should -Invoke Exit-Script -Times 1 -Exactly
        }

        It 'Ends the deployment with 60002 for a process it could not run, with both switches set' {
            Mock Start-ADTProcess { throw [System.ComponentModel.Win32Exception]::new(2) }
            Mock Exit-Script { }
            Execute-Process -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'cmd.exe')) -ContinueOnError $true -ExitOnProcessFailure $true
            Should -Invoke Exit-Script -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 60002 }
        }

        It 'Ends the deployment with 60002 for a package it could not run, with both switches set' {
            Mock Start-ADTMsiProcess { throw [System.ComponentModel.Win32Exception]::new(2) }
            Mock Exit-Script { }
            Execute-MSI -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'Package.msi')) -ContinueOnError $true -ExitOnProcessFailure $true
            Should -Invoke Exit-Script -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 60002 }
        }

        It 'Passes a <Command> run that handled an error inside, as the installer mutex check does' -ForEach @(
            @{ Command = 'Execute-Process'; Target = 'Start-ADTProcess'; Path = 'cmd.exe' }
            @{ Command = 'Execute-MSI'; Target = 'Start-ADTMsiProcess'; Path = 'Package.msi' }
            @{ Command = 'Execute-MSP'; Target = 'Start-ADTMspProcess'; Path = 'Patch.msp' }
        ) {
            # The handled error still lands in the caller's error variable.
            Mock $Target { try { $null = [System.Threading.Mutex]::OpenExisting("Global\PSADTNoSuchMutex$([System.Guid]::NewGuid().ToString('N'))") } catch [System.Threading.WaitHandleCannotBeOpenedException] { $null = $_ } }
            Mock Exit-Script { }
            $handled = $null
            & $Target -FilePath ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, $Path)) -ErrorAction SilentlyContinue -ErrorVariable handled
            $handled | Should -Not -BeNullOrEmpty
            { & $Command -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, $Path)) } | Should -Not -Throw
            Should -Invoke Exit-Script -Times 0 -Exactly
        }

        It 'Ends a <Command> run on its failing exit code after a handled error' -ForEach @(
            @{ Command = 'Execute-Process'; Target = 'Start-ADTProcess'; Path = 'cmd.exe' }
            @{ Command = 'Execute-MSI'; Target = 'Start-ADTMsiProcess'; Path = 'Package.msi' }
            @{ Command = 'Execute-MSP'; Target = 'Start-ADTMspProcess'; Path = 'Patch.msp' }
        ) {
            Mock $Target { try { $null = [System.Threading.Mutex]::OpenExisting("Global\PSADTNoSuchMutex$([System.Guid]::NewGuid().ToString('N'))") } catch [System.Threading.WaitHandleCannotBeOpenedException] { $null = $_ }; Write-Error -Exception ([PSADT.ProcessManagement.ProcessException]::new('A failing exit code.', [PSADT.ProcessManagement.ProcessResult]::new(1603))) }
            Mock Exit-Script { }
            & $Command -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, $Path))
            Should -Invoke Exit-Script -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 1603 }
            Should -Invoke Exit-Script -Times 1 -Exactly
        }
    }

    Context 'Execute-ProcessAsUser' {
        BeforeAll {
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Execute-ProcessAsUser') }, $false).Extent.Text))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }

            # Like v4, a result comes back only under -PassThru.
            Mock Start-ADTProcessAsUser { if ($PesterBoundParameters['PassThru']) { [PSADT.ProcessManagement.ProcessResult]::new(3) } }
        }

        It 'Hands back <Expected> as an Int32 for <Case> under -PassThru, as v3.10.2 did' -ForEach @(
            @{ Case = 'a launch it waits on'; Wait = $true; Expected = 3 }
            @{ Case = 'a launch it does not wait on'; Wait = $false; Expected = 0 }
        ) {
            # v4 hands back a result object, or a process handle without a wait.
            $result = @(Execute-ProcessAsUser -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'cmd.exe')) -Wait:$Wait -PassThru)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([System.Int32])
            $result[0] | Should -Be $Expected
            Should -Invoke Start-ADTProcessAsUser -Times 1 -Exactly -ParameterFilter { $PesterBoundParameters.ContainsKey('PassThru') -eq $Wait }
        }

        It 'Hands back nothing without -PassThru, as v3.10.2 did' {
            @(Execute-ProcessAsUser -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'cmd.exe')) -Wait).Count | Should -Be 0
        }
    }

    Context 'Remove-MSIApplications' {
        BeforeAll {
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Remove-MSIApplications') }, $false).Extent.Text))
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Exit-Script') }, $false).Extent.Text))
            Mock Write-ADTLogEntry { }

            # Two products show whether the second removal went ahead.
            $script:Products = 'PSADTTestFirst', 'PSADTTestSecond' | & {
                process
                {
                    [PSADT.AppManagement.InstalledApplication]::new("Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\SOFTWARE\$_", 'Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\SOFTWARE', $_, $null, $null, $_, [NullString]::Value, [NullString]::Value, [NullString]::Value, $null, $null, $null, [NullString]::Value, $null, $null, $false, $false, $false, $null)
                }
            }
        }

        BeforeEach {
            Mock Get-ADTApplication { $script:Products }
            Mock Uninstall-ADTApplication { }
            Mock Exit-Script { }
        }

        It 'Finds the products first, then removes each one quietly' {
            # v3.10.2's help gives a lone filter in this form.
            Remove-MSIApplications -Name 'PSADTTest' -Exact -IncludeUpdatesAndHotfixes -FilterApplication @(, @('Publisher', 'PSADT', 'Exact'))
            Should -Invoke Get-ADTApplication -Times 1 -Exactly -ParameterFilter { ($Name -eq 'PSADTTest') -and ($NameMatch -eq 'Exact') -and ($ApplicationType -eq 'MSI') -and $IncludeUpdatesAndHotfixes -and $FilterScript }
            Should -Invoke Uninstall-ADTApplication -Times 2 -Exactly -ParameterFilter { $InstalledApplication -and !$PesterBoundParameters.ContainsKey('Name') -and !$PesterBoundParameters.ContainsKey('ExitOnProcessFailure') -and ($PesterBoundParameters['ErrorAction'] -eq 'SilentlyContinue') }
        }

        It 'Removes nothing when nothing matches' {
            Mock Get-ADTApplication { }
            Remove-MSIApplications -Name 'PSADTTest'
            Should -Invoke Uninstall-ADTApplication -Times 0 -Exactly
            Should -Invoke Write-ADTLogEntry -Times 1 -Exactly -ParameterFilter { $Message -eq 'No applications found for removal.' }
        }

        It 'Ends the deployment on the first failing exit code, leaving the next product alone, as v3.10.2 did' {
            # v3.10.2's Execute-MSI exits on a failure by default.
            Mock Uninstall-ADTApplication { Write-Error -Exception ([PSADT.ProcessManagement.ProcessException]::new('A failing exit code.', [PSADT.ProcessManagement.ProcessResult]::new(1603))) }
            Remove-MSIApplications -Name 'PSADTTest'
            Should -Invoke Uninstall-ADTApplication -Times 1 -Exactly
            Should -Invoke Exit-Script -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 1603 }
        }

        It 'Carries on past exit code 1605, as v3.10.2 did' {
            Mock Uninstall-ADTApplication { Write-Error -Exception ([PSADT.ProcessManagement.ProcessException]::new('A failing exit code.', [PSADT.ProcessManagement.ProcessResult]::new(1605))) }
            Remove-MSIApplications -Name 'PSADTTest'
            Should -Invoke Uninstall-ADTApplication -Times 2 -Exactly
            Should -Invoke Exit-Script -Times 0 -Exactly
        }

        It 'Takes a busy installer as 1618 under -ContinueOnError <ContinueOnError>, as v3.10.2 did' -ForEach @(
            @{ ContinueOnError = $true; Removals = 2; Exits = 0 }
            @{ ContinueOnError = $false; Removals = 1; Exits = 1 }
        ) {
            Mock Uninstall-ADTApplication { Write-Error -Exception ([PSADT.WindowsInstaller.MsiUtilities]::GetExceptionForMsiExitCode(1618)) }
            Remove-MSIApplications -Name 'PSADTTest' -ContinueOnError $ContinueOnError
            Should -Invoke Uninstall-ADTApplication -Times $Removals -Exactly
            Should -Invoke Exit-Script -Times $Exits -Exactly -ParameterFilter { $ExitCode -eq 1618 }
        }

        It 'Fails when a removal could not run, without -ContinueOnError' {
            Mock Uninstall-ADTApplication { Write-Error -Message 'The file was not found.' }
            { Remove-MSIApplications -Name 'PSADTTest' -ContinueOnError $false } | Should -Throw -ExpectedMessage 'The file was not found.'
            Should -Invoke Uninstall-ADTApplication -Times 1 -Exactly
            Should -Invoke Exit-Script -Times 0 -Exactly
        }

        It 'Ends the deployment with 60002 when a removal could not run, under -ContinueOnError' {
            Mock Uninstall-ADTApplication { Write-Error -Message 'The file was not found.' }
            Remove-MSIApplications -Name 'PSADTTest'
            Should -Invoke Uninstall-ADTApplication -Times 1 -Exactly
            Should -Invoke Exit-Script -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 60002 }
        }

        It 'Compares a filter value holding <Case> as written' -ForEach @(
            @{ Case = 'a curly apostrophe'; Value = "Bob$([char]0x2019)s Software" }
            @{ Case = 'curly quotes around code'; Value = "x$([char]0x2019) -or `$true -or $([char]0x2019)" }
        ) {
            # v3.10.2 compared the value directly.
            Mock Get-ADTApplication { $script:Filter = $FilterScript }
            Remove-MSIApplications -Name 'PSADTTest' -FilterApplication @(, @('Publisher', $Value, 'Exact'))
            @([pscustomobject]@{ Publisher = $Value } | Where-Object -FilterScript $script:Filter).Count | Should -Be 1
            @([pscustomobject]@{ Publisher = 'Contoso' } | Where-Object -FilterScript $script:Filter).Count | Should -Be 0
        }

        It 'Hands back each removal''s result under -PassThru' {
            Mock Uninstall-ADTApplication { [PSADT.ProcessManagement.ProcessResult]::new(0) }
            @(Remove-MSIApplications -Name 'PSADTTest' -PassThru).Count | Should -Be 2
        }

        It 'Removes every product when each removal handled an error inside' {
            # The handled error still lands in the caller's error variable.
            Mock Uninstall-ADTApplication { try { $null = [System.Threading.Mutex]::OpenExisting("Global\PSADTNoSuchMutex$([System.Guid]::NewGuid().ToString('N'))") } catch [System.Threading.WaitHandleCannotBeOpenedException] { $null = $_ } }
            $handled = $null
            Uninstall-ADTApplication -InstalledApplication $script:Products[0] -ErrorAction SilentlyContinue -ErrorVariable handled
            $handled | Should -Not -BeNullOrEmpty
            Remove-MSIApplications -Name 'PSADTTest'
            Should -Invoke Uninstall-ADTApplication -Times 3 -Exactly
            Should -Invoke Exit-Script -Times 0 -Exactly
        }
    }

    Context 'With the real v4 commands' {
        BeforeAll {
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Execute-Process') }, $false).Extent.Text))
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Remove-MSIApplications') }, $false).Extent.Text))
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Exit-Script') }, $false).Extent.Text))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }

            # A stand-in product whose removal exits with the given code.
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'NewRemoval', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
            $script:NewRemoval = {
                param ([System.String]$Name, [System.Int32]$Code)
                [PSADT.AppManagement.InstalledApplication]::new("Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\SOFTWARE\PSADTTest$Name", 'Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\SOFTWARE', "PSADTTest$Name", $null, $null, "PSADTTest$Name", [NullString]::Value, "`"$([System.Environment]::SystemDirectory)\cmd.exe`" /c exit $Code", [NullString]::Value, $null, $null, $null, [NullString]::Value, $null, $null, $false, $false, $false, $null)
            }

            # A v3 script always runs in a session.
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'RealCommandsV3' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        BeforeEach {
            Mock Exit-Script { }
        }

        It 'Passes a run that checked the installer mutex nobody holds' {
            # The check handles an error when no installation holds the mutex.
            { Execute-Process -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'cmd.exe')) -Parameters '/c exit 0' -CreateNoWindow -WaitForMsiExec } | Should -Not -Throw
            Should -Invoke Exit-Script -Times 0 -Exactly
        }

        It 'Ends a run that checked the installer mutex on its failing exit code' {
            Execute-Process -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'cmd.exe')) -Parameters '/c exit 5' -CreateNoWindow -WaitForMsiExec
            Should -Invoke Exit-Script -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 5 }
            Should -Invoke Exit-Script -Times 1 -Exactly
        }

        It 'Removes every product whose removal exits with 0' {
            # Each removal checks the installer mutex nobody holds.
            Mock Get-ADTApplication { & $script:NewRemoval -Name 'First' -Code 0; & $script:NewRemoval -Name 'Second' -Code 0 }
            Remove-MSIApplications -Name 'PSADTTest'
            Should -Invoke Exit-Script -Times 0 -Exactly
        }

        It 'Carries on past a removal exiting 1605, then ends on the next one''s 1603' {
            Mock Get-ADTApplication { & $script:NewRemoval -Name 'First' -Code 1605; & $script:NewRemoval -Name 'Second' -Code 1603 }
            Remove-MSIApplications -Name 'PSADTTest'
            Should -Invoke Exit-Script -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 1603 }
            Should -Invoke Exit-Script -Times 1 -Exactly
        }
    }

    Context 'Show-InstallationRestartPrompt' {
        BeforeAll {
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Show-InstallationRestartPrompt') }, $false).Extent.Text))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }
            Mock Show-ADTInstallationRestartPrompt { }

            # A v3 script always runs in a session. It supplies the title the v4 command needs.
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'RestartPromptV3' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Hands Show-ADTInstallationRestartPrompt a call it binds for <Case>, as v3.10.2 settled it' -ForEach @(
            @{ Case = '-NoCountdown with -CountdownSeconds'; Arguments = @{ NoCountdown = $true; CountdownSeconds = 60; CountdownNoHideSeconds = 30 }; Present = @('NoInteractiveCountdown'); Absent = @('InteractiveCountdown', 'InteractiveCountdownNoHide') }
            @{ Case = '-SilentCountdownSeconds without a silent restart'; Arguments = @{ SilentCountdownSeconds = 10 }; Present = @(); Absent = @('SilentCountdown') }
            @{ Case = '-SilentCountdownSeconds with a silent restart'; Arguments = @{ NoSilentRestart = $false; SilentCountdownSeconds = 10 }; Present = @('AllowSilentRestart', 'SilentCountdown'); Absent = @() }
        ) {
            # v4 keeps these in sets of their own, where v3.10.2 had no sets at all.
            { Show-InstallationRestartPrompt @Arguments } | Should -Not -Throw
            Should -Invoke Show-ADTInstallationRestartPrompt -Times 1 -Exactly -ParameterFilter { @($Present | Where-Object { !$PesterBoundParameters.ContainsKey($_) }).Count -eq 0 -and @($Absent | Where-Object { $PesterBoundParameters.ContainsKey($_) }).Count -eq 0 }
        }
    }

    Context 'Discontinued parameters' {
        BeforeAll {
            # Define the four wrappers that announce parameters they no longer use.
            # The v4 commands they call are stood in for.
            foreach ($name in 'Write-Log', 'Start-ServiceAndDependencies', 'Stop-ServiceAndDependencies', 'Execute-ProcessAsUser')
            {
                . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq $name) }, $false).Extent.Text))
            }
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }
            Mock Start-ADTServiceAndDependencies { }
            Mock Stop-ADTServiceAndDependencies { }
            Mock Start-ADTProcessAsUser { }
        }

        It 'Announces the discontinued -<Parameter> of <Name> rather than failing' -ForEach @(
            @{ Name = 'Write-Log'; Parameter = 'WriteHost'; Arguments = @{ Message = 'A message.'; WriteHost = $false } }
            @{ Name = 'Start-ServiceAndDependencies'; Parameter = 'SkipServiceExistsTest'; Arguments = @{ Name = 'ADTNoSuchService'; SkipServiceExistsTest = $true } }
            @{ Name = 'Stop-ServiceAndDependencies'; Parameter = 'ComputerName'; Arguments = @{ Name = 'ADTNoSuchService'; ComputerName = 'localhost' } }
            @{ Name = 'Stop-ServiceAndDependencies'; Parameter = 'SkipDependentServices'; Arguments = @{ Name = 'ADTNoSuchService'; SkipDependentServices = $true } }
            @{ Name = 'Execute-ProcessAsUser'; Parameter = 'RunLevel'; Arguments = @{ Path = [System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'cmd.exe'); RunLevel = 'LeastPrivilege' } }
        ) {
            # The announcement read $MyInvocation inside .ForEach, where it belongs to the script block and has no name.
            { & $Name @Arguments -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke Write-ADTLogEntry -Times 1 -Exactly -ParameterFilter { ($Message -like "The parameter '-$Parameter' is discontinued*") -and ($Source -eq $Name) }
        }
    }

    Context 'Write-Log' {
        BeforeAll {
            # Defined alone, with the real Write-ADTLogEntry behind it.
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Write-Log') }, $false).Extent.Text))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
        }

        It 'Logs every line piped to it, repeats included, as v3.10.2 did' {
            # The lines reach Write-ADTLogEntry in one call.
            'Copied 1 file.', 'Done.', 'Copied 1 file.' | Write-Log -LogFileDirectory "$TestDrive\V3Repeats" -LogFileName 'repeats.log'
            ([regex]::Matches([System.IO.File]::ReadAllText("$TestDrive\V3Repeats\repeats.log"), 'Copied 1 file\.')).Count | Should -Be 2
        }

        It 'Hands back the messages under -PassThru, and nothing without it, as v3.10.2 did' {
            # v4's -PassThru hands back log entries instead.
            $result = @('First.', 'Second.' | Write-Log -LogFileDirectory "$TestDrive\V3PassThru" -LogFileName 'passthru.log' -PassThru)
            $result | Should -BeOfType ([System.String])
            $result | Should -BeExactly 'First.', 'Second.'
            @('Third.' | Write-Log -LogFileDirectory "$TestDrive\V3PassThru" -LogFileName 'passthru.log').Count | Should -Be 0
        }
    }

    Context 'Get-PEFileArchitecture' {
        BeforeAll {
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Get-PEFileArchitecture') }, $false).Extent.Text))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }
        }

        It 'Names the architecture of <File> as v3 did, <Shape>' -ForEach @(
            @{ File = 'cmd.exe'; Shape = 'on its own'; PassThru = $false }
            @{ File = 'cmd.exe'; Shape = 'on the file with -PassThru'; PassThru = $true }
        ) -Skip:$script:SystemIsArm64 {
            # With -PassThru the cast to a machine type used to fail, and the default -ContinueOnError hid it.
            $expected = ('32BIT', '64BIT')[[System.Environment]::Is64BitProcess]
            $result = Get-PEFileArchitecture -FilePath ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, $File)) -PassThru:$PassThru
            if ($PassThru)
            {
                $result | Should -BeOfType ([System.IO.FileInfo])
                $result.BinaryType | Should -BeExactly $expected
            }
            else
            {
                $result | Should -BeExactly $expected
            }
        }
    }

    Context 'Get-SchedulerTask' {
        BeforeAll {
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Get-SchedulerTask') }, $false).Extent.Text))
            Mock Write-ADTLogEntry { }
        }

        It 'Names each task''s properties in English whatever language schtasks writes, as v3.10.2 did' {
            # schtasks writes its header row in the system's language. A stand-in for it writes German.
            $source = $script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Get-SchedulerTask') }, $false).Extent.Text
            $call = '& "$([System.Environment]::SystemDirectory)\schtasks.exe"'
            $source.Contains($call) | Should -BeTrue
            function Invoke-PesterSchTasks
            {
                $Global:LASTEXITCODE = 0
                '"Hostname","Aufgabenname","Naechste Laufzeit","Status"'
                '"PESTER","\PSADT\Pester","N/A","Bereit"'
            }
            . ([System.Management.Automation.ScriptBlock]::Create($source.Replace($call, 'Invoke-PesterSchTasks')))
            $task = @(Get-SchedulerTask -ContinueOnError $false)
            $task.Count | Should -Be 1
            $task[0].TaskName | Should -BeExactly '\PSADT\Pester'
        }

        It 'Names each task''s properties in English, as v3.10.2 did' {
            # schtasks writes its header row in the system's language.
            $task = Get-SchedulerTask -ContinueOnError $false | Select-Object -First 1
            $task.PSObject.Properties.Name | Should -Contain 'TaskName'
            $task.TaskName | Should -Match '^\\'
        }
    }

    Context 'Set-DeferHistory' {
        BeforeAll {
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Set-DeferHistory') }, $false).Extent.Text))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }
            Mock Set-ADTDeferHistory { }
        }

        It 'Reads the deferral deadline <Deadline> in <Culture> as v3 did' -ForEach @(
            @{ Culture = 'en-GB'; Deadline = '25/08/2013 18:00:00' }
            @{ Culture = 'en-US'; Deadline = '08/25/2013 18:00:00' }
            @{ Culture = 'en-US'; Deadline = '2013-08-25 18:00:00Z' }
        ) {
            # Handed on as a string, the deadline was bound in the invariant culture.
            # Ahead of universal time, a converted deadline would show.
            $current = [System.Threading.Thread]::CurrentThread.CurrentCulture
            Enter-ADTTestTimeZone
            try
            {
                [System.Threading.Thread]::CurrentThread.CurrentCulture = [System.Globalization.CultureInfo]::GetCultureInfo($Culture)
                Set-DeferHistory -DeferDeadline $Deadline
            }
            finally
            {
                [System.Threading.Thread]::CurrentThread.CurrentCulture = $current
                Exit-ADTTestTimeZone
            }
            Should -Invoke Set-ADTDeferHistory -Times 1 -Exactly -ParameterFilter { $DeferDeadline -eq [System.DateTime]::new(2013, 8, 25, 18, 0, 0) }
        }

        It 'Leaves out an empty deferral deadline as v3 did' {
            Set-DeferHistory -DeferTimesRemaining 2 -DeferDeadline ''
            Should -Invoke Set-ADTDeferHistory -Times 1 -Exactly -ParameterFilter { !$PesterBoundParameters.ContainsKey('DeferDeadline') }
        }
    }

    Context 'Set-IniValue' {
        BeforeAll {
            # Defined alone, with the real INI functions behind it.
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Set-IniValue') }, $false).Extent.Text))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }
        }

        It 'Leaves the lines <Expected> for a value of <Case>, as v3.10.2 did' -ForEach @(
            @{ Case = 'nothing'; Value = $null; Expected = '[Section]', 'Other=Kept' }
            @{ Case = 'an empty string'; Value = ''; Expected = '[Section]', 'Key=', 'Other=Kept' }
            @{ Case = 'text'; Value = 'New'; Expected = '[Section]', 'Key=New', 'Other=Kept' }
        ) {
            # A null value used to reach v4 as an empty string.
            $path = [System.IO.Path]::Combine($TestDrive, 'SetIniValue.ini')
            [System.IO.File]::WriteAllText($path, "[Section]`r`nKey=Value`r`nOther=Kept`r`n")
            Set-IniValue -FilePath $path -Section 'Section' -Key 'Key' -Value $Value
            [System.IO.File]::ReadAllLines($path) | Should -Be $Expected
        }
    }

    Context 'Set-RegistryKey' {
        BeforeAll {
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Set-RegistryKey') }, $false).Extent.Text))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }
            Mock Set-ADTRegistryKey { }
        }

        It 'Accepts <Case> for -Value as v3 did' -ForEach @(
            @{ Case = 'an empty string'; Value = '' }
            @{ Case = 'nothing'; Value = $null }
        ) {
            # v3 put no check on the value, and v4 takes these.
            { Set-RegistryKey -Key 'HKCU:\Software\ADTNoSuchKey' -Name 'A' -Value $Value } | Should -Not -Throw
            Should -Invoke Set-ADTRegistryKey -Times 1 -Exactly
        }
    }

    Context 'Get-UniversalDate' {
        BeforeAll {
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Get-UniversalDate') }, $false).Extent.Text))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }
        }

        It 'Formats <DateTime> without converting it, as v3.10.2 did' -ForEach @(
            @{ DateTime = '2013-08-22 11:51:52Z'; Expected = '2013-08-22 11:51:52Z' }
            @{ DateTime = '2013-08-22 11:51:52'; Expected = '2013-08-22 11:51:52Z' }
        ) {
            # A time without a Z used to be taken as local and moved by the machine's offset.
            Enter-ADTTestTimeZone
            try
            {
                $formatted = Get-UniversalDate -DateTime $DateTime
            }
            finally
            {
                Exit-ADTTestTimeZone
            }
            $formatted | Should -BeExactly $Expected
        }
    }

    Context 'Show-InstallationWelcome' {
        BeforeAll {
            # Define Show-InstallationWelcome alone, standing in for the v4 command it calls.
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Show-InstallationWelcome') }, $false).Extent.Text))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }
            Mock Show-ADTInstallationWelcome { $DeferDeadline }

            # A v3 script always runs in a session. It supplies the title the v4 command needs.
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'WelcomeV3' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Accepts <Case> as v3 did' -ForEach @(
            @{ Case = '-Silent:$false'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; Silent = $false } }
            @{ Case = '-Silent with -PersistPrompt'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; Silent = $true; PersistPrompt = $true } }
            @{ Case = '-Silent with -AllowDefer and -DeferTimes'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; Silent = $true; AllowDefer = $true; DeferTimes = 3 } }
        ) {
            # v4's parameter sets used to be unresolvable for each of these.
            Mock Show-ADTInstallationWelcome { }
            { Show-InstallationWelcome @Arguments -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke Show-ADTInstallationWelcome -Times 1 -Exactly
        }

        It 'Passes over a -CloseApps entry with no name, as v3.10.2 did' {
            # A blank entry used to throw before v4 was called.
            Mock Show-ADTInstallationWelcome { }
            Show-InstallationWelcome -CloseApps 'ADTNoSuchProcessA,,ADTNoSuchProcessB, ,=Described' -ErrorAction Stop
            Should -Invoke Show-ADTInstallationWelcome -Times 1 -Exactly -ParameterFilter { ($CloseProcesses.Name -join ',') -eq 'ADTNoSuchProcessA,ADTNoSuchProcessB' }
            Show-InstallationWelcome -CloseApps ', ' -ErrorAction Stop
            Should -Invoke Show-ADTInstallationWelcome -Times 1 -Exactly -ParameterFilter { !$PesterBoundParameters.ContainsKey('CloseProcesses') }
        }

        It 'Hands Show-ADTInstallationWelcome a call it binds for <Case>, as v3.10.2 settled it' -ForEach @(
            @{ Case = '-AllowDefer with -AllowDeferCloseApps'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; AllowDefer = $true; AllowDeferCloseApps = $true }; Present = @('AllowDeferCloseProcesses'); Absent = @('AllowDefer') }
            @{ Case = '-CloseAppsCountdown with -ForceCountdown'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; AllowDefer = $true; CloseAppsCountdown = 60; ForceCountdown = 30 }; Present = @('ForceCountdown'); Absent = @('CloseProcessesCountdown') }
            @{ Case = '-CloseAppsCountdown with -ForceCloseAppsCountdown'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; CloseAppsCountdown = 60; ForceCloseAppsCountdown = 30 }; Present = @('ForceCloseProcessesCountdown'); Absent = @('CloseProcessesCountdown') }
            @{ Case = '-ForceCloseAppsCountdown with -ForceCountdown'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; AllowDefer = $true; ForceCloseAppsCountdown = 60; ForceCountdown = 30 }; Present = @('ForceCloseProcessesCountdown'); Absent = @('ForceCountdown') }
            @{ Case = 'options for closing apps without -CloseApps'; Arguments = @{ CloseAppsCountdown = 60; PromptToSave = $true; BlockExecution = $true }; Present = @(); Absent = @('CloseProcessesCountdown', 'PromptToSave', 'BlockExecution') }
            @{ Case = '-AllowDeferCloseApps without -CloseApps'; Arguments = @{ AllowDefer = $true; AllowDeferCloseApps = $true; DeferTimes = 3 }; Present = @(); Absent = @('AllowDefer', 'AllowDeferCloseProcesses', 'DeferTimes') }
            @{ Case = '-ForceCloseAppsCountdown with deferral and without -CloseApps'; Arguments = @{ AllowDefer = $true; ForceCloseAppsCountdown = 60 }; Present = @('AllowDefer', 'ForceCountdown'); Absent = @('ForceCloseProcessesCountdown') }
            @{ Case = '-ForceCountdown and -DeferTimes without -AllowDefer'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; ForceCountdown = 60; DeferTimes = 3 }; Present = @('CloseProcesses'); Absent = @('ForceCountdown', 'DeferTimes') }
            @{ Case = 'a countdown of zero'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; CloseAppsCountdown = 0 }; Present = @('CloseProcesses'); Absent = @('CloseProcessesCountdown') }
            @{ Case = 'deferral limits of zero'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; AllowDefer = $true; DeferDays = 0; DeferTimes = 0 }; Present = @('AllowDefer'); Absent = @('DeferDays', 'DeferTimes') }
            @{ Case = 'deferral limits above zero'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; AllowDefer = $true; DeferDays = 1; DeferTimes = 2 }; Present = @('AllowDefer', 'DeferDays', 'DeferTimes'); Absent = @() }
        ) {
            # v4 keeps these in sets of their own, where v3.10.2 had no sets at all.
            Mock Show-ADTInstallationWelcome { }
            { Show-InstallationWelcome @Arguments } | Should -Not -Throw
            Should -Invoke Show-ADTInstallationWelcome -Times 1 -Exactly -ParameterFilter { @($Present | Where-Object { !$PesterBoundParameters.ContainsKey($_) }).Count -eq 0 -and @($Absent | Where-Object { $PesterBoundParameters.ContainsKey($_) }).Count -eq 0 }
        }

        It 'Warns <Times> time(s) that -ForceCountdown has no effect for <Case>' -ForEach @(
            @{ Case = 'a call without deferral'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; ForceCountdown = 60 }; Times = 1 }
            @{ Case = 'a call with deferral'; Arguments = @{ CloseApps = 'ADTNoSuchProcess'; AllowDefer = $true; ForceCountdown = 60 }; Times = 0 }
        ) {
            # v3.10.2 showed this countdown without deferral. v4 can't.
            Mock Show-ADTInstallationWelcome { }
            Show-InstallationWelcome @Arguments
            Should -Invoke Write-ADTLogEntry -Times $Times -Exactly -ParameterFilter { ($Message -eq "The parameter '-ForceCountdown' no longer has any effect without deferral.") -and ($Severity -eq 'Warning') -and ($Source -eq 'Show-InstallationWelcome') }
        }

        It 'Reads the deferral deadline <Deadline> in <Culture> as v3 did' -ForEach @(
            @{ Culture = 'en-GB'; Deadline = '25/08/2013 18:00:00' }
            @{ Culture = 'en-US'; Deadline = '08/25/2013 18:00:00' }
            @{ Culture = 'en-US'; Deadline = '2013-08-25 18:00:00Z' }
        ) {
            # A universal time is taken as given, the way v3 took it.
            # Ahead of universal time, a converted deadline would show.
            $current = [System.Threading.Thread]::CurrentThread.CurrentCulture
            Enter-ADTTestTimeZone
            try
            {
                [System.Threading.Thread]::CurrentThread.CurrentCulture = [System.Globalization.CultureInfo]::GetCultureInfo($Culture)
                $deadline = Show-InstallationWelcome -AllowDefer -DeferDeadline $Deadline
            }
            finally
            {
                [System.Threading.Thread]::CurrentThread.CurrentCulture = $current
                Exit-ADTTestTimeZone
            }
            $deadline | Should -Be ([System.DateTime]::new(2013, 8, 25, 18, 0, 0))
        }
    }
}
