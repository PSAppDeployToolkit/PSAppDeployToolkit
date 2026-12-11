BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'New-ADTEnvironmentTable' {
    Context 'Functionality' {
        BeforeAll {
            $script:Environment = InModuleScope -ModuleName PSAppDeployToolkit { New-ADTEnvironmentTable -ErrorAction Stop }
        }

        It 'Returns an environment table' {
            $script:Environment | Should -BeOfType ([PSAppDeployToolkit.Foundation.EnvironmentTable])
        }

        It 'Names the toolkit it was built by' {
            $script:Environment.AppDeployToolkitName | Should -Not -BeNullOrEmpty
            $script:Environment.AppDeployMainScriptVersion | Should -Not -BeNullOrEmpty
        }

        It 'Reports the running process rather than a cached view of it' {
            # A culture other than the thread's own shows whether the table reads it afresh.
            $thread = [System.Threading.Thread]::CurrentThread
            $culture, $uiCulture = $thread.CurrentCulture, $thread.CurrentUICulture
            $otherName = if ($culture.Name -eq 'fr-FR')
            {
                'de-DE'
            }
            else
            {
                'fr-FR'
            }
            $other = [System.Globalization.CultureInfo]::GetCultureInfo($otherName)
            try
            {
                $thread.CurrentCulture = $other
                $thread.CurrentUICulture = $other
                $environment = InModuleScope -ModuleName PSAppDeployToolkit { New-ADTEnvironmentTable -ErrorAction Stop }
                $environment.Culture | Should -Be $other
                $environment.UICulture | Should -Be $other
            }
            finally
            {
                $thread.CurrentCulture = $culture
                $thread.CurrentUICulture = $uiCulture
            }
        }

        It 'Agrees with the table the module is already holding' {
            # Open-ADTSession builds its own, so a second call has to describe the same machine.
            $script:Environment.IsAdmin | Should -Be (Get-ADTEnvironmentTable -ErrorAction Stop).IsAdmin
            $script:Environment.EnvComputerName | Should -BeExactly (Get-ADTEnvironmentTable -ErrorAction Stop).EnvComputerName
        }

        It 'Presents its values as read-only' {
            # Callers get handed this table directly, so nothing they do can be allowed to rewrite the
            # module's view of the machine.
            { $script:Environment.IsAdmin = !$script:Environment.IsAdmin } | Should -Throw -ErrorId 'PropertyAssignmentException'
        }
    }

    Context 'Additional environment variables' {
        It 'Adds what the caller supplied' {
            # Frontends pass their own values through so that deployment scripts can read them alongside
            # the toolkit's own.
            InModuleScope -ModuleName PSAppDeployToolkit {
                (New-ADTEnvironmentTable -AdditionalEnvironmentVariables @{ TestOnlyValue = 'supplied' } -ErrorAction Stop).TestOnlyValue | Should -BeExactly 'supplied'
            }
        }

        It 'Leaves the built-in values in place' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                (New-ADTEnvironmentTable -AdditionalEnvironmentVariables @{ TestOnlyValue = 'supplied' } -ErrorAction Stop).AppDeployToolkitName | Should -Not -BeNullOrEmpty
            }
        }

        It 'Does not leak the caller''s additions into the next table' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                $null = New-ADTEnvironmentTable -AdditionalEnvironmentVariables @{ TestOnlyValue = 'supplied' } -ErrorAction Stop
                (New-ADTEnvironmentTable -ErrorAction Stop).PSObject.Properties.Name | Should -Not -Contain 'TestOnlyValue'
            }
        }

        It 'Refuses an empty dictionary' {
            # Supplying nothing is what omitting the parameter is for, so an empty one is a caller mistake.
            InModuleScope -ModuleName PSAppDeployToolkit {
                { New-ADTEnvironmentTable -AdditionalEnvironmentVariables @{} -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,New-ADTEnvironmentTable'
            }
        }
    }
}
