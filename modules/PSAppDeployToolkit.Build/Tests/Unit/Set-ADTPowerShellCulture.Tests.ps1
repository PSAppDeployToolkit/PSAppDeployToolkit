BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Set-ADTPowerShellCulture' {
    Context 'Functionality' {
        BeforeEach {
            $script:OriginalCulture = [System.Threading.Thread]::CurrentThread.CurrentCulture
            $script:OriginalUICulture = [System.Threading.Thread]::CurrentThread.CurrentUICulture

            # The function also sets the cultures PowerShell's resolver caches on some releases.
            $resolver = [System.Reflection.Assembly]::Load('System.Management.Automation').GetType('Microsoft.PowerShell.NativeCultureResolver')
            $script:ResolverFields = @(
                if ($resolver)
                {
                    $resolver.GetFields([System.Reflection.BindingFlags]::NonPublic -bor [System.Reflection.BindingFlags]::Static).Where({ $_.Name -match '^m_(ui)?Culture$' })
                }
            )
            $script:ResolverValues = @($script:ResolverFields | ForEach-Object { $_.GetValue($null) })
        }

        AfterEach {
            # Restored directly rather than through the function, since the culture this process started
            # with is not necessarily one the function would accept.
            [System.Threading.Thread]::CurrentThread.CurrentCulture = $script:OriginalCulture
            [System.Threading.Thread]::CurrentThread.CurrentUICulture = $script:OriginalUICulture
            for ($i = 0; $i -lt $script:ResolverFields.Count; $i++)
            {
                $script:ResolverFields[$i].SetValue($null, $script:ResolverValues[$i])
            }
        }

        It 'Changes the culture PowerShell resolves against' {
            # This is the whole point of the function: Import-LocalizedData and the string tables read
            # PowerShell's resolved culture, not the thread's, so the change has to reach that far.
            $target = [System.Globalization.CultureInfo]::new((Get-WinUserLanguageList)[0].LanguageTag)

            # Moved off the target first. The change is then the function's own.
            [System.Threading.Thread]::CurrentThread.CurrentCulture = [System.Globalization.CultureInfo]::InvariantCulture
            [System.Threading.Thread]::CurrentThread.CurrentUICulture = [System.Globalization.CultureInfo]::InvariantCulture
            foreach ($field in $script:ResolverFields)
            {
                $field.SetValue($null, [System.Globalization.CultureInfo]::InvariantCulture)
            }
            (Get-UICulture).Name | Should -Not -BeExactly $target.Name

            Set-ADTPowerShellCulture -CultureInfo $target -ErrorAction Stop
            (Get-UICulture).Name | Should -BeExactly $target.Name
        }

        It 'Returns nothing' {
            @(Set-ADTPowerShellCulture -CultureInfo ([System.Globalization.CultureInfo]::new((Get-WinUserLanguageList)[0].LanguageTag)) -ErrorAction Stop).Count | Should -Be 0
        }
    }

    Context 'Input Validation' {
        It 'Refuses a culture with no language pack installed' {
            # Switching to a culture Windows cannot render would leave the dialogs showing boxes, so it is
            # refused rather than half-applied.
            $installed = (Get-WinUserLanguageList).LanguageTag
            $absent = 'kl-GL', 'haw-US', 'gn-PY' | Where-Object { $installed -notcontains $_ } | Select-Object -First 1
            { Set-ADTPowerShellCulture -CultureInfo $absent -ErrorAction Stop } | Should -Throw -ErrorId 'CultureNotInstalled,Set-ADTPowerShellCulture'
        }

        It 'Lists the cultures that are installed when it refuses one' {
            $installed = (Get-WinUserLanguageList).LanguageTag
            $absent = 'kl-GL', 'haw-US', 'gn-PY' | Where-Object { $installed -notcontains $_ } | Select-Object -First 1
            $record = { Set-ADTPowerShellCulture -CultureInfo $absent -ErrorAction Stop } | Should -Throw -ErrorId 'CultureNotInstalled,Set-ADTPowerShellCulture' -PassThru
            $record.TargetObject | Should -Not -BeNullOrEmpty
        }

        It 'Refuses something that is not a culture' {
            { Set-ADTPowerShellCulture -CultureInfo 'not a culture' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentTransformationError,Set-ADTPowerShellCulture'
        }

        It 'Refuses a null culture' {
            { Set-ADTPowerShellCulture -CultureInfo $null -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Set-ADTPowerShellCulture'
        }
    }
}
