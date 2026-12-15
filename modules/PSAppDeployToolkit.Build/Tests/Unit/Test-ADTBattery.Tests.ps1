BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # The power status types live here, and PowerShell 7 does not load the assembly on its own.
    Add-Type -AssemblyName System.Windows.Forms
}

Describe 'Test-ADTBattery' {
    Context 'Functionality' {
        BeforeAll {
            $script:Battery = Test-ADTBattery -PassThru -ErrorAction Stop
        }

        It 'Returns a boolean by default' {
            Test-ADTBattery -ErrorAction Stop | Should -BeOfType ([System.Boolean])
        }

        It 'Returns the detail with -PassThru' {
            $script:Battery | Should -BeOfType ([PSADT.DeviceManagement.BatteryInfo])
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Test-ADTBattery -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Test-ADTBattery') } -Times 0 -Exactly
        }

        It 'Reports being on AC power the same way Windows does' {
            # Without a usable battery, an unknown line status also means AC power.
            $status = [System.Windows.Forms.SystemInformation]::PowerStatus
            $noBattery = $status.BatteryChargeStatus -in [System.Windows.Forms.BatteryChargeStatus]::NoSystemBattery, [System.Windows.Forms.BatteryChargeStatus]::Unknown
            $script:Battery.IsUsingACPower | Should -Be (($status.PowerLineStatus -eq [System.Windows.Forms.PowerLineStatus]::Online) -or ($noBattery -and ($status.PowerLineStatus -eq [System.Windows.Forms.PowerLineStatus]::Unknown)))
        }

        It 'Agrees with itself about the power line status' {
            $script:Battery.ACPowerLineStatus | Should -Be ([System.Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus)
        }

        It 'Answers the question the boolean form is asked' {
            # The bare call answers "is this machine on AC power", per its synopsis, so it tracks
            # IsUsingACPower rather than inverting it.
            Test-ADTBattery -ErrorAction Stop | Should -Be $script:Battery.IsUsingACPower
        }

        It 'Reports a charge percentage as a whole number out of a hundred' {
            # Scaled to 0-100 rather than left as the 0-1 fraction the underlying API returns, and Windows
            # uses 255 for unknown, so anything outside that range would mean the scaling had gone wrong.
            if ($null -eq $script:Battery.BatteryLifePercent)
            {
                Set-ItResult -Skipped -Because 'this machine reports no charge for a battery'
            }
            $script:Battery.BatteryLifePercent | Should -BeGreaterOrEqual 0
            $script:Battery.BatteryLifePercent | Should -BeLessOrEqual 100
        }

        It 'Only calls the machine a laptop when it has a battery' {
            # Asserted for every machine, laptop or not.
            (!$script:Battery.IsLaptop -or ($script:Battery.BatteryChargeStatus -ne [System.Windows.Forms.BatteryChargeStatus]::NoSystemBattery)) | Should -BeTrue
        }
    }
}
