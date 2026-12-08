BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}

Describe 'Get-ADTConfig' {
    Context 'Before initialisation' {
        It 'Refuses to hand back a config that was never loaded' {
            # The message names Initialize-ADTModule, which is the whole point: a caller reaching for config
            # too early should be told what to do rather than given an empty table.
            { Get-ADTConfig -ErrorAction Stop } | Should -Throw -ErrorId 'ADTModuleNotInitialized,Get-ADTConfig'
        }
    }

    Context 'After initialisation' {
        BeforeAll {
            Initialize-ADTTestModule -Path $TestDrive
            $script:Config = Get-ADTConfig -ErrorAction Stop
        }

        It 'Returns a hashtable' {
            $script:Config | Should -BeOfType ([System.Collections.Hashtable])
        }

        It 'Holds the <Section> section' -ForEach @(
            @{ Section = 'Toolkit' }
            @{ Section = 'MSI' }
            @{ Section = 'UI' }
            @{ Section = 'Assets' }
        ) {
            $script:Config.ContainsKey($Section) | Should -BeTrue
            $script:Config.$Section | Should -BeOfType ([System.Collections.Hashtable])
        }

        It 'Hands back the same table the module holds' {
            # Not a copy: the toolkit mutates config in place during a deployment, and a copy would drop it.
            [System.Object]::ReferenceEquals($script:Config, (InModuleScope PSAppDeployToolkit { $Module.State.Config })) | Should -BeTrue
        }

        It 'Lets the failure of a downstream command through as itself' {
            # Handed back outside the function's catch, so the failure is not rethrown as the function's own.
            $failure = { Get-ADTConfig -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }
    }

    Context 'With the shipped paths' {
        BeforeAll {
            # Start fresh, without the test module's replacement paths.
            Import-ADTModuleUnderTest -Force
            Initialize-ADTModule -InformationAction SilentlyContinue -ErrorAction Stop
            $script:Config = Get-ADTConfig -ErrorAction Stop
        }

        AfterAll {
            Import-ADTModuleUnderTest -Force
        }

        It 'Expanded the environment variables in its <Setting>' -ForEach @(
            @{ Setting = 'CachePath' }
            @{ Setting = 'CachePathNoAdminRights' }
            @{ Setting = 'LogPath' }
            @{ Setting = 'TempPath' }
        ) {
            # The shipped defaults are written with $env: references, so an unexpanded value would be
            # handed to the file system verbatim.
            $script:Config.Toolkit.$Setting | Should -Not -BeNullOrEmpty
            $script:Config.Toolkit.$Setting | Should -Not -BeLike '*$env:*'
        }
    }
}
