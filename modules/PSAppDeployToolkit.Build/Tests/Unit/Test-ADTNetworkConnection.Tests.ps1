BeforeDiscovery {
    # .NET Framework lists only adapters bound to an address family.
    $listed = [System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces().Id
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'OracleMissesAnAdapter', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:OracleMissesAnAdapter = @(Get-NetAdapter -Physical | Where-Object { ($_.Status -eq 'Up') -and ($listed -notcontains $_.InterfaceGuid) }).Count -gt 0
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    function Test-InterfaceIsUp
    {
        param
        (
            [Parameter(Mandatory = $true)]
            [System.Net.NetworkInformation.NetworkInterfaceType[]]$InterfaceType
        )

        # The function only considers physical adapters, so virtual switches and VPN adapters must not count here.
        $physicalIds = (Get-NetAdapter -Physical).InterfaceGuid
        foreach ($nic in [System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces())
        {
            if (($nic.Id -in $physicalIds) -and ($nic.NetworkInterfaceType -in $InterfaceType) -and ($nic.OperationalStatus -eq [System.Net.NetworkInformation.OperationalStatus]::Up))
            {
                return $true
            }
        }
        return $false
    }
}

Describe 'Test-ADTNetworkConnection' {
    Context 'Functionality' {
        It 'Returns a boolean' {
            Test-ADTNetworkConnection -ErrorAction Stop | Should -BeOfType ([System.Boolean])
        }

        It 'Agrees with the interfaces Windows reports' -Skip:$script:OracleMissesAnAdapter {
            # The default is wired or wireless, so the oracle is the same pair read off .NET for the physical adapters.
            Test-ADTNetworkConnection -ErrorAction Stop | Should -Be (Test-InterfaceIsUp -InterfaceType Ethernet, Wireless80211)
        }

        It 'Narrows to the interface types it is given' -Skip:$script:OracleMissesAnAdapter {
            Test-ADTNetworkConnection -InterfaceType Ethernet -ErrorAction Stop | Should -Be (Test-InterfaceIsUp -InterfaceType Ethernet)
        }

        It 'Reports false for a type this machine has no connected adapter of' {
            # Token ring is a safe stand-in for absent hardware.
            Test-ADTNetworkConnection -InterfaceType TokenRing -ErrorAction Stop | Should -BeFalse
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Test-ADTNetworkConnection -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Test-ADTNetworkConnection') } -Times 0 -Exactly
        }

        It 'Stops at the first connected adapter it finds' {
            # Two connected adapters of the type asked for give one answer.
            Mock -ModuleName PSAppDeployToolkit Get-NetAdapter { [pscustomobject]@{ Status = 'Up'; InterfaceType = [System.UInt32]6 }; [pscustomobject]@{ Status = 'Up'; InterfaceType = [System.UInt32]6 } }
            $result = @(Test-ADTNetworkConnection -InterfaceType Ethernet -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([System.Boolean])
            $result[0] | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*] found.' } -Times 1 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*] not found.' } -Times 0 -Exactly
        }

        It 'Says it found none when no adapter of the type is connected' {
            Mock -ModuleName PSAppDeployToolkit Get-NetAdapter { [pscustomobject]@{ Status = 'Disconnected'; InterfaceType = [System.UInt32]6 } }
            $result = @(Test-ADTNetworkConnection -InterfaceType Ethernet -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([System.Boolean])
            $result[0] | Should -BeFalse
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*] not found.' } -Times 1 -Exactly
        }

        It 'Rejects a repeated interface type' {
            { Test-ADTNetworkConnection -InterfaceType Ethernet, Ethernet -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Rejects an interface type that does not exist' {
            { Test-ADTNetworkConnection -InterfaceType 'NotAnInterfaceType' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
