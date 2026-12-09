BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # Mock the client too, as refreshing the desktop for real ends the user's StartMenuExperienceHost.
    Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Update-ADTDesktop' {
    Context 'Functionality' {
        It 'Returns nothing' {
            # It asks Explorer to re-read its environment and redraw, which is a request rather than
            # something with a result, and deployments call it for effect alone.
            @(Update-ADTDesktop -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Does not object' {
            { Update-ADTDesktop -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Says what it is doing' {
            Update-ADTDesktop -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*Refreshing*' }
        }

        It 'Asks the client to refresh the desktop for the active user' {
            Update-ADTDesktop -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -Times 1 -Exactly -ParameterFilter { $RefreshDesktopAndEnvironmentVariables -and ($null -ne $User) }
        }

        It 'Can be called repeatedly' {
            # Deployments call it after each installer that changes file associations, so it has to stay
            # a request rather than accumulating anything.
            { 1..3 | ForEach-Object { Update-ADTDesktop -ErrorAction Stop } } | Should -Not -Throw
        }
    }
}
