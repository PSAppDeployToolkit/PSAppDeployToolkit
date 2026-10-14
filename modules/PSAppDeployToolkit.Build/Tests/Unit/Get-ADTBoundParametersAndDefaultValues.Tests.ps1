BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}

Describe 'Get-ADTBoundParametersAndDefaultValues' {
    Context 'Functionality' {
        BeforeAll {
            # Kept separate so each test can pass its own extra arguments through to the function.
            function Invoke-Probe
            {
                param
                (
                    [Parameter(Mandatory = $false)]
                    [System.Collections.Hashtable]$Probe = @{},

                    [Parameter(Mandatory = $false)]
                    [System.Collections.Hashtable]$Options = @{}
                )

                $script:ProbeOptions = $Options
                function Get-Probed
                {
                    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', 'Named', Justification = 'The parameters exist so the function under test can read them back out of the invocation.')]
                    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', 'Untagged', Justification = 'The parameters exist so the function under test can read them back out of the invocation.')]
                    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', 'OtherSet', Justification = 'The parameters exist so the function under test can read them back out of the invocation.')]
                    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', 'Number', Justification = 'The parameters exist so the function under test can read them back out of the invocation.')]
                    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', 'NoDefault', Justification = 'The parameters exist so the function under test can read them back out of the invocation.')]
                    [CmdletBinding(DefaultParameterSetName = 'Alpha')]
                    param
                    (
                        [Parameter(Mandatory = $false, ParameterSetName = 'Alpha', HelpMessage = 'Tagged')]
                        [System.String]$Named = 'namedDefault',

                        [Parameter(Mandatory = $false, ParameterSetName = 'Alpha')]
                        [System.String]$Untagged = 'untaggedDefault',

                        [Parameter(Mandatory = $false, ParameterSetName = 'Beta')]
                        [System.String]$OtherSet = 'otherDefault',

                        [Parameter(Mandatory = $false)]
                        [System.Int32]$Number = 42,

                        [Parameter(Mandatory = $false)]
                        [System.String]$NoDefault
                    )

                    return Get-ADTBoundParametersAndDefaultValues -Invocation $MyInvocation @script:ProbeOptions -ErrorAction Stop
                }
                return Get-Probed @Probe
            }
        }

        It 'Returns a case-insensitive dictionary' {
            $result = Invoke-Probe
            $result | Should -BeOfType ([System.Collections.Generic.Dictionary[System.String, System.Object]])
            $result['number'] | Should -Be 42
        }

        It 'Fills in the default for a parameter that was not supplied' {
            (Invoke-Probe)['Named'] | Should -BeExactly 'namedDefault'
        }

        It 'Prefers the bound value over the default' {
            (Invoke-Probe -Probe @{ Named = 'supplied' })['Named'] | Should -BeExactly 'supplied'
        }

        It 'Omits a parameter that has neither a value nor a default' {
            (Invoke-Probe).ContainsKey('NoDefault') | Should -BeFalse
        }

        It 'Includes a parameter with no default once it is supplied' {
            (Invoke-Probe -Probe @{ NoDefault = 'now set' })['NoDefault'] | Should -BeExactly 'now set'
        }

        It 'Drops the names given to -Exclude' {
            $result = Invoke-Probe -Options @{ Exclude = 'Named', 'Number' }
            $result.ContainsKey('Named') | Should -BeFalse
            $result.ContainsKey('Number') | Should -BeFalse
            $result.ContainsKey('Untagged') | Should -BeTrue
        }

        It 'Keeps only the names given to -Include' {
            $result = Invoke-Probe -Options @{ Include = 'Number' }
            $result.Keys | Should -Be @('Number')
        }

        It 'Keeps only the parameters in the named parameter set' {
            $result = Invoke-Probe -Options @{ ParameterSetName = 'Beta' }
            $result.ContainsKey('OtherSet') | Should -BeTrue
            $result.ContainsKey('Named') | Should -BeFalse
            $result.ContainsKey('Number') | Should -BeFalse
        }

        It 'Keeps only the parameters carrying the given help message' {
            $result = Invoke-Probe -Options @{ HelpMessage = 'Tagged' }
            $result.Keys | Should -Be @('Named')
        }

        It 'Leaves the common parameters out unless asked for them' {
            (Invoke-Probe -Probe @{ Verbose = $true }).ContainsKey('Verbose') | Should -BeFalse
            (Invoke-Probe -Probe @{ Verbose = $true } -Options @{ CommonParameters = $true }).ContainsKey('Verbose') | Should -BeTrue
        }

        It 'Errors when the invocation has no parameters to read' {
            function Get-NoParameters
            {
                [CmdletBinding()]
                param
                (
                )

                return Get-ADTBoundParametersAndDefaultValues -Invocation $MyInvocation -ErrorAction Stop
            }
            { Get-NoParameters -ErrorAction Stop } | Should -Throw -ErrorId 'InvocationParametersNotFound,Get-ADTBoundParametersAndDefaultValues'
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            function Get-DownstreamProbe
            {
                [CmdletBinding()]
                param
                (
                    [Parameter(Mandatory = $true)]
                    [System.String]$Preference,

                    [Parameter(Mandatory = $true)]
                    [System.String]$Message
                )

                Get-ADTBoundParametersAndDefaultValues -Invocation $MyInvocation -ErrorAction $Preference | ForEach-Object { throw $Message }
            }
            $failure = { Get-DownstreamProbe -Preference $Preference -Message 'A downstream failure.' } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }
    }

    Context 'An invocation with only one parameter' {
        # A lone parameter comes out of the AST on its own rather than in a collection, and counting it under the
        # module's strict mode used to throw. Each probe's parameter is the error action it hands on.
        It 'Reads the parameter of a function with a param block' {
            function Get-OneParameter
            {
                [CmdletBinding()]
                param
                (
                    [Parameter(Mandatory = $false)]
                    [System.String]$Action = 'Stop'
                )

                return Get-ADTBoundParametersAndDefaultValues -Invocation $MyInvocation -ErrorAction $Action
            }
            (Get-OneParameter)['Action'] | Should -BeExactly 'Stop'
        }

        It 'Reads the parameter of a function declaring it in parentheses' {
            function Get-OneSimpleParameter([System.String]$Action = 'Stop')
            {
                return Get-ADTBoundParametersAndDefaultValues -Invocation $MyInvocation -ErrorAction $Action
            }
            (Get-OneSimpleParameter)['Action'] | Should -BeExactly 'Stop'
        }

        It 'Reads the parameter of a script' {
            $path = "$TestDrive\OneParameter.ps1"
            Set-Content -LiteralPath $path -Value @(
                'param ([System.String]$Action = ''Stop'')'
                'return Get-ADTBoundParametersAndDefaultValues -Invocation $MyInvocation -ErrorAction $Action'
            )
            (& $path)['Action'] | Should -BeExactly 'Stop'
        }
    }
}
