BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # These tests need a running service with more than one running dependent, which not every
    # machine has. Found at discovery so that the tests skip where there is none, rather than every one of
    # them failing on a null service the way they used to.
    $script:SubjectName = $null
    foreach ($service in Get-Service)
    {
        if (!$service.Status.Equals([System.ServiceProcess.ServiceControllerStatus]::Running) -or !$service.DependentServices)
        {
            continue
        }
        $matching = 0
        foreach ($dependent in $service.DependentServices)
        {
            if ($dependent.Status.Equals([System.ServiceProcess.ServiceControllerStatus]::Running))
            {
                $matching++
            }
        }
        if ($matching -gt 1)
        {
            $script:SubjectName = $service.ServiceName
            break
        }
    }

    # Two services, stopped and disabled. Neither can have started when their tests run.
    $script:StoppedNames = @(Get-Service | & { process { if ($_.Status.Equals([System.ServiceProcess.ServiceControllerStatus]::Stopped) -and $_.StartType.Equals([System.ServiceProcess.ServiceStartMode]::Disabled)) { return $_.ServiceName } } } | Select-Object -First 2)
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Stop-Service so that tests can be performed without admin rights or altering the state of the host
    Mock Stop-Service { if ($PesterBoundParameters['PassThru']) { return $PesterBoundParameters.InputObject } } -ModuleName PSAppDeployToolkit

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock Write-ADTLogEntry { } -ModuleName PSAppDeployToolkit
}

Describe 'Stop-ADTServiceAndDependencies' {
    # The service found at discovery is handed in rather than read from a script variable, which is not the
    # same scope once the tests are actually running.
    Context 'Functionality' -Skip:(!$script:SubjectName) -ForEach @(@{ SubjectName = $script:SubjectName }) {
        BeforeAll {
            $script:Subject = Get-Service -Name $SubjectName
            $script:DependentCount = 0
            foreach ($dependent in $script:Subject.DependentServices)
            {
                if ($dependent.Status.Equals([System.ServiceProcess.ServiceControllerStatus]::Running))
                {
                    $script:DependentCount++
                }
            }
        }
        It 'Should stop all dependent services' {
            # One forced call is all this function makes: Stop-Service -Force is what brings the dependents
            # down with the parent, rather than the function stopping each of them itself. A failure to stop
            # a service is logged as an error, never thrown.
            Stop-ADTServiceAndDependencies -InputObject $script:Subject -ErrorAction Stop
            Should -Invoke -CommandName Stop-Service -ModuleName PSAppDeployToolkit -Times 1 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
        It 'Should not attempt to stop services with running dependents when -SkipDependentServices is provided' {
            # Refusing outright is the point: stopping the parent would take the dependents with it, which
            # is the very thing the caller asked to avoid.
            $script:DependentCount | Should -BeGreaterThan 1
            { Stop-ADTServiceAndDependencies -InputObject $script:Subject -SkipDependentServices -ErrorAction Stop } | Should -Throw -ErrorId 'DependentServicesRunning,Stop-ADTServiceAndDependencies'
            Should -Not -Invoke -CommandName Stop-Service -ModuleName PSAppDeployToolkit
        }
        It 'Reports the refusal under the error action it is given' {
            # Left running, the service is the caller's error to handle.
            $refusals = $null
            Stop-ADTServiceAndDependencies -InputObject $script:Subject -SkipDependentServices -ErrorAction SilentlyContinue -ErrorVariable refusals
            @($refusals | & { process { if (($_ -is [System.Management.Automation.ErrorRecord]) -and ($_.FullyQualifiedErrorId -like 'DependentServicesRunning*')) { return $_ } } }) | Should -Not -BeNullOrEmpty
            Should -Not -Invoke -CommandName Stop-Service -ModuleName PSAppDeployToolkit
        }
        It 'Takes -SkipDependentServices without calling it unsupported' {
            # The switch was deprecated and then restored, and the deprecation warning was left behind.
            Stop-ADTServiceAndDependencies -InputObject $script:Subject -SkipDependentServices -ErrorAction SilentlyContinue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*not supported*' } -Times 0 -Exactly
        }
        It 'Should accept ServiceController objects through the pipeline' {
            $script:Subject | Stop-ADTServiceAndDependencies -ErrorAction Stop
            Should -Invoke -CommandName Stop-Service -ModuleName PSAppDeployToolkit -Times 1 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
        It 'Stops on a service that won''t stop under -ErrorAction Stop' {
            # The caller's error action used to be overridden.
            Mock Stop-Service { throw 'The service would not stop.' } -ModuleName PSAppDeployToolkit
            { Stop-ADTServiceAndDependencies -InputObject $script:Subject -ErrorAction Stop } | Should -Throw -ExpectedMessage '*would not stop*'
        }

        It 'Carries on from a service that won''t stop under -ErrorAction SilentlyContinue' {
            Mock Stop-Service { throw 'The service would not stop.' } -ModuleName PSAppDeployToolkit
            Stop-ADTServiceAndDependencies -InputObject $script:Subject -ErrorAction SilentlyContinue
            Should -Invoke Stop-Service -ModuleName PSAppDeployToolkit -Times 1 -Exactly
        }

        It 'Should return the specified service when -PassThru is provided' {
            $return = Stop-ADTServiceAndDependencies -InputObject $script:Subject -PassThru -ErrorAction Stop
            $return | Should -HaveCount 1
            $return | Should -BeOfType ([System.ServiceProcess.ServiceController])
            $return.ServiceName | Should -BeExactly $script:Subject.ServiceName
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
        It 'Lets the failure of a downstream command through as itself, for a service it stopped' {
            # Not caught as this service's own failure, or wrapped by the call that wrote the service out.
            $failure = { Stop-ADTServiceAndDependencies -InputObject $script:Subject -PassThru -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -CommandName Stop-Service -ModuleName PSAppDeployToolkit -Times 1 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
    }
    Context 'Services already stopped' -Skip:($script:StoppedNames.Count -lt 2) -ForEach @(@{ StoppedNames = $script:StoppedNames }) {
        It 'Lets the failure of a downstream command through as itself, without going on to the next service' {
            # A service already stopped is handed back before a continue, outside the catches too.
            $script:Ran = 0
            $failure = { Get-Service -Name $StoppedNames | Stop-ADTServiceAndDependencies -PassThru -ErrorAction Stop | ForEach-Object { $script:Ran++; throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            $script:Ran | Should -Be 1
            Should -Invoke -CommandName Stop-Service -ModuleName PSAppDeployToolkit -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
    }
    Context 'Input Validation' {
        It 'Should verify that -Name is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Stop-ADTServiceAndDependencies'
            }
            { Stop-ADTServiceAndDependencies -Name $null -ErrorAction Stop } | Should @shouldParams
            { Stop-ADTServiceAndDependencies -Name '' -ErrorAction Stop } | Should @shouldParams
            { Stop-ADTServiceAndDependencies -Name " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that -DisplayName is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Stop-ADTServiceAndDependencies'
            }
            { Stop-ADTServiceAndDependencies -DisplayName $null -ErrorAction Stop } | Should @shouldParams
            { Stop-ADTServiceAndDependencies -DisplayName '' -ErrorAction Stop } | Should @shouldParams
            { Stop-ADTServiceAndDependencies -DisplayName " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that -InputObject is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
            }
            { Stop-ADTServiceAndDependencies -InputObject $null -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentValidationError,Stop-ADTServiceAndDependencies'
            { Stop-ADTServiceAndDependencies -InputObject '' -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentTransformationError,Stop-ADTServiceAndDependencies'
            # White space converts to a ServiceController with no ServiceName, so the parameter's own
            # ValidateScript reports it. It surfaced as a plain binding failure only while
            # New-ADTValidateScriptErrorRecord threw part way through building that error.
            { Stop-ADTServiceAndDependencies -InputObject " `f`n`r`t`v" -ErrorAction Stop } | Should -Throw -ExceptionType ([System.ArgumentException]) -ErrorId 'InvalidInputObjectParameterValue,Stop-ADTServiceAndDependencies'
        }
    }
}
