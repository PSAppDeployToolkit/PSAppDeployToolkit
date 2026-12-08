BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}
Describe 'Test-ADTServiceExists' {
    BeforeAll {
        [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'realServiceName', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
        $realServiceName = Get-Service | Select-Object -First 1 -ExpandProperty Name

        # Get-Service reports a missing service non-terminatingly, so -ErrorAction Stop is what makes the
        # catch reachable at all. The attempt bound keeps a behaviour change from hanging the run again.
        [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'fakeServiceName', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
        $fakeServiceName = $null
        $attempts = 0

        while (!$fakeServiceName -and (++$attempts -le 10))
        {
            $candidate = [System.Guid]::NewGuid().ToString()

            try
            {
                Get-Service -Name $candidate -ErrorAction Stop
            }
            catch [Microsoft.PowerShell.Commands.ServiceCommandException]
            {
                if ($_.CategoryInfo.Category -ne [System.Management.Automation.ErrorCategory]::ObjectNotFound)
                {
                    throw
                }

                $fakeServiceName = $candidate
            }
        }

        if (!$fakeServiceName)
        {
            throw "Could not find an unused service name after $attempts attempts."
        }

        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    }

    Context 'Functionality' {
        It 'Should return $true' {
            Test-ADTServiceExists -Name $realServiceName -ErrorAction Stop | Should -BeTrue
            Test-ADTServiceExists -Name $realServiceName -UseCIM -ErrorAction Stop | Should -BeTrue
        }
        It 'Should return $false' {
            Test-ADTServiceExists -Name $fakeServiceName -ErrorAction Stop | Should -BeFalse
            Test-ADTServiceExists -Name $fakeServiceName -UseCIM -ErrorAction Stop | Should -BeFalse
        }
        It 'Returns nothing with -PassThru for a service that does not exist' {
            # Counting tells nothing apart from a false.
            @(Test-ADTServiceExists -Name $fakeServiceName -PassThru -ErrorAction Stop).Count | Should -Be 0
            @(Test-ADTServiceExists -Name $fakeServiceName -UseCIM -PassThru -ErrorAction Stop).Count | Should -Be 0
        }
        It 'Should pass through the service object' {
            Test-ADTServiceExists -Name $realServiceName -PassThru -ErrorAction Stop | Should -BeOfType ([System.ServiceProcess.ServiceController])

            $service = Test-ADTServiceExists -Name $realServiceName -UseCIM -PassThru -ErrorAction Stop
            $service | Should -BeOfType ([Microsoft.Management.Infrastructure.CimInstance])
            $service.PSObject.TypeNames | Should -Contain 'Microsoft.Management.Infrastructure.CimInstance#ROOT/cimv2/Win32_BaseService'
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Test-ADTServiceExists -Name $realServiceName -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Test-ADTServiceExists') } -Times 0 -Exactly
        }

        It 'Answers <Expected> just the once when the service <Case>' -ForEach @(
            @{ Case = 'exists'; Exists = $true; Expected = $true }
            @{ Case = 'does not exist'; Exists = $false; Expected = $false }
        ) {
            $result = @(Test-ADTServiceExists -Name $(if ($Exists) { $realServiceName } else { $fakeServiceName }) -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([System.Boolean])
            $result[0] | Should -Be $Expected
        }
    }

    Context 'Wildcard patterns' {
        BeforeAll {
            # Escaped and then suffixed, so the pattern is certain to match this one service and is not
            # thrown off by a bracket appearing in a name or a display name.
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'namePattern', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
            $namePattern = "$([System.Management.Automation.WildcardPattern]::Escape($realServiceName))*"

            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'displayNamePattern', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
            $displayNamePattern = "$([System.Management.Automation.WildcardPattern]::Escape((Get-Service -Name $realServiceName).DisplayName))*"
        }

        It 'Refuses a pattern in CIM mode' {
            # CIM matches on equality, so a pattern there would quietly report the service as missing rather
            # than finding it, which is worse than being told the pattern cannot be used.
            { Test-ADTServiceExists -Name $namePattern -UseCIM -ErrorAction Stop } | Should -Throw -ErrorId 'UseCimModeNoWildcardSupport,Test-ADTServiceExists'
        }

        It 'Matches a service by a display name pattern' {
            Test-ADTServiceExists -DisplayName $displayNamePattern -ErrorAction Stop | Should -BeTrue
        }

        It 'Matches a service by a name pattern' {
            Test-ADTServiceExists -Name $namePattern -ErrorAction Stop | Should -BeTrue
        }

        It 'Reports no match for a name pattern nothing answers' {
            Test-ADTServiceExists -Name "$fakeServiceName*" -ErrorAction Stop | Should -BeFalse
        }
    }
    Context 'Input Validation' {
        It 'Should verify that -Name is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Test-ADTServiceExists'
            }
            { Test-ADTServiceExists -Name $null -ErrorAction Stop } | Should @shouldParams
            { Test-ADTServiceExists -Name '' -ErrorAction Stop } | Should @shouldParams
            { Test-ADTServiceExists -Name " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that -DisplayName is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Test-ADTServiceExists'
            }
            { Test-ADTServiceExists -DisplayName $null -ErrorAction Stop } | Should @shouldParams
            { Test-ADTServiceExists -DisplayName '' -ErrorAction Stop } | Should @shouldParams
            { Test-ADTServiceExists -DisplayName " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
    }
}
