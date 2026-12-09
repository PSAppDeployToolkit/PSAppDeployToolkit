BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Read from the enumeration so a hookpoint added later is covered without this file being touched.
    $script:Hookpoints = foreach ($name in [System.Enum]::GetNames([PSAppDeployToolkit.Foundation.CallbackType]))
    {
        @{ Hookpoint = $name }
    }
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    function Test-ProbeCallbackOne { }
    function Test-ProbeCallbackTwo { }
    $script:ProbeOne = Get-Command Test-ProbeCallbackOne
    $script:ProbeTwo = Get-Command Test-ProbeCallbackTwo
}
Describe 'Get-ADTModuleCallback' {
    Context 'Functionality' {
        AfterEach {
            foreach ($name in [System.Enum]::GetNames([PSAppDeployToolkit.Foundation.CallbackType]))
            {
                Clear-ADTModuleCallback -Hookpoint $name -ErrorAction Stop
            }
        }

        It 'Returns one empty collection for <Hookpoint> when none are registered' -ForEach $script:Hookpoints {
            $callbacks = @(Get-ADTModuleCallback -Hookpoint $Hookpoint -ErrorAction Stop)
            $callbacks.Count | Should -Be 1
            $callbacks[0] -is [System.Collections.ObjectModel.ReadOnlyCollection[System.Management.Automation.CommandInfo]] | Should -BeTrue
            $callbacks[0].Count | Should -Be 0
        }

        It 'Returns what was registered' {
            Add-ADTModuleCallback -Hookpoint OnInit -Callback $script:ProbeOne -ErrorAction Stop
            $callbacks = Get-ADTModuleCallback -Hookpoint OnInit -ErrorAction Stop
            $callbacks.Count | Should -Be 1
            $callbacks[0] | Should -BeOfType ([System.Management.Automation.CommandInfo])
        }

        It 'Returns the collection whole rather than one item at a time' {
            # Handed back whole deliberately, so the caller receives a single read-only
            # collection. Wrapping the call in @() would otherwise yield one element, not the callbacks.
            Add-ADTModuleCallback -Hookpoint OnInit -Callback $script:ProbeOne, $script:ProbeTwo -ErrorAction Stop
            $callbacks = Get-ADTModuleCallback -Hookpoint OnInit -ErrorAction Stop
            # Tested without a pipeline, because piping it is exactly what enumerates it away.
            $callbacks -is [System.Collections.ObjectModel.ReadOnlyCollection[System.Management.Automation.CommandInfo]] | Should -BeTrue
            { $callbacks.Add($script:ProbeOne) } | Should -Throw -ErrorId 'MethodCountCouldNotFindBest'
        }

        It 'Lists the most recent registration first' {
            Add-ADTModuleCallback -Hookpoint OnInit -Callback $script:ProbeOne -ErrorAction Stop
            Add-ADTModuleCallback -Hookpoint OnInit -Callback $script:ProbeTwo -ErrorAction Stop
            (Get-ADTModuleCallback -Hookpoint OnInit -ErrorAction Stop).Name | Should -Be @('Test-ProbeCallbackTwo', 'Test-ProbeCallbackOne')
        }

        It 'Lets the failure of a downstream command through as itself' {
            # Handed back outside the catch as plain output, keeping the failure unwrapped.
            Add-ADTModuleCallback -Hookpoint OnInit -Callback $script:ProbeOne -ErrorAction Stop
            $failure = { Get-ADTModuleCallback -Hookpoint OnInit -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }

        It 'Rejects a hookpoint it does not know' {
            { Get-ADTModuleCallback -Hookpoint 'NotAHookpoint' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
