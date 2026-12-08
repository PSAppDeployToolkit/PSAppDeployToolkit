BeforeDiscovery {
    # Read the v3 front end without running it.
    $frontend = [System.Management.Automation.Language.Parser]::ParseFile([System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, '..', '..', '..', 'PSAppDeployToolkit', 'opt', 'Frontend', 'v3', 'AppDeployToolkit', 'AppDeployToolkitMain.ps1')), [ref]$null, [ref]$null)

    # Each wrapper that calls its v4 command inside a try.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'Wrappers', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:Wrappers = $frontend.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false) | & {
        process
        {
            if ($_.Body.EndBlock -and ($_.Body.EndBlock.Statements | Where-Object { ($_ -is [System.Management.Automation.Language.TryStatementAst]) -or (($_ -is [System.Management.Automation.Language.AssignmentStatementAst]) -and ($_.Right -is [System.Management.Automation.Language.TryStatementAst])) }))
            {
                @{ Name = $_.Name }
            }
        }
    }
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # Read the v3 front end without running it.
    $script:Frontend = [System.Management.Automation.Language.Parser]::ParseFile([System.IO.Path]::Combine((Get-Module -Name PSAppDeployToolkit).ModuleBase, 'opt', 'Frontend', 'v3', 'AppDeployToolkit', 'AppDeployToolkitMain.ps1'), [ref]$null, [ref]$null)
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}

Describe 'AppDeployToolkitMain.ps1' {
    Context 'Compatibility wrappers' {
        It 'Writes what <Name> hands back after its catch' -ForEach $script:Wrappers {
            # Output written inside the try reaches its catch on downstream failure.
            $function = $script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq $Name) }, $false)
            @($function.Body.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.TryStatementAst] }).Count | Should -Be 0
        }
    }

    Context 'Execute-Process' {
        BeforeAll {
            # Define Execute-Process alone to stand for every wrapper.
            . ([System.Management.Automation.ScriptBlock]::Create($script:Frontend.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Execute-Process') }, $false).Extent.Text))

            # Its deprecation warning reads a switch the front end defines.
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'noDepWarnings', Justification = 'This variable is used within a function that PSScriptAnalyzer has no visibility of.')]
            $script:noDepWarnings = $true
            Mock Write-ADTLogEntry { }
            Mock Start-ADTProcess { [PSADT.ProcessManagement.ProcessResult]::new(0) }
        }

        It 'Lets the failure of a downstream command through as itself, under -ContinueOnError <ContinueOnError>' -ForEach @(
            @{ ContinueOnError = $true }
            @{ ContinueOnError = $false }
        ) {
            # Caught inside the wrapper, the failure was relabelled or dropped.
            $failure = { Execute-Process -Path ([System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'cmd.exe')) -PassThru -ContinueOnError $ContinueOnError | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }
    }
}
