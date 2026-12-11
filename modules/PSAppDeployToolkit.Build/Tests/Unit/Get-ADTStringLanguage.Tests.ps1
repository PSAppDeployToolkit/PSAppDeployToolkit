BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Get-ADTStringLanguage' {
    Context 'Functionality' {
        It 'Returns a culture' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                Get-ADTStringLanguage -ErrorAction Stop | Should -BeOfType ([System.Globalization.CultureInfo])
            }
        }

        It 'Returns a culture the string table can serve' {
            # Whatever this resolves to is handed straight to Import-ADTStringTable, so it has to be
            # something that resolves rather than throwing.
            InModuleScope -ModuleName PSAppDeployToolkit {
                (Import-ADTStringTable -BaseDirectory $null -UICulture (Get-ADTStringLanguage -ErrorAction Stop) -Config (Get-ADTConfig -ErrorAction Stop) -ErrorAction Stop).BalloonTip.Start.Install | Should -Not -BeNullOrEmpty
            }
        }

        It 'Hands back the language the module was initialized with' {
            # The language is worked out once, during initialization, and held on the state from then on.
            # A config edited afterwards is not consulted again, so this is a read rather than a decision.
            InModuleScope -ModuleName PSAppDeployToolkit {
                $config = Get-ADTConfig -ErrorAction Stop
                $original = $config.UI.LanguageOverride
                $seated = (Get-ADTModuleState -ErrorAction Stop).Language
                try
                {
                    # An override the module wasn't initialized with.
                    $config.UI.LanguageOverride = if ($seated.Name -eq 'de-DE')
                    {
                        'fr-FR'
                    }
                    else
                    {
                        'de-DE'
                    }
                    Get-ADTStringLanguage -ErrorAction Stop | Should -Be $seated
                }
                finally
                {
                    $config.UI.LanguageOverride = $original
                }
            }
        }

        It 'Refuses a config once the module is initialized' {
            # There is nothing for a parameter to change once the answer is seated,
            # so being handed one means the caller believes it is still deciding.
            InModuleScope -ModuleName PSAppDeployToolkit {
                { Get-ADTStringLanguage -Config @{ UI = @{ LanguageOverride = 'de-DE' } } -ErrorAction Stop } | Should -Throw -ErrorId 'GetStringLanguageInvalidOperation,Get-ADTStringLanguage'
            }
        }

        It 'Refuses an environment table once the module is initialized' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                { Get-ADTStringLanguage -Environment (Get-ADTEnvironmentTable -ErrorAction Stop) -ErrorAction Stop } | Should -Throw -ErrorId 'GetStringLanguageInvalidOperation,Get-ADTStringLanguage'
            }
        }

        It 'Lets the failure of a downstream command through as itself' {
            # The output leaves the function outside its catch.
            InModuleScope -ModuleName PSAppDeployToolkit {
                $failure = { Get-ADTStringLanguage -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
                $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
                $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            }
        }
    }

    Context 'A supplied config' {
        BeforeAll {
            # Parameters are only accepted before initialization, so these run against
            # a fresh import. The file's own AfterAll puts the module back either way.
            Import-ADTModuleUnderTest -Force
        }

        It 'Reads the override from the config it was given' {
            # Get-ADTDefaultStringTable hands it the module defaults, so the seated config must not win.
            InModuleScope -ModuleName PSAppDeployToolkit {
                (Get-ADTStringLanguage -Config @{ UI = @{ LanguageOverride = 'de-DE' } } -ErrorAction Stop).Name | Should -BeExactly 'de-DE'
            }
        }

        It 'Ignores an override of <Description>' -ForEach @(
            @{ Description = 'nothing at all'; Value = $null }
            @{ Description = 'only whitespace'; Value = '   ' }
        ) {
            # The shipped config carries an empty LanguageOverride, so an unset value has to mean
            # "work it out from the logged-on user" rather than being treated as a culture name.
            InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ Value = $Value } {
                (Get-ADTStringLanguage -Config @{ UI = @{ LanguageOverride = $Value } } -ErrorAction Stop).Name | Should -Not -BeNullOrEmpty
            }
        }

        It 'Refuses an override that is not a culture at all' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                { Get-ADTStringLanguage -Config @{ UI = @{ LanguageOverride = 'not a culture' } } -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidCastConstructorException,Get-ADTStringLanguage'
            }
        }

        It 'Works without an environment table to read' {
            # The uninitialized path has none, so the caller SID and logged-on user have to come
            # from the account utilities rather than from an environment table it was handed.
            InModuleScope -ModuleName PSAppDeployToolkit {
                (Get-ADTStringLanguage -Config (Get-ADTDefaultConfig) -ErrorAction Stop).Name | Should -Not -BeNullOrEmpty
            }
        }

        It 'Refuses an empty config' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                { Get-ADTStringLanguage -Config @{} -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Get-ADTStringLanguage'
            }
        }
    }
}
