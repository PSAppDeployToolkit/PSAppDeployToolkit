BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # These tests need a stopped service with more than one stopped dependent, which not every
    # machine has. Found at discovery so that the tests skip where there is none, rather than every one of
    # them failing on a null service the way they used to.
    $script:SubjectName = $null
    foreach ($service in Get-Service)
    {
        if (!$service.Status.Equals([System.ServiceProcess.ServiceControllerStatus]::Stopped) -or !$service.DependentServices)
        {
            continue
        }
        $matching = 0
        foreach ($dependent in $service.DependentServices)
        {
            if ($dependent.Status.Equals([System.ServiceProcess.ServiceControllerStatus]::Stopped))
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

    # Two running services that refuse to be stopped.
    $script:RunningNames = @(Get-Service | & { process { if ($_.Status.Equals([System.ServiceProcess.ServiceControllerStatus]::Running) -and !$_.CanStop) { return $_.ServiceName } } } | Select-Object -First 2)
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Start-Service so that tests can be performed without admin rights or altering the state of the host
    Mock Start-Service { if ($PesterBoundParameters['PassThru']) { return $PesterBoundParameters.InputObject } } -ModuleName PSAppDeployToolkit

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock Write-ADTLogEntry { } -ModuleName PSAppDeployToolkit
}

Describe 'Start-ADTServiceAndDependencies' {
    # The service found at discovery is handed in rather than read from a script variable, which is not the
    # same scope once the tests are actually running.
    Context 'Functionality' -Skip:(!$script:SubjectName) -ForEach @(@{ SubjectName = $script:SubjectName }) {
        BeforeAll {
            $script:Subject = Get-Service -Name $SubjectName
            $script:DependentCount = 0
            foreach ($dependent in $script:Subject.DependentServices)
            {
                if ($dependent.Status.Equals([System.ServiceProcess.ServiceControllerStatus]::Stopped))
                {
                    $script:DependentCount++
                }
            }
        }
        It 'Should start all dependent services' {
            # This function starts the parent and then each stopped dependent itself, so the call
            # count follows the number of them. A failure to start the parent is logged as an error,
            # never thrown.
            Start-ADTServiceAndDependencies -InputObject $script:Subject -ErrorAction Stop
            Should -Invoke -CommandName Start-Service -ModuleName PSAppDeployToolkit -Times ($script:DependentCount + 1) -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
        It 'Should not start dependent services when -SkipDependentServices is provided' {
            Start-ADTServiceAndDependencies -InputObject $script:Subject -SkipDependentServices -ErrorAction Stop
            Should -Invoke -CommandName Start-Service -ModuleName PSAppDeployToolkit -Times 1 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
        It 'Should accept ServiceController objects through the pipeline' {
            $script:Subject | Start-ADTServiceAndDependencies -ErrorAction Stop
            Should -Invoke -CommandName Start-Service -ModuleName PSAppDeployToolkit -Times ($script:DependentCount + 1) -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
        It 'Stops on a service that won''t start under -ErrorAction Stop' {
            # The caller's error action used to be overridden.
            Mock Start-Service { throw 'The service would not start.' } -ModuleName PSAppDeployToolkit
            { Start-ADTServiceAndDependencies -InputObject $script:Subject -SkipDependentServices -ErrorAction Stop } | Should -Throw -ExpectedMessage '*would not start*'
        }

        It 'Carries on from a service that won''t start under -ErrorAction SilentlyContinue' {
            Mock Start-Service { throw 'The service would not start.' } -ModuleName PSAppDeployToolkit
            Start-ADTServiceAndDependencies -InputObject $script:Subject -SkipDependentServices -ErrorAction SilentlyContinue
            Should -Invoke Start-Service -ModuleName PSAppDeployToolkit -Times 1 -Exactly
        }

        It 'Should return the specified service when -PassThru is provided' {
            $return = Start-ADTServiceAndDependencies -InputObject $script:Subject -PassThru -ErrorAction Stop
            $return | Should -HaveCount 1
            $return | Should -BeOfType ([System.ServiceProcess.ServiceController])
            $return.ServiceName | Should -BeExactly $script:Subject.ServiceName
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
        It 'Lets the failure of a downstream command through as itself, for a service it started' {
            # Written out after the dependents start, keeping the failure unwrapped.
            $failure = { Start-ADTServiceAndDependencies -InputObject $script:Subject -PassThru -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -CommandName Start-Service -ModuleName PSAppDeployToolkit -Times ($script:DependentCount + 1) -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
    }
    Context 'Services already running' -Skip:($script:RunningNames.Count -lt 2) -ForEach @(@{ RunningNames = $script:RunningNames }) {
        It 'Lets the failure of a downstream command through as itself, without going on to the next service' {
            # A service already running is handed back before a continue, outside the catches too.
            $script:Ran = 0
            $failure = { Get-Service -Name $RunningNames | Start-ADTServiceAndDependencies -SkipDependentServices -PassThru -ErrorAction Stop | ForEach-Object { $script:Ran++; throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            $script:Ran | Should -Be 1
            Should -Invoke -CommandName Start-Service -ModuleName PSAppDeployToolkit -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }
    }
    Context 'Input Validation' {
        It 'Should verify that -Name is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Start-ADTServiceAndDependencies'
            }
            { Start-ADTServiceAndDependencies -Name $null -ErrorAction Stop } | Should @shouldParams
            { Start-ADTServiceAndDependencies -Name '' -ErrorAction Stop } | Should @shouldParams
            { Start-ADTServiceAndDependencies -Name " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that -DisplayName is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
                ErrorId = 'ParameterArgumentValidationError,Start-ADTServiceAndDependencies'
            }
            { Start-ADTServiceAndDependencies -DisplayName $null -ErrorAction Stop } | Should @shouldParams
            { Start-ADTServiceAndDependencies -DisplayName '' -ErrorAction Stop } | Should @shouldParams
            { Start-ADTServiceAndDependencies -DisplayName " `f`n`r`t`v" -ErrorAction Stop } | Should @shouldParams
        }
        It 'Should verify that -InputObject is not null, empty or whitespace' {
            $shouldParams = @{
                Throw = $true
                ExceptionType = [System.Management.Automation.ParameterBindingException]
            }
            { Start-ADTServiceAndDependencies -InputObject $null -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentValidationError,Start-ADTServiceAndDependencies'
            { Start-ADTServiceAndDependencies -InputObject '' -ErrorAction Stop } | Should @shouldParams -ErrorId 'ParameterArgumentTransformationError,Start-ADTServiceAndDependencies'
            # White space converts to a ServiceController with no ServiceName, so the parameter's own
            # ValidateScript reports it. It surfaced as a plain binding failure only while
            # New-ADTValidateScriptErrorRecord threw part way through building that error.
            { Start-ADTServiceAndDependencies -InputObject " `f`n`r`t`v" -ErrorAction Stop } | Should -Throw -ExceptionType ([System.ArgumentException]) -ErrorId 'InvalidInputObjectParameterValue,Start-ADTServiceAndDependencies'
        }
    }
}
