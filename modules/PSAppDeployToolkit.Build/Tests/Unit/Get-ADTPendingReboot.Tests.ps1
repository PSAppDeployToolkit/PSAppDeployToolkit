BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

Describe 'Get-ADTPendingReboot' {
    Context 'Functionality' {
        BeforeAll {
            $script:Reboot = Get-ADTPendingReboot -ErrorAction Stop
        }

        It 'Returns a RebootInfo' {
            $script:Reboot | Should -BeOfType ([PSADT.DeviceManagement.RebootInfo])
        }

        It 'Names this computer' {
            $script:Reboot.ComputerName | Should -BeExactly ([System.Net.Dns]::GetHostName())
        }

        It 'Reports a plausible last boot time' {
            # Cross-checked against CIM, which does not share a source: the function reads the boot time
            # natively, through DeviceUtilities. The tick count would be the other independent answer, but
            # .NET Framework has no 64-bit form of it and the 32-bit one wraps every seven weeks.
            $uptime = [System.DateTime]::Now - $script:Reboot.LastBootUpTime
            $uptime.TotalMilliseconds | Should -BeGreaterThan 0
            [System.Math]::Abs(($script:Reboot.LastBootUpTime - (Get-CimInstance -ClassName Win32_OperatingSystem).LastBootUpTime).TotalSeconds) | Should -BeLessThan 60
        }

        It 'Derives <Property> from <RegistryPath>' -ForEach @(
            @{
                Property = 'IsCBServicingRebootPending'
                RegistryPath = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending'
                Kind = 'Key'
            }
            @{
                Property = 'IsWindowsUpdateRebootPending'
                RegistryPath = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired'
                Kind = 'Key'
            }
            @{
                Property = 'IsAppVRebootPending'
                RegistryPath = 'HKLM:\SOFTWARE\Microsoft\AppV\Client\PendingTasks'
                Kind = 'Key'
            }
            @{
                Property = 'IsFileRenameRebootPending'
                RegistryPath = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager'
                Kind = 'Value'
                ValueName = 'PendingFileRenameOperations'
            }
        ) {
            # Each flag is checked against the registry state it is read from, so the property reflects the
            # machine rather than simply being present.
            $expected = if ($Kind -eq 'Key')
            {
                Test-Path -LiteralPath $RegistryPath
            }
            else
            {
                # Read into a variable first. A machine with nothing pending has no such value, and taking
                # the property straight off what comes back then reads it off nothing at all. Named to avoid
                # $Property, which this test's own data already binds and which names differ from only by case.
                $registryValue = Get-ItemProperty -LiteralPath $RegistryPath -Name $ValueName -ErrorAction Ignore
                ($null -ne $registryValue) -and ($null -ne $registryValue.$ValueName)
            }
            $script:Reboot.$Property | Should -Be $expected
        }

        It 'Reports a reboot pending from a global App-V task' {
            # The App-V client's key for global pending tasks is stood in for, as nothing here may write to HKLM, and a
            # machine with none pending reads the same from the right key and from one that is never there. Every other path
            # is tested as it is.
            Mock -ModuleName PSAppDeployToolkit Test-Path { Microsoft.PowerShell.Management\Test-Path @PesterBoundParameters }
            Mock -ModuleName PSAppDeployToolkit Test-Path { $true } -ParameterFilter { $LiteralPath -eq 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\AppV\Client\PendingTasks' }
            (Get-ADTPendingReboot -ErrorAction Stop).IsAppVRebootPending | Should -BeTrue
        }

        It 'Sets the overall flag when any individual one is set' {
            # HasPendingReboot is the aggregate. IsSystemRebootPending is a source in its own right, and reads
            # false on a machine whose only pending reboot came from elsewhere, such as the Intune client.
            $individual = @(
                $script:Reboot.IsSystemRebootPending
                $script:Reboot.IsCBServicingRebootPending
                $script:Reboot.IsWindowsUpdateRebootPending
                $script:Reboot.IsSCCMClientRebootPending
                $script:Reboot.IsIntuneClientRebootPending
                $script:Reboot.IsAppVRebootPending
                $script:Reboot.IsFileRenameRebootPending
            )
            $script:Reboot.HasPendingReboot() | Should -Be ($individual -contains $true)
        }

        It 'Lists the pending renames only when it says renames are pending' {
            if ($script:Reboot.IsFileRenameRebootPending)
            {
                $script:Reboot.PendingFileRenameOperations | Should -Not -BeNullOrEmpty
            }
            else
            {
                $script:Reboot.PendingFileRenameOperations | Should -BeNullOrEmpty
            }
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Get-ADTPendingReboot -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTPendingReboot') } -Times 0 -Exactly
        }
    }
}
